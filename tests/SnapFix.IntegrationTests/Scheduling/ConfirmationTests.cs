using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Scheduling;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.IntegrationTests.Conversations;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Jobs;
using BookingShop = SnapFix.IntegrationTests.Scheduling.BookingTests.BookingShop;

namespace SnapFix.IntegrationTests.Scheduling;

/// <summary>The staff API, the confirmation message and its delivery (ADR 0006). Each delivery waits until a test runs it.</summary>
public sealed class ConfirmationTests(IntegrationFixture fixture)
{
    private static readonly Guid Staff = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- The staff API ---

    [Fact]
    public async Task Owners_and_staff_confirm_from_the_list_and_the_customer_gets_what_was_accepted()
    {
        await using var shop = await StartAsync();
        var service = await shop.AddServiceAsync(60, 50, 90);
        foreach (var (email, hour) in new[] { (shop.Account.OwnerEmail, 10), (await shop.Account.AddStaffAsync(fixture.Api.Services), 12) })
        {
            using var client = await shop.SignInAsync(email);
            await shop.ProposeAsync(service, hour);
            var proposal = Assert.Single((await ProposalsAsync(client)).Items);
            Assert.Equal(new BookingTerms("Repair", 60, "Priced", "50.00", "90.00", "EUR"), proposal.Terms);
            Assert.Equal(proposal.Terms, proposal.CurrentTerms);
            Assert.Equal($"{hour}:00 +02:00 Europe/Berlin", $"{proposal.Time.StartsAt:HH:mm zzz} {proposal.Time.TimeZone}");

            var confirmed = await ReadAsync(await ConfirmAsync(client, proposal), HttpStatusCode.Created);

            Assert.True(confirmed.MessageQueued);
            Assert.Empty((await ProposalsAsync(client)).Items);
            var appointment = (await AppointmentsAsync(client)).Items.Single(a => a.Id == confirmed.AppointmentId);
            Assert.Equal(("Queued", 0), (appointment.Confirmation, appointment.Warnings.Count));
            var page = (await client.Http.GetFromJsonAsync<MessagePage>($"/api/conversations/{shop.Conversation}/messages", Ct))!;
            Assert.Equal(("Confirmation", "Queued", null), (page.Items[0].Origin, page.Items[0].Status, page.Items[0].ClientMessageId));
            Assert.Equal(
                $"""
                Your appointment is confirmed.
                Repair
                Monday, 1 June 2026, {hour}:00 (UTC+02:00) to {hour + 1}:00 (UTC+02:00), Europe/Berlin
                The shop's listed estimate: EUR 50.00 to 90.00. The shop confirms the final price.
                """.ReplaceLineEndings("\n"),
                page.Items[0].Text);
        }
    }

    [Fact]
    public async Task Every_route_needs_a_sign_in_the_antiforgery_header_and_the_right_shop()
    {
        await using var shop = await StartAsync();
        await using var other = await StartAsync();
        using var owner = await shop.SignInAsync();
        using var stranger = await other.SignInAsync();
        using var anonymous = fixture.Api.CreateApiClient();
        await anonymous.RefreshAntiforgeryTokenAsync(Ct);
        var service = await shop.AddServiceAsync(60);
        await shop.ProposeAsync(service, 10);
        var proposal = Assert.Single((await ProposalsAsync(owner)).Items);

        Assert.Empty((await ProposalsAsync(stranger)).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await ConfirmAsync(stranger, proposal)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(stranger, $"proposals/{proposal.Id}/reject"));
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(stranger, $"conversations/{shop.Conversation}/resume"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await ConfirmAsync(anonymous, proposal)).StatusCode);
        foreach (var path in new[] { "proposals", "appointments" })
        {
            using var response = await anonymous.Http.GetAsync($"/api/{path}", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var appointment = (await ReadAsync(await ConfirmAsync(owner, proposal), HttpStatusCode.Created)).AppointmentId;
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(stranger, $"appointments/{appointment}/cancel"));
        Assert.Empty((await AppointmentsAsync(stranger)).Items);
        foreach (var path in new[]
        {
            $"proposals/{proposal.Id}/reject", $"appointments/{appointment}/cancel", $"conversations/{shop.Conversation}/resume",
        })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(anonymous, path));
        }

        owner.RemoveAntiforgeryToken();
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(owner, $"appointments/{appointment}/cancel"));
        Assert.Equal("Confirmed", await ReadAsync(shop, "SELECT status FROM appointments"));
    }

    [Fact]
    public async Task Every_refusal_has_its_own_problem_type_and_changes_nothing()
    {
        await using var shop = await StartAsync();
        using var client = await shop.SignInAsync();
        var service = await shop.AddServiceAsync(60, 50, 90);
        await shop.ProposeAsync(service, 10);
        var proposal = Assert.Single((await ProposalsAsync(client)).Items);

        var later = proposal with { Time = proposal.Time with { StartsAt = proposal.Time.StartsAt.AddHours(1), EndsAt = proposal.Time.EndsAt.AddHours(1) } };
        await AssertProblemAsync(await ConfirmAsync(client, later), ProblemTypes.ChangesNotAccepted);
        var never = proposal with { Time = proposal.Time with { StartsAt = proposal.Time.StartsAt.AddHours(12), EndsAt = proposal.Time.EndsAt.AddHours(12) } };
        await AssertProblemAsync(await ConfirmAsync(client, never), ProblemTypes.SlotUnavailable);
        await AssertProblemAsync(await ConfirmAsync(client, proposal with { ServiceId = Guid.NewGuid() }), ProblemTypes.ServiceUnavailable);
        await shop.SqlAsync("UPDATE services SET price_max = 95");
        var changed = await AssertProblemAsync(await ConfirmAsync(client, proposal), ProblemTypes.TermsChanged);
        Assert.Equal("95.00", changed.GetProperty("currentTerms").GetProperty("estimateMax").GetString());
        Assert.Equal("95.00", Assert.Single((await ProposalsAsync(client)).Items).CurrentTerms!.EstimateMax);
        foreach (var terms in new[]
        {
            proposal.Terms with { EstimateKind = "Unpriced" }, // with amounts
            proposal.Terms with { EstimateMin = null },
            proposal.Terms with { EstimateMax = "-1" },
            proposal.Terms with { EstimateKind = "Free" },
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await ConfirmAsync(client, proposal with { CurrentTerms = terms })).StatusCode);
        }

        Assert.Equal(0, await shop.CountAsync());
        Assert.Equal("0", await ReadAsync(shop, "SELECT count(*)::text FROM messages"));
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(client, $"proposals/{proposal.Id}/reject"));
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(client, $"proposals/{proposal.Id}/reject"));
        await AssertProblemAsync(await ConfirmAsync(client, proposal), ProblemTypes.ProposalDecided);
    }

    // --- Repeats ---

    [Fact]
    public async Task Confirming_many_times_at_once_gives_one_appointment_and_one_message()
    {
        await using var shop = await StartAsync(capacity: 5);
        using var client = await shop.SignInAsync();
        await shop.ProposeAsync(await shop.AddServiceAsync(60), 10);
        var proposal = Assert.Single((await ProposalsAsync(client)).Items);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ConfirmAsync(client, proposal)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Single((await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync(Ct)))).Distinct());
        Assert.Equal(1, await shop.CountAsync());
        Assert.Equal("1", await ReadAsync(shop, "SELECT count(*)::text FROM messages"));
        Assert.Equal("1", await ReadAsync(shop, $"SELECT count(*)::text FROM jobs WHERE tenant_id = '{shop.TenantId}' AND kind = 'deliver-reply'"));

        // A retry gets the original answer, whatever the customer has done since.
        await StopAsync(shop);
        Assert.True((await ReadAsync(await ConfirmAsync(client, proposal), HttpStatusCode.OK)).MessageQueued);
    }

    [Fact]
    public async Task A_staff_reply_whose_ID_is_the_appointments_neither_blocks_nor_replaces_the_confirmation()
    {
        await using var shop = await StartAsync();
        using var client = await shop.SignInAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), 10);
        var selection = await shop.SelectionAsync(proposal);
        await using var open = await shop.BeginAsync();
        var appointment = (await open.ConfirmAsync(proposal, selection)).AppointmentId!.Value;
        await open.EndAsync(commit: true);

        using var reply = await client.Http.PostAsJsonAsync(
            $"/api/conversations/{shop.Conversation}/replies", new ReplyRequest(appointment, "unrelated"), Ct);

        Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
        Assert.Equal("Confirmation,Staff", await ReadAsync(shop, "SELECT string_agg(origin, ',' ORDER BY origin) FROM messages"));

        // The database: one confirmation per appointment, in its own conversation, with a user.
        const string copy = "INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, origin, appointment_id, sender_user_id, status, text, received_at) "
            + "SELECT gen_random_uuid(), tenant_id, {0}, channel, direction, origin, appointment_id, {1}, 'Queued', text, received_at FROM messages WHERE origin = 'Confirmation'";
        var elsewhere = await shop.AddConversationAsync();
        foreach (var (sql, constraint) in new[]
        {
            (string.Format(null, copy, "conversation_id", "sender_user_id"), "ix_messages_tenant_id_appointment_id"),
            (string.Format(null, copy, "conversation_id", "NULL"), "ck_messages_direction"),
            ($"UPDATE messages SET conversation_id = '{elsewhere}' WHERE origin = 'Confirmation'", "fk_messages_appointment_tenant_id_appointment_id_conversation_"),
            ("UPDATE messages SET origin = NULL", "ck_messages_direction"),
            ("UPDATE messages SET origin = 'Assistant' WHERE origin = 'Staff'", "ck_messages_direction"),
            ("UPDATE messages SET status = 'Cancelled'", "ck_messages_direction"),
        })
        {
            Assert.Equal(constraint, (await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync(sql))).ConstraintName);
        }
    }

    [Fact]
    public async Task If_the_message_cannot_be_saved_nothing_is_booked()
    {
        await using var shop = await StartAsync();
        using var client = await shop.SignInAsync();
        await shop.ProposeAsync(await shop.AddServiceAsync(60), 10);
        var proposal = Assert.Single((await ProposalsAsync(client)).Items);
        var name = $"fail_{Guid.NewGuid():N}";
        await AsMigratorAsync($"""
            CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''no''; END';
            CREATE TRIGGER {name} BEFORE INSERT ON messages FOR EACH ROW WHEN (NEW.tenant_id = '{shop.TenantId}') EXECUTE FUNCTION {name}();
            """);
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await ConfirmAsync(client, proposal)).StatusCode);
        }
        finally
        {
            await AsMigratorAsync($"DROP TRIGGER {name} ON messages; DROP FUNCTION {name}();");
        }

        Assert.Equal(0, await shop.CountAsync());
        Assert.Single((await ProposalsAsync(client)).Items);
        await ReadAsync(await ConfirmAsync(client, proposal), HttpStatusCode.Created);
    }

    // --- Opt-out ---

    [Fact]
    public async Task An_opted_out_customer_can_be_booked_without_a_message_which_stays_so()
    {
        await using var shop = await StartAsync();
        using var client = await shop.SignInAsync();
        await shop.ProposeAsync(await shop.AddServiceAsync(60), 10);
        await StopAsync(shop);
        var proposal = Assert.Single((await ProposalsAsync(client)).Items);
        Assert.True(proposal.IsOptedOut);

        await AssertProblemAsync(await ConfirmAsync(client, proposal), ProblemTypes.ContactOptedOut);
        Assert.Equal(0, await shop.CountAsync());
        var booked = await ReadAsync(await ConfirmAsync(client, proposal, noMessage: true), HttpStatusCode.Created);
        await ConsentAsync(shop, "OptedIn");
        var repeated = await ReadAsync(await ConfirmAsync(client, proposal, noMessage: true), HttpStatusCode.OK);

        Assert.Equal((booked, false), (repeated, booked.MessageQueued));
        Assert.Equal("0", await ReadAsync(shop, "SELECT count(*)::text FROM messages WHERE direction = 'Outbound'"));
        Assert.Equal("None", Assert.Single((await AppointmentsAsync(client)).Items).Confirmation);
        Assert.Equal(("None", false), await CancelAsync(client, booked.AppointmentId));
    }

    [Fact]
    public async Task A_STOP_that_is_being_stored_is_waited_for()
    {
        await using var shop = await StartAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), 10);
        var selection = await shop.SelectionAsync(proposal);
        await using var stop = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await stop.ExecuteAsync("SELECT 1 FROM customer_contacts FOR UPDATE", Ct);
        await stop.ExecuteAsync(ConsentSql(shop, "OptedOut"), Ct);

        var waiting = shop.ConfirmAsync(proposal, selection);
        await fixture.WaitUntilBlockedByAsync(stop, waiting, Ct);
        await stop.ExecuteAsync("COMMIT", Ct);

        Assert.Equal(ConfirmOutcome.OptedOut, (await waiting).Outcome);
        Assert.Equal(0, await shop.CountAsync());
    }

    [Fact]
    public async Task A_STOP_after_booking_blocks_the_queued_confirmation_and_the_appointment_stays()
    {
        await using var shop = await StartAsync();
        await using var delivery = await Delivery.BookAsync(fixture, shop);
        await StopAsync(shop);

        await delivery.RunAsync();

        Assert.Equal(("Blocked", 0), (await delivery.StatusAsync(), delivery.Attempts));
        Assert.Equal("true", await ReadAsync(shop, "SELECT (delivery_attempted_at IS NULL)::text FROM messages WHERE origin = 'Confirmation'"));
        Assert.Equal("Confirmed", await ReadAsync(shop, "SELECT status FROM appointments"));
    }

    // --- Cancelling ---

    [Fact]
    public async Task Cancelling_before_delivery_starts_means_it_never_does()
    {
        await using var shop = await StartAsync();
        await using var delivery = await Delivery.BookAsync(fixture, shop);
        using var client = await shop.SignInAsync();

        Assert.Equal(("NotSent", false), await CancelAsync(client, delivery.Appointment));
        Assert.Equal(("NotSent", false), await CancelAsync(client, delivery.Appointment));
        await delivery.RunAsync();

        Assert.Equal(("Cancelled", 0), (await delivery.StatusAsync(), delivery.Attempts));
        Assert.Equal(("NotSent", false), await CancelAsync(client, delivery.Appointment));
        Assert.Empty((await AppointmentsAsync(client)).Items);
    }

    [Fact]
    public async Task Delivery_waits_for_a_cancellation_in_progress()
    {
        await using var shop = await StartAsync();
        await using var delivery = await Delivery.BookAsync(fixture, shop);
        await using var open = await shop.BeginAsync();
        var result = await open.Scope.ServiceProvider.GetRequiredService<CancelAppointment>().HandleAsync(delivery.Appointment, Staff, Ct);
        Assert.Equal(ConfirmationDelivery.NotSent, result.Confirmation);

        var running = delivery.RunAsync();
        await fixture.WaitUntilBlockedByAsync(open.Connection, running, Ct);
        await open.EndAsync(commit: true);
        await running;

        Assert.Equal(("Cancelled", 0), (await delivery.StatusAsync(), delivery.Attempts));
    }

    /// <summary>The first attempt's answer was lost. Staff cannot know, so its retry is stopped and they follow up.</summary>
    [Theory]
    [InlineData(true, "Sent", "Sent", true)]
    [InlineData(false, "Cancelled", "NotSent", false)]
    public async Task Cancelling_while_a_retry_is_pending_stops_it_and_keeps_what_the_first_attempt_did(
        bool reachedCustomer, string status, string confirmation, bool followUp)
    {
        await using var shop = await StartAsync();
        await using var delivery = await Delivery.BookAsync(fixture, shop);
        if (reachedCustomer)
        {
            delivery.Channel.AfterHandOver = _ => throw new InvalidOperationException("the answer was lost");
        }
        else
        {
            delivery.Fails = true;
        }

        using var client = await shop.SignInAsync();
        await delivery.RunAsync();
        Assert.Equal(("Queued", 1), (await delivery.StatusAsync(), delivery.Attempts));

        Assert.Equal(("MayBeDelivered", true), await CancelAsync(client, delivery.Appointment));
        await delivery.RetryAsync();

        Assert.Equal((status, 1), (await delivery.StatusAsync(), delivery.Attempts));
        Assert.Equal((confirmation, followUp), await CancelAsync(client, delivery.Appointment));
    }

    [Fact]
    public async Task Cancelling_during_the_hand_over_lets_it_finish_and_tells_staff()
    {
        await using var shop = await StartAsync();
        await using var delivery = await Delivery.BookAsync(fixture, shop);
        CancelResult? result = null;
        delivery.DuringHandOver = async () => result = await shop.CancelWithResultAsync(delivery.Appointment, Staff);

        await delivery.RunAsync();

        Assert.Equal(new CancelResult(CancelOutcome.Cancelled, ConfirmationDelivery.MayBeDelivered), result);
        Assert.Equal("Sent", await delivery.StatusAsync());
        Assert.Single(delivery.Channel.HandedOver);
        Assert.Equal(ConfirmationDelivery.Sent, (await shop.CancelWithResultAsync(delivery.Appointment, Staff)).Confirmation);
    }

    // --- Handling ---

    [Fact]
    public async Task A_reply_or_a_rejection_lets_staff_handle_the_conversation_until_it_is_resumed()
    {
        await using var shop = await StartAsync();
        using var client = await shop.SignInAsync();
        Task<ConversationHandling> HandlingAsync() => HandlingOf(client, shop.Conversation);
        var assistant = new ConversationHandling("Assistant", null, false, null, false);
        Assert.Equal(assistant, await HandlingAsync());
        var reply = new ReplyRequest(Guid.NewGuid(), "Hello");
        Task<HttpResponseMessage> ReplyAsync() => client.Http.PostAsJsonAsync($"/api/conversations/{shop.Conversation}/replies", reply, Ct);

        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), 10);
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(client, $"proposals/{proposal}/reject"));
        Assert.Equal(new ConversationHandling("Staff", "ProposalRejected", true, null, false), await HandlingAsync());
        Assert.Equal(HttpStatusCode.Created, (await ReplyAsync()).StatusCode);
        Assert.Equal(new ConversationHandling("Staff", "StaffReply", false, null, false), await HandlingAsync());
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(client, $"conversations/{shop.Conversation}/resume"));
            Assert.Equal(assistant, await HandlingAsync());
        }

        Assert.Equal(HttpStatusCode.OK, (await ReplyAsync()).StatusCode); // repeated
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(client, $"proposals/{proposal}/reject")); // repeated
        Assert.Equal(assistant, await HandlingAsync());
        var list = (await client.Http.GetFromJsonAsync<ConversationPage>("/api/conversations", Ct))!;
        Assert.Equal(assistant, list.Items.Single(c => c.Id == shop.Conversation).Handling);
    }

    // --- Warnings ---

    [Theory]
    [InlineData("UPDATE opening_periods SET closes_minute = 645", "OutsideHours")]
    [InlineData("UPDATE opening_periods SET weekday = 2", "OutsideHours")]
    [InlineData("INSERT INTO closures (id, tenant_id, first_date, last_date, start_minute, end_minute, version) SELECT gen_random_uuid(), tenant_id, '2026-06-01', '2026-06-01', 630, 640, 1 FROM shop_profiles", "Closed")]
    [InlineData("INSERT INTO closures (id, tenant_id, first_date, last_date, start_minute, end_minute, version) SELECT gen_random_uuid(), tenant_id, '2026-06-01', '2026-06-01', 660, 700, 1 FROM shop_profiles", "")] // touches
    [InlineData("UPDATE shop_profiles SET time_zone = 'Europe/Paris'", "TimeZoneChanged")]
    [InlineData("UPDATE shop_profiles SET time_zone = 'Europe/Athens'", "TimeZoneChanged,OffsetChanged")]
    [InlineData("UPDATE services SET archived_at = now(), price_min = NULL, price_max = NULL, price_currency = NULL", "ServiceArchived")]
    [InlineData("UPDATE services SET price_max = 95", "ServiceChanged")]
    public async Task What_changed_since_is_a_warning_and_cancels_nothing(string change, string expected)
    {
        await using var shop = await StartAsync();
        using var client = await shop.SignInAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60, 50, 90), 10);
        await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal));
        await shop.SqlAsync(change);

        var appointment = Assert.Single((await AppointmentsAsync(client)).Items);

        Assert.Equal(expected, string.Join(",", appointment.Warnings));
        Assert.Equal("10:00 +02:00 Europe/Berlin", $"{appointment.Time.StartsAt:HH:mm zzz} {appointment.Time.TimeZone}");
    }

    [Fact]
    public async Task Only_the_appointments_in_an_overfull_stretch_are_warned_about()
    {
        await using var shop = await StartAsync(capacity: 2);
        using var client = await shop.SignInAsync();
        var service = await shop.AddServiceAsync(60);
        foreach (var hour in new[] { 10, 10, 11 })
        {
            var proposal = await shop.ProposeAsync(service, hour, 0, await shop.AddConversationAsync());
            await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal));
        }

        await shop.SqlAsync("UPDATE shop_profiles SET capacity = 1");

        Assert.Equal(["OverCapacity", "OverCapacity", ""], (await AppointmentsAsync(client)).Items.Select(a => string.Join(",", a.Warnings)));
    }

    // --- Helpers ---

    private async Task<BookingShop> StartAsync(int capacity = 1)
    {
        var shop = await BookingTests.StartAsync(fixture, capacity);
        await HoldDeliveriesAsync(shop);
        return shop;
    }

    /// <summary>An earlier job of the conversation that no runner knows, so that no runner delivers anything in it.</summary>
    private static Task HoldDeliveriesAsync(BookingShop shop) => shop.SqlAsync($"""
        INSERT INTO jobs (id, tenant_id, kind, subject_id, ordering_key, status, attempts, created_at, available_at)
        VALUES ('{Guid.NewGuid()}', '{shop.TenantId}', 'held', '{shop.Conversation}', '{shop.Conversation}', 'Pending', 0, now(), now())
        """);

    private static Task<ProposalList> ProposalsAsync(ApiClient client) =>
        client.Http.GetFromJsonAsync<ProposalList>("/api/proposals", Ct)!;

    private static Task<AppointmentList> AppointmentsAsync(ApiClient client) =>
        client.Http.GetFromJsonAsync<AppointmentList>("/api/appointments", Ct)!;

    private static Task<HttpResponseMessage> ConfirmAsync(ApiClient client, ProposalResponse proposal, bool noMessage = false) =>
        client.Http.PostAsJsonAsync(
            $"/api/proposals/{proposal.Id}/confirm",
            new ConfirmProposalRequest(
                proposal.ServiceId, proposal.Time.StartsAt, proposal.Time.EndsAt, proposal.CurrentTerms!, false, noMessage),
            Ct);

    private static async Task<ConfirmProposalResponse> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ConfirmProposalResponse>(Ct))!;
    }

    private static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, string type)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(type, problem.GetProperty("type").GetString());
        return problem;
    }

    private static async Task<HttpStatusCode> PostAsync(ApiClient client, string path)
    {
        using var response = await client.Http.PostAsync($"/api/{path}", null, Ct);
        return response.StatusCode;
    }

    private static async Task<(string, bool)> CancelAsync(ApiClient client, Guid appointment)
    {
        using var response = await client.Http.PostAsync($"/api/appointments/{appointment}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cancelled = (await response.Content.ReadFromJsonAsync<CancelAppointmentResponse>(Ct))!;
        return (cancelled.Confirmation, cancelled.CustomerMayHaveConfirmation);
    }

    private static async Task<ConversationHandling> HandlingOf(ApiClient client, Guid conversation) =>
        (await client.Http.GetFromJsonAsync<MessagePage>($"/api/conversations/{conversation}/messages", Ct))!.Handling;

    private Task<string> ReadAsync(BookingShop shop, string sql) => fixture.ReadAsTenantAsync(shop.TenantId, sql, Ct);

    private static Task StopAsync(BookingShop shop) => ConsentAsync(shop, "OptedOut");

    private static Task ConsentAsync(BookingShop shop, string change) => shop.SqlAsync(ConsentSql(shop, change));

    private static string ConsentSql(BookingShop shop, string change)
    {
        var id = Guid.NewGuid();
        return $"""
            INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, text, received_at)
            VALUES ('{id}', '{shop.TenantId}', '{shop.Conversation}', 'Simulated', 'Inbound', '{id}', 'keyword', now());
            INSERT INTO consent_events (id, tenant_id, contact_id, message_id, change, locale, occurred_at)
            VALUES ('{id}', '{shop.TenantId}', '{shop.Conversation}', '{id}', '{change}', 'en', now())
            """;
    }

    private async Task AsMigratorAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(fixture.MigratorConnectionString);
        await connection.OpenAsync(Ct);
        await connection.ExecuteAsync(sql, Ct);
    }

    /// <summary>A booked appointment whose confirmation only this test's runner delivers, through the real handler.</summary>
    private sealed class Delivery(
        IntegrationFixture fixture, BookingShop shop, JobHarness jobs, DeliveryTests.ScriptedChannel channel, Guid appointment, Guid job)
        : IAsyncDisposable
    {
        private int _attempts;

        public Guid Appointment => appointment;

        public DeliveryTests.ScriptedChannel Channel => channel;

        public int Attempts => _attempts;

        public bool Fails { get; set; }

        public Func<Task> DuringHandOver { get; set; } = () => Task.CompletedTask;

        public static async Task<Delivery> BookAsync(IntegrationFixture fixture, BookingShop shop)
        {
            var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), 10);
            var confirmed = await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal));
            Assert.Equal(ConfirmOutcome.Confirmed, confirmed.Outcome);

            var channel = new DeliveryTests.ScriptedChannel();
            var jobs = await JobHarness.CreateAsync(fixture, addHandler: (services, kind) =>
            {
                services.AddScoped<ContactConsent>();
                services.AddSingleton<IOutboundChannel>(channel);
                services.AddJobHandler<DeliverReply>(kind);
            });
            var job = Guid.Parse(await fixture.ReadAsTenantAsync(
                shop.TenantId, $"SELECT id::text FROM jobs WHERE ordering_key = '{shop.Conversation}' AND kind = 'deliver-reply'", Ct));
            await shop.SqlAsync($"""
                UPDATE jobs SET kind = '{jobs.Kind}' WHERE id = '{job}';
                UPDATE jobs SET status = 'Succeeded', finished_at = now() WHERE ordering_key = '{shop.Conversation}' AND kind = 'held'
                """);
            var delivery = new Delivery(fixture, shop, jobs, channel, confirmed.AppointmentId!.Value, job);
            channel.BeforeHandOver = async (_, _) =>
            {
                Interlocked.Increment(ref delivery._attempts);
                await delivery.DuringHandOver();
                if (delivery.Fails)
                {
                    throw new InvalidOperationException("broken");
                }
            };
            return delivery;
        }

        public Task<bool> RunAsync() => jobs.Runner.RunNextAsync(Ct);

        public async Task RetryAsync()
        {
            await jobs.MakeDueAsync(job);
            Assert.True(await RunAsync());
        }

        public Task<string> StatusAsync() => fixture.ReadAsTenantAsync(
            shop.TenantId, $"SELECT status FROM messages WHERE appointment_id = '{appointment}'", Ct);

        public ValueTask DisposeAsync() => jobs.DisposeAsync();
    }
}
