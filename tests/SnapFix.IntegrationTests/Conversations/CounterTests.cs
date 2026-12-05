using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using BookingShop = SnapFix.IntegrationTests.Scheduling.BookingTests.BookingShop;

namespace SnapFix.IntegrationTests.Conversations;

/// <summary>The shop's counter device (ADR 0013). The shop's clock stands on Monday 1 June 2026, 07:00 in Berlin.</summary>
public sealed partial class CounterTests(IntegrationFixture fixture)
{
    private static readonly CounterIntakeRequest Safe = new("Pixel 7", "The screen is cracked", false, false, false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- The whole way, and what it leaves for the shop ---

    [Fact]
    public async Task A_customer_requests_a_time_staff_confirm_a_changed_booking_and_the_device_shows_what_was_booked()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var asked = await shop.AddServiceAsync(60, 50, 90);
        var booked = await shop.AddServiceAsync(30);
        using var device = await DeviceAsync(shop);
        using var owner = await shop.SignInAsync();

        var session = await StartAsync(device);
        Assert.Matches("^K-[0-9A-Z]{8}$", session.Reference);
        Assert.Equal(("Intake", null, null), (session.Stage, session.HandoffText, session.Outcome));
        var services = (await device.Http.GetFromJsonAsync<CounterServiceList>("/api/counter/services", Ct))!;
        Assert.Equal(
            [(booked, "Price on request. The shop confirms the final price."),
             (asked, "The shop's listed estimate: EUR 50.00 to 90.00. The shop confirms the final price.")],
            services.Items.Select(s => (s.Id, s.EstimateText)).OrderBy(s => s.EstimateText, StringComparer.Ordinal));

        session = await ReadAsync(await IntakeAsync(device, session.SessionId, Safe));
        Assert.Equal(("ChooseTime", null), (session.Stage, session.HandoffText));
        var offers = await TimesAsync(device, session.SessionId, asked);
        Assert.Equal("09:00 10:00", $"{offers[0].Booking.Time.StartsAt:HH:mm} {offers[0].Booking.Time.EndsAt:HH:mm}");
        Assert.Equal(
            "Monday, 1 June 2026, 09:00 (UTC+02:00) to 10:00 (UTC+02:00), Europe/Berlin", offers[0].Booking.TimeText);

        session = await ReadAsync(await RequestAsync(device, session.SessionId, Request(offers[0].OfferId)));
        Assert.Equal(("Submitted", "Pending", asked), (session.Stage, session.Outcome!.Status, session.Outcome.Requested.ServiceId));
        Assert.Null(session.Outcome.Booked);

        // Staff see the request under the session's reference, with what the customer typed.
        var proposal = Assert.Single((await owner.Http.GetFromJsonAsync<ProposalList>("/api/proposals", Ct))!.Items);
        Assert.Equal(session.Reference, proposal.ContactAddress);
        var page = (await owner.Http.GetFromJsonAsync<MessagePage>($"/api/conversations/{proposal.ConversationId}/messages", Ct))!;
        Assert.Equal(2, page.Items.Count);
        Assert.Contains("Phone: +49 30 1234567", page.Items[0].Text, StringComparison.Ordinal);
        Assert.Contains("Problem: The screen is cracked", page.Items[1].Text, StringComparison.Ordinal);
        var intake = (await owner.Http.GetFromJsonAsync<IntakeResponse>($"/api/conversations/{proposal.ConversationId}/intake", Ct))!;
        Assert.Equal(
            ("Pixel 7", "Customer", true),
            intake.Fields.Where(f => f.Field == "Device").Select(f => (f.Value, f.Author, f.IsUnverified)).Single());

        // Staff book another service at another time; the device shows what was booked, beside what was asked.
        var start = new DateTimeOffset(2026, 6, 1, 11, 0, 0, TimeSpan.FromHours(2));
        var terms = new BookingTerms("Repair", 30, "Unpriced", null, null, null);
        using (var confirmed = await owner.Http.PostAsJsonAsync(
            $"/api/proposals/{proposal.Id}/confirm",
            new ConfirmProposalRequest(booked, start, start.AddMinutes(30), terms, AcceptsChanges: true, AcknowledgesNoMessage: false),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        }

        session = await GetAsync(device, session.SessionId);
        Assert.Equal("Confirmed", session.Outcome!.Status);
        Assert.Equal((asked, "09:00"), (session.Outcome.Requested.ServiceId, $"{session.Outcome.Requested.Time.StartsAt:HH:mm}"));
        var appointment = session.Outcome.Booked!;
        Assert.Equal(
            (booked, "11:00", 30, "Unpriced"),
            (appointment.ServiceId, $"{appointment.Time.StartsAt:HH:mm}", appointment.Terms.DurationMinutes, appointment.Terms.EstimateKind));
        Assert.Equal("Price on request. The shop confirms the final price.", appointment.EstimateText);

        // Closing the session ends it for the device and keeps the booking. No assistant took part.
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(device, session.SessionId));
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(device, session.SessionId));
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(device, session.SessionId));
        Assert.Equal("1", await SqlAsync(shop, "SELECT count(*)::text FROM appointments WHERE status = 'Confirmed'"));
        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM assistant_turns"));
        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM model_invocations"));
    }

    [Fact]
    public async Task A_rejection_and_a_cancellation_reach_the_open_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture, capacity: 2);
        var service = await shop.AddServiceAsync(60);
        using var device = await DeviceAsync(shop);
        using var owner = await shop.SignInAsync();

        var rejected = await SubmitAsync(device, service);
        var proposal = Assert.Single((await owner.Http.GetFromJsonAsync<ProposalList>("/api/proposals", Ct))!.Items);
        using (var reject = await owner.Http.PostAsync($"/api/proposals/{proposal.Id}/reject", null, Ct))
        {
            Assert.True(reject.IsSuccessStatusCode, $"{reject.StatusCode}");
        }

        Assert.Equal("Rejected", (await GetAsync(device, rejected)).Outcome!.Status);

        var cancelled = await SubmitAsync(device, service);
        proposal = Assert.Single((await owner.Http.GetFromJsonAsync<ProposalList>("/api/proposals", Ct))!.Items);
        Guid appointment;
        using (var confirmed = await owner.Http.PostAsJsonAsync(
            $"/api/proposals/{proposal.Id}/confirm",
            new ConfirmProposalRequest(proposal.ServiceId, proposal.Time.StartsAt, proposal.Time.EndsAt, proposal.CurrentTerms!, false, false),
            Ct))
        {
            appointment = (await confirmed.Content.ReadFromJsonAsync<ConfirmProposalResponse>(Ct))!.AppointmentId;
        }

        Assert.Equal("Confirmed", (await GetAsync(device, cancelled)).Outcome!.Status);
        using (var cancel = await owner.Http.PostAsync($"/api/appointments/{appointment}/cancel", null, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        Assert.Equal("Cancelled", (await GetAsync(device, cancelled)).Outcome!.Status);
    }

    // --- Submitting safely ---

    [Fact]
    public async Task A_retried_submission_returns_the_original_request_and_another_one_is_refused()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var service = await shop.AddServiceAsync(60);
        using var device = await DeviceAsync(shop);
        var session = await StartAsync(device);
        await ReadAsync(await IntakeAsync(device, session.SessionId, Safe));
        var offers = await TimesAsync(device, session.SessionId, service);
        var request = Request(offers[0].OfferId);

        // Two at once, as after a lost response: the session's lock lets one win, and the other sees what it did.
        var both = await Task.WhenAll(
            RequestAsync(device, session.SessionId, request), RequestAsync(device, session.SessionId, request));
        var first = await ReadAsync(both[0]);
        var second = await ReadAsync(both[1]);
        var again = await ReadAsync(await RequestAsync(device, session.SessionId, request with { OfferId = offers[1].OfferId }));

        Assert.Equal(first.Outcome!.Requested, second.Outcome!.Requested);
        Assert.Equal(first.Outcome.Requested, again.Outcome!.Requested);
        Assert.Equal(first.Reference, again.Reference);
        Assert.Equal("1", await SqlAsync(shop, "SELECT count(*)::text FROM appointment_proposals"));
        Assert.Equal("1", await SqlAsync(shop, "SELECT count(*)::text FROM messages WHERE provider_message_id LIKE 'counter-%-request'"));

        using var other = await RequestAsync(device, session.SessionId, request with { SubmissionId = Guid.NewGuid() });
        await AssertProblemAsync(other, HttpStatusCode.Conflict, ProblemTypes.CounterStage);
        using var times = await device.Http.PostAsJsonAsync(
            $"/api/counter/sessions/{session.SessionId}/times", new CounterTimesRequest(service, null), Ct);
        await AssertProblemAsync(times, HttpStatusCode.Conflict, ProblemTypes.CounterStage);
    }

    [Fact]
    public async Task A_lost_or_foreign_time_asks_for_a_fresh_choice_and_nothing_is_proposed()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var service = await shop.AddServiceAsync(60, 50, 90);
        using var device = await DeviceAsync(shop);
        using var neighbour = await DeviceAsync(shop);
        var session = await StartAsync(device);
        await ReadAsync(await IntakeAsync(device, session.SessionId, Safe));
        var offers = await TimesAsync(device, session.SessionId, service);

        // Another session's offer is not this session's to request.
        var theirs = await StartAsync(neighbour);
        await ReadAsync(await IntakeAsync(neighbour, theirs.SessionId, Safe));
        var foreign = (await TimesAsync(neighbour, theirs.SessionId, service))[0];
        using (var response = await RequestAsync(device, session.SessionId, Request(foreign.OfferId)))
        {
            await AssertProblemAsync(response, HttpStatusCode.Conflict, ProblemTypes.SlotUnavailable);
        }

        // The price changed after the offer: the customer must see the new one before asking.
        await shop.ChangePriceAsync(60, 95, "EUR");
        using (var response = await RequestAsync(device, session.SessionId, Request(offers[0].OfferId)))
        {
            await AssertProblemAsync(response, HttpStatusCode.Conflict, ProblemTypes.SlotUnavailable);
        }

        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM appointment_proposals"));
        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM messages WHERE provider_message_id LIKE 'counter-%-request'"));
        Assert.Equal("ChooseTime", (await GetAsync(device, session.SessionId)).Stage);

        var fresh = await TimesAsync(device, session.SessionId, service);
        Assert.Equal("95.00", fresh[0].Booking.Terms.EstimateMax);
        var submitted = await ReadAsync(await RequestAsync(device, session.SessionId, Request(fresh[0].OfferId)));
        Assert.Equal(("Pending", "95.00"), (submitted.Outcome!.Status, submitted.Outcome.Requested.Terms.EstimateMax));
    }

    // --- Safety ---

    [Theory]
    [InlineData(true, false, false, "Cracked screen", HandoffReason.UrgentHazard)]
    [InlineData(false, true, true, "Cracked screen", HandoffReason.BatteryHazard)]
    [InlineData(false, false, true, "It smells like something is burning", HandoffReason.UrgentHazard)]
    [InlineData(false, false, false, "I dropped it in water", HandoffReason.LiquidHazard)]
    public async Task A_hazard_goes_to_staff_once_with_its_fixed_text_and_nothing_can_be_requested(
        bool urgent, bool battery, bool liquid, string problem, HandoffReason expected)
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var service = await shop.AddServiceAsync(60);
        using var device = await DeviceAsync(shop);
        using var owner = await shop.SignInAsync();
        var session = await StartAsync(device);

        session = await ReadAsync(await IntakeAsync(device, session.SessionId, new CounterIntakeRequest("Pixel 7", problem, urgent, battery, liquid)));
        var again = await ReadAsync(await IntakeAsync(device, session.SessionId, Safe));

        Assert.Equal(("HandedToStaff", TextOf(expected)), (session.Stage, session.HandoffText));
        Assert.Equal((session.Stage, session.HandoffText), (again.Stage, again.HandoffText));
        await AssertNoRequestAsync(device, shop, session.SessionId, service);
        var conversation = await SqlAsync(shop, $"SELECT conversation_id::text FROM counter_sessions WHERE id = '{session.SessionId}'");
        var page = (await owner.Http.GetFromJsonAsync<MessagePage>($"/api/conversations/{conversation}/messages", Ct))!;
        Assert.Equal(
            ("Staff", "Handoff", true, true),
            (page.Handling.HandledBy, page.Handling.Reason, page.Handling.NeedsAttention, page.Handling.HazardNeedsAttention));
        Assert.Equal("Inbound", Assert.Single(page.Items).Direction); // shown on the device, never sent as a message
        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM assistant_turns"));
    }

    [Theory]
    [InlineData(false, HandoffReason.UncheckedHazard)]
    [InlineData(true, HandoffReason.BatteryHazard)]
    public async Task A_check_that_cannot_finish_never_counts_as_safe(bool battery, HandoffReason expected)
    {
        await using var shop = await BookingTests.StartAsync(fixture, configure: b => b.ConfigureTestServices(s =>
            s.Replace(ServiceDescriptor.Singleton<IHazardCheck>(new TimingOut()))));
        var service = await shop.AddServiceAsync(60);
        using var device = await DeviceAsync(shop);
        var session = await StartAsync(device);

        session = await ReadAsync(await IntakeAsync(device, session.SessionId, Safe with { BatteryProblem = battery }));

        Assert.Equal(("HandedToStaff", TextOf(expected)), (session.Stage, session.HandoffText));
        Assert.Equal(
            expected.ToString(), await SqlAsync(shop, $"SELECT handoff_reason FROM counter_sessions WHERE id = '{session.SessionId}'"));
        await AssertNoRequestAsync(device, shop, session.SessionId, service);
    }

    [Fact]
    public async Task Every_intake_answer_is_required_and_values_are_checked()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var device = await DeviceAsync(shop);
        var session = await StartAsync(device);

        using var missing = await device.Http.PostAsJsonAsync(
            $"/api/counter/sessions/{session.SessionId}/intake",
            new { device = "Pixel 7", problem = "Cracked", urgentSigns = false, batteryProblem = false },
            Ct);
        using var empty = await IntakeAsync(device, session.SessionId, Safe with { Problem = " " });
        using var tooLong = await IntakeAsync(device, session.SessionId, Safe with { Device = new string('x', 1001) });

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal("Intake", (await GetAsync(device, session.SessionId)).Stage);
        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM customer_contacts WHERE channel = 'Counter'"));
    }

    /// <summary>The hazard texts are approved for the simulator only: real customers at a counter need the review first.</summary>
    [Fact]
    public async Task Outside_development_and_testing_the_counter_starts_only_after_the_wording_review()
    {
        await using var unreviewed = Production(reviewed: false);
        var error = Assert.ThrowsAny<Exception>(() => unreviewed.Services);
        Assert.Contains("HazardWordingReviewed", error.ToString(), StringComparison.Ordinal);

        await using var reviewed = Production(reviewed: true);
        Assert.Contains(
            reviewed.Services.GetRequiredService<EndpointDataSource>().Endpoints,
            e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "StartCounterSession");

        WebApplicationFactory<Program> Production(bool reviewed)
        {
            var settings = IntegrationFixture.ProductionSettings(Path.Combine(Path.GetTempPath(), $"snapfix-keys-{Guid.NewGuid():N}"));
            settings["Counter:HazardWordingReviewed"] = reviewed ? "true" : "false";
            return new SnapFixApiFactory(fixture.AppConnectionString(), settings)
                .WithWebHostBuilder(b => b.UseEnvironment("Production"));
        }
    }

    // --- One session per device, and only the device's own ---

    [Fact]
    public async Task Starting_again_ends_the_previous_session_for_good_and_expiry_is_the_servers()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var device = await DeviceAsync(shop);
        var first = await StartAsync(device);
        await ReadAsync(await IntakeAsync(device, first.SessionId, Safe));

        var second = await StartAsync(device);

        Assert.NotEqual(first.Reference, second.Reference);
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(device, first.SessionId));
        using (var late = await IntakeAsync(device, first.SessionId, Safe))
        {
            Assert.Equal(HttpStatusCode.NotFound, late.StatusCode);
        }

        Assert.Equal("Replaced", await SqlAsync(shop, $"SELECT close_reason FROM counter_sessions WHERE id = '{first.SessionId}'"));
        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync(device, second.SessionId));

        // Idle: ten minutes without a change. Reading does not count as one.
        await shop.SqlAsync($"UPDATE counter_sessions SET last_activity_at = now() - interval '11 minutes' WHERE id = '{second.SessionId}'");
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(device, second.SessionId));
        using (var idle = await IntakeAsync(device, second.SessionId, Safe))
        {
            Assert.Equal(HttpStatusCode.NotFound, idle.StatusCode);
        }

        // Absolute: thirty minutes, however active.
        var third = await StartAsync(device);
        await shop.SqlAsync($"UPDATE counter_sessions SET opened_at = now() - interval '31 minutes' WHERE id = '{third.SessionId}'");
        using (var old = await IntakeAsync(device, third.SessionId, Safe))
        {
            Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        }

        // A restart of the tablet brings none of them back, and the reference finds nothing.
        var fourth = await StartAsync(device);
        foreach (var ended in new[] { first, second, third })
        {
            Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(device, ended.SessionId));
        }

        using var byReference = await device.Http.GetAsync($"/api/counter/sessions/{fourth.Reference}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, byReference.StatusCode);
        Assert.Equal("1", await SqlAsync(shop, "SELECT count(*)::text FROM counter_sessions WHERE closed_at IS NULL"));
    }

    [Fact]
    public async Task Another_device_of_the_shop_or_another_shop_cannot_reach_a_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var otherShop = await BookingTests.StartAsync(fixture);
        using var device = await DeviceAsync(shop);
        using var sameShop = await DeviceAsync(shop);
        using var stranger = await DeviceAsync(otherShop);
        using var owner = await shop.SignInAsync();
        var session = await StartAsync(device);

        foreach (var other in new[] { sameShop, stranger })
        {
            Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(other, session.SessionId));
            using (var intake = await IntakeAsync(other, session.SessionId, Safe))
            {
                Assert.Equal(HttpStatusCode.NotFound, intake.StatusCode);
            }

            Assert.Equal(HttpStatusCode.NotFound, await CloseAsync(other, session.SessionId));
        }

        Assert.Equal(HttpStatusCode.Forbidden, await GetStatusAsync(owner, session.SessionId));
        using (var start = await owner.Http.PostAsync("/api/counter/sessions", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        }

        Assert.Equal("Intake", (await GetAsync(device, session.SessionId)).Stage);
    }

    /// <summary>Every route that is not the counter's or the sign-in's own refuses a counter device, photo links included.</summary>
    [Fact]
    public async Task A_counter_device_is_refused_everywhere_else()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var device = await DeviceAsync(shop);
        var me = (await device.Http.GetFromJsonAsync<SessionResponse>("/api/auth/me", Ct))!;
        Assert.Equal(["Counter"], me.Roles);

        string[] own = ["GetAntiforgeryToken", "Login", "Logout", "GetSession", "ApiNotFound"];
        var endpoints = fixture.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/", StringComparison.Ordinal)
                && !e.RoutePattern.RawText.StartsWith("/api/counter", StringComparison.Ordinal)
                && !own.Contains(e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName))
            .ToList();
        Assert.Contains(endpoints, e => e.RoutePattern.RawText!.Contains("/photos/", StringComparison.Ordinal));

        var admitted = new List<string>();
        foreach (var endpoint in endpoints)
        {
            var path = Parameter().Replace(
                endpoint.RoutePattern.RawText!,
                m => m.Value.Contains(":guid", StringComparison.Ordinal) ? $"{Guid.NewGuid()}" : "Device");
            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods)
            {
                // A route that accepts only a form is not even matched by a JSON body.
                HttpContent content = endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.ContentTypes.Contains("multipart/form-data") == true
                    ? new MultipartFormDataContent { { new StringContent("Hi"), "text" } }
                    : JsonContent.Create(new { });
                using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = content };
                using var response = await device.Http.SendAsync(request, Ct);
                if (response.StatusCode != HttpStatusCode.Forbidden)
                {
                    admitted.Add($"{method} {path}: {(int)response.StatusCode}");
                }
            }
        }

        Assert.Empty(admitted);
        using var logout = await device.Http.PostAsync("/api/auth/logout", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
    }

    // --- Delivery after the customer has gone ---

    [Fact]
    public async Task A_late_confirmation_after_the_device_moved_on_is_recorded_and_never_shown_to_the_next_customer()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var service = await shop.AddServiceAsync(60);
        using var device = await DeviceAsync(shop);
        using var owner = await shop.SignInAsync();
        var first = await SubmitAsync(device, service);
        var next = await StartAsync(device); // the next customer, before staff decide
        await ReadAsync(await IntakeAsync(device, next.SessionId, Safe with { Device = "iPhone 12" }));

        var proposal = Assert.Single((await owner.Http.GetFromJsonAsync<ProposalList>("/api/proposals", Ct))!.Items);
        using (var confirmed = await owner.Http.PostAsJsonAsync(
            $"/api/proposals/{proposal.Id}/confirm",
            new ConfirmProposalRequest(proposal.ServiceId, proposal.Time.StartsAt, proposal.Time.EndsAt, proposal.CurrentTerms!, false, false),
            Ct))
        {
            Assert.True((await confirmed.Content.ReadFromJsonAsync<ConfirmProposalResponse>(Ct))!.MessageQueued);
        }

        // The real runner hands it to the counter channel, which records it at once: one attempt, no retries.
        var status = "";
        for (var i = 0; i < 200 && status != "Sent"; i++)
        {
            await Task.Delay(100, Ct);
            status = await SqlAsync(shop, "SELECT status FROM messages WHERE origin = 'Confirmation'");
        }

        Assert.Equal("Sent", status);
        // This message's own job. Jobs have no row-level security (runners claim them across shops), so a query by kind
        // alone also reads other tests' deliveries. Sent is written in the same transaction that finishes the job.
        Assert.Equal("Succeeded 1", await SqlAsync(shop, """
            SELECT j.status || ' ' || j.attempts FROM jobs j JOIN messages m ON m.id = j.subject_id AND m.tenant_id = j.tenant_id
            WHERE m.origin = 'Confirmation' AND j.kind = 'deliver-reply'
            """));
        Assert.Equal("1", await SqlAsync(shop, "SELECT count(*)::text FROM counter_deliveries"));
        var current = await GetAsync(device, next.SessionId);
        Assert.Equal(("ChooseTime", null), (current.Stage, current.Outcome));
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(device, first));
        Assert.Equal("Confirmed", await SqlAsync(shop, "SELECT status FROM appointments"));
    }

    // --- Helpers ---

    private static string TextOf(HandoffReason reason) => reason switch
    {
        HandoffReason.UrgentHazard => Handoffs.UrgentText,
        HandoffReason.BatteryHazard => Handoffs.BatteryText,
        HandoffReason.LiquidHazard => Handoffs.LiquidText,
        _ => Handoffs.GeneralText,
    };

    private async Task AssertNoRequestAsync(ApiClient device, BookingShop shop, Guid session, Guid service)
    {
        using var times = await device.Http.PostAsJsonAsync(
            $"/api/counter/sessions/{session}/times", new CounterTimesRequest(service, null), Ct);
        await AssertProblemAsync(times, HttpStatusCode.Conflict, ProblemTypes.CounterStage);
        using var request = await RequestAsync(device, session, Request(Guid.NewGuid()));
        await AssertProblemAsync(request, HttpStatusCode.Conflict, ProblemTypes.CounterStage);
        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM appointment_proposals"));
        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM offered_slots"));
        Assert.Equal("0", await SqlAsync(shop, "SELECT count(*)::text FROM model_invocations"));
    }

    private async Task<ApiClient> DeviceAsync(BookingShop shop) =>
        await shop.SignInAsync(await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

    /// <summary>A session through to a pending request, at the first offered time.</summary>
    private static async Task<Guid> SubmitAsync(ApiClient device, Guid service)
    {
        var session = await StartAsync(device);
        await ReadAsync(await IntakeAsync(device, session.SessionId, Safe));
        var offers = await TimesAsync(device, session.SessionId, service);
        var submitted = await ReadAsync(await RequestAsync(device, session.SessionId, Request(offers[0].OfferId)));
        Assert.Equal("Pending", submitted.Outcome!.Status);
        return session.SessionId;
    }

    private static CounterRequestRequest Request(Guid offer) => new(Guid.NewGuid(), offer, "Ada Lovelace", "+49 30 1234567");

    private static async Task<CounterSessionResponse> StartAsync(ApiClient device) =>
        await ReadAsync(await device.Http.PostAsync("/api/counter/sessions", null, Ct));

    private static Task<HttpResponseMessage> IntakeAsync(ApiClient device, Guid session, CounterIntakeRequest request) =>
        device.Http.PostAsJsonAsync($"/api/counter/sessions/{session}/intake", request, Ct);

    private static async Task<IReadOnlyList<CounterOffer>> TimesAsync(ApiClient device, Guid session, Guid service)
    {
        using var response = await device.Http.PostAsJsonAsync(
            $"/api/counter/sessions/{session}/times", new CounterTimesRequest(service, null), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var offers = (await response.Content.ReadFromJsonAsync<CounterOfferList>(Ct))!.Items;
        Assert.NotEmpty(offers);
        return offers;
    }

    private static Task<HttpResponseMessage> RequestAsync(ApiClient device, Guid session, CounterRequestRequest request) =>
        device.Http.PostAsJsonAsync($"/api/counter/sessions/{session}/request", request, Ct);

    private static async Task<CounterSessionResponse> GetAsync(ApiClient device, Guid session) =>
        (await device.Http.GetFromJsonAsync<CounterSessionResponse>($"/api/counter/sessions/{session}", Ct))!;

    private static async Task<HttpStatusCode> GetStatusAsync(ApiClient client, Guid session)
    {
        using var response = await client.Http.GetAsync($"/api/counter/sessions/{session}", Ct);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> CloseAsync(ApiClient device, Guid session)
    {
        using var response = await device.Http.PostAsync($"/api/counter/sessions/{session}/close", null, Ct);
        return response.StatusCode;
    }

    private static async Task<CounterSessionResponse> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(
                response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
            return (await response.Content.ReadFromJsonAsync<CounterSessionResponse>(Ct))!;
        }
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(type, problem.GetProperty("type").GetString());
    }

    private Task<string> SqlAsync(BookingShop shop, string sql) => fixture.ReadAsTenantAsync(shop.TenantId, sql, Ct);

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();

    private sealed class TimingOut : IHazardCheck
    {
        public Handoff? BeforeModel(string? customerText) =>
            throw new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromMilliseconds(1));
    }
}
