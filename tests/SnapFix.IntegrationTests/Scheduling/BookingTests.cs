using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Scheduling;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Scheduling;

/// <summary>
/// Offers, proposals and the staff commands (ADR 0006), against real PostgreSQL. Races use independent transactions and
/// wait until PostgreSQL reports the blocked one, so they are not left to timing.
/// </summary>
public sealed class BookingTests(IntegrationFixture fixture)
{
    private const string Berlin = "Europe/Berlin";

    /// <summary>Monday 1 June 2026, 07:00 in Berlin.</summary>
    private static readonly Instant Monday7Am = Instant.FromUtc(2026, 6, 1, 5, 0);

    private static readonly Guid Staff = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- The path ---

    [Fact]
    public async Task A_confirmed_proposal_occupies_its_bench_until_it_is_cancelled()
    {
        await using var shop = await StartAsync();
        var service = await shop.AddServiceAsync(60, 50, 90);
        var proposal = await shop.ProposeAsync(service, hour: 10);
        Assert.Contains("10:00", await shop.StartsAsync(service)); // a proposal holds nothing

        var confirmed = await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal));

        Assert.Equal(ConfirmOutcome.Confirmed, confirmed.Outcome);
        Assert.Equal(["09:00", "11:00", "11:15"], (await shop.StartsAsync(service)).Take(3));
        var appointment = await shop.AppointmentAsync(confirmed.AppointmentId!.Value);
        Assert.Equal((Staff, Berlin, 7200), (appointment.ConfirmedByUserId, appointment.Time.TimeZone, appointment.Time.StartOffsetSeconds));
        Assert.Equal(new ServiceTerms("Repair", 60, ServiceEstimate.Priced(50, 90, "EUR")), appointment.Terms);
        Assert.Equal(ProposalStatus.Confirmed, (await shop.ProposalAsync(proposal)).Status);

        Assert.Equal(CancelOutcome.Cancelled, await shop.CancelAsync(appointment.Id, Staff));
        Assert.Equal(CancelOutcome.Repeated, await shop.CancelAsync(appointment.Id, Guid.NewGuid()));

        var cancelled = await shop.AppointmentAsync(appointment.Id);
        Assert.Equal((AppointmentStatus.Cancelled, Staff), (cancelled.Status, cancelled.CancelledByUserId));
        Assert.NotNull(cancelled.CancelledAt);
        Assert.Equal(["09:00", "09:15"], (await shop.StartsAsync(service)).Take(2));
    }

    [Fact]
    public async Task Another_shop_finds_nothing_to_request_confirm_reject_or_cancel()
    {
        await using var shop = await StartAsync();
        await using var other = await StartAsync();
        var service = await shop.AddServiceAsync(60);
        var proposal = await shop.ProposeAsync(service, hour: 10);
        var selection = await shop.SelectionAsync(proposal);
        var offer = (await shop.ProposalAsync(proposal)).OfferedSlotId;

        Assert.Equal(RequestOutcome.UnknownOffer, (await other.RequestAsync(shop.Conversation, service, offer)).Outcome);
        Assert.Equal(RequestOutcome.UnknownOffer, (await other.RequestAsync(other.Conversation, service, offer)).Outcome);
        Assert.Equal(ConfirmOutcome.UnknownProposal, (await other.ConfirmAsync(proposal, selection)).Outcome);
        Assert.Equal(RejectOutcome.UnknownProposal, await other.RejectAsync(proposal));
        var confirmed = await shop.ConfirmAsync(proposal, selection);
        Assert.Equal(CancelOutcome.UnknownAppointment, await other.CancelAsync(confirmed.AppointmentId!.Value, Staff));
        Assert.Equal(AppointmentStatus.Confirmed, (await shop.AppointmentAsync(confirmed.AppointmentId.Value)).Status);
    }

    // --- Capacity ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_transactions_competing_for_the_last_bench_with_different_services_give_one_appointment(bool firstCommits)
    {
        await using var shop = await StartAsync();
        var first = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var second = await shop.ProposeAsync(await shop.AddServiceAsync(90), hour: 9, minute: 30, await shop.AddConversationAsync());
        var firstSelection = await shop.SelectionAsync(first);
        var secondSelection = await shop.SelectionAsync(second);

        await using var winner = await shop.BeginAsync();
        Assert.Equal(ConfirmOutcome.Confirmed, (await winner.ConfirmAsync(first, firstSelection)).Outcome);
        var waiting = shop.ConfirmAsync(second, secondSelection);
        await fixture.WaitUntilBlockedByAsync(winner.Connection, waiting, Ct);
        await winner.EndAsync(commit: firstCommits);

        Assert.Equal(firstCommits ? ConfirmOutcome.SlotUnavailable : ConfirmOutcome.Confirmed, (await waiting).Outcome);
        Assert.Equal(1, await shop.CountAsync());
    }

    [Fact]
    public async Task With_three_benches_exactly_three_of_six_simultaneous_confirmations_succeed()
    {
        await using var shop = await StartAsync(capacity: 3);
        Guid[] services = [await shop.AddServiceAsync(60), await shop.AddServiceAsync(45)];
        var proposals = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            // All overlap at 10:15-10:30, through different intervals and services.
            proposals.Add(await shop.ProposeAsync(services[i % 2], hour: 10, minute: 15 * (i % 2), await shop.AddConversationAsync()));
        }

        var selections = new List<StaffSelection>();
        foreach (var proposal in proposals)
        {
            selections.Add(await shop.SelectionAsync(proposal));
        }

        var results = await Task.WhenAll(proposals.Zip(selections, shop.ConfirmAsync));

        Assert.Equal(3, results.Count(r => r.Outcome == ConfirmOutcome.Confirmed));
        Assert.Equal(3, results.Count(r => r.Outcome == ConfirmOutcome.SlotUnavailable));
        Assert.Equal(3, await shop.CountAsync());
    }

    [Fact]
    public async Task Capacity_counts_the_peak_so_touching_bookings_share_a_bench()
    {
        await using var shop = await StartAsync(capacity: 2);
        var half = await shop.AddServiceAsync(30);
        var hour = await shop.AddServiceAsync(60);
        foreach (var minute in new[] { 0, 30 })
        {
            var proposal = await shop.ProposeAsync(half, hour: 10, minute, await shop.AddConversationAsync());
            Assert.Equal(ConfirmOutcome.Confirmed, (await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal))).Outcome);
        }

        var spanning = await shop.ProposeAsync(hour, hour: 10);

        Assert.Equal(ConfirmOutcome.Confirmed, (await shop.ConfirmAsync(spanning, await shop.SelectionAsync(spanning))).Outcome);
        Assert.DoesNotContain("10:15", await shop.StartsAsync(half));
    }

    [Fact]
    public async Task Another_shops_booking_neither_blocks_nor_counts()
    {
        await using var shop = await StartAsync();
        await using var other = await StartAsync();
        var mine = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var theirs = await other.ProposeAsync(await other.AddServiceAsync(60), hour: 10);
        var selection = await shop.SelectionAsync(mine);

        await using var open = await other.BeginAsync();
        Assert.Equal(ConfirmOutcome.Confirmed, (await open.ConfirmAsync(theirs, await other.SelectionAsync(theirs))).Outcome);

        Assert.Equal(ConfirmOutcome.Confirmed, (await shop.ConfirmAsync(mine, selection)).Outcome);
    }

    [Fact]
    public async Task Booking_refuses_a_transaction_whose_snapshot_could_predate_the_lock()
    {
        await using var shop = await StartAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var selection = await shop.SelectionAsync(proposal);

        await Assert.ThrowsAsync<InvalidOperationException>(() => shop.InScopeAsync(async services =>
        {
            await using var transaction = await services.GetRequiredService<AppDbContext>().Database
                .BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
            await services.GetRequiredService<AppDbContext>().Database.ExecuteSqlAsync(
                $"SELECT set_config('app.tenant_id', {shop.TenantId.ToString()}, true)", Ct);
            return await services.GetRequiredService<ConfirmProposal>().HandleAsync(proposal, selection, Staff, Ct);
        }));
        Assert.Equal(0, await shop.CountAsync());
    }

    // --- Repeats ---

    [Fact]
    public async Task Confirming_the_same_proposal_twice_at_once_gives_one_appointment()
    {
        await using var shop = await StartAsync(capacity: 5);
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var selection = await shop.SelectionAsync(proposal);

        await using var first = await shop.BeginAsync();
        var confirmed = await first.ConfirmAsync(proposal, selection);
        var waiting = shop.ConfirmAsync(proposal, selection);
        await fixture.WaitUntilBlockedByAsync(first.Connection, waiting, Ct);
        await first.EndAsync(commit: true);

        Assert.Equal(new ConfirmResult(ConfirmOutcome.Repeated, confirmed.AppointmentId, MessageQueued: true), await waiting);
        Assert.Equal(
            ConfirmOutcome.AlreadyDecided,
            (await shop.ConfirmAsync(proposal, selection with { StartsAt = selection.StartsAt.AddHours(1), EndsAt = selection.EndsAt.AddHours(1) })).Outcome);
        Assert.Equal(1, await shop.CountAsync());

        // Even if the command were wrong, the database allows one.
        var error = await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync(
            "INSERT INTO appointments SELECT (jsonb_populate_record(a, jsonb_build_object('id', gen_random_uuid()))).* FROM appointments a"));
        Assert.Equal("ix_appointments_tenant_id_proposal_id", error.ConstraintName);
    }

    [Fact]
    public async Task A_new_request_supersedes_the_pending_one_and_decided_proposals_cannot_be_confirmed()
    {
        await using var shop = await StartAsync();
        var service = await shop.AddServiceAsync(60);
        var old = await shop.ProposeAsync(service, hour: 10);
        var oldSelection = await shop.SelectionAsync(old);
        var latest = await shop.ProposeAsync(service, hour: 12);
        var latestSelection = await shop.SelectionAsync(latest);
        var repeated = await shop.RequestAsync(shop.Conversation, service, (await shop.ProposalAsync(latest)).OfferedSlotId);

        Assert.Equal((RequestOutcome.Repeated, latest), repeated);
        Assert.Equal(ProposalStatus.Superseded, (await shop.ProposalAsync(old)).Status);
        Assert.Equal(ConfirmOutcome.AlreadyDecided, (await shop.ConfirmAsync(old, oldSelection)).Outcome);

        Assert.Equal(RejectOutcome.Rejected, await shop.RejectAsync(latest));
        Assert.Equal(RejectOutcome.Repeated, await shop.RejectAsync(latest));
        Assert.Equal(ConfirmOutcome.AlreadyDecided, (await shop.ConfirmAsync(latest, latestSelection)).Outcome);
        Assert.Equal(Staff, (await shop.ProposalAsync(latest)).DecidedByUserId);
        Assert.Equal(0, await shop.CountAsync());
    }

    // --- Slot identity ---

    [Fact]
    public async Task An_offer_is_bound_to_its_conversation_and_service()
    {
        await using var shop = await StartAsync();
        var service = await shop.AddServiceAsync(60);
        var sameLength = await shop.AddServiceAsync(60);
        var conversation = await shop.AddConversationAsync();
        var offer = await shop.OfferAsync(service, 10, 0, shop.Conversation);

        Assert.Equal(RequestOutcome.UnknownOffer, (await shop.RequestAsync(conversation, service, offer)).Outcome);
        Assert.Equal(RequestOutcome.UnknownOffer, (await shop.RequestAsync(shop.Conversation, sameLength, offer)).Outcome);
        Assert.Equal(RequestOutcome.UnknownOffer, (await shop.RequestAsync(shop.Conversation, service, Guid.NewGuid())).Outcome);
        Assert.Equal(RequestOutcome.Proposed, (await shop.RequestAsync(shop.Conversation, service, offer)).Outcome);

        // The database agrees, for conversation and service.
        foreach (var column in new[] { $"conversation_id = '{conversation}'", $"service_id = '{sameLength}'" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync($"UPDATE appointment_proposals SET {column}"));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        }
    }

    public static TheoryData<string> OfferInvalidations() =>
    [
        "UPDATE services SET archived_at = now(), price_min = NULL, price_max = NULL, price_currency = NULL",
        "UPDATE services SET price_max = 95",
        "UPDATE services SET price_min = NULL, price_max = NULL, price_currency = NULL",
        "UPDATE services SET duration_minutes = 45",
        "INSERT INTO closures (id, tenant_id, first_date, last_date, version) SELECT gen_random_uuid(), tenant_id, '2026-06-01', '2026-06-01', 1 FROM shop_profiles",
        "UPDATE shop_profiles SET time_zone = 'Europe/Paris'", // same instants, but not the clock the customer saw
    ];

    [Theory]
    [MemberData(nameof(OfferInvalidations))]
    public async Task A_changed_offer_must_be_chosen_again(string change)
    {
        await using var shop = await StartAsync();
        var service = await shop.AddServiceAsync(60, 50, 90);
        var offer = await shop.OfferAsync(service, 10, 0, shop.Conversation);
        await shop.SqlAsync(change);

        Assert.Equal(RequestOutcome.StaleOffer, (await shop.RequestAsync(shop.Conversation, service, offer)).Outcome);
    }

    [Theory]
    [InlineData(0, ConfirmOutcome.Confirmed)]
    [InlineData(1, ConfirmOutcome.SlotUnavailable)]
    public async Task Notice_is_judged_again_when_staff_confirm(int secondsLate, object expected)
    {
        await using var shop = await StartAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var selection = await shop.SelectionAsync(proposal);
        shop.Clock.Now = Monday7Am + Duration.FromHours(1) + Duration.FromSeconds(secondsLate);

        Assert.Equal((ConfirmOutcome)expected, (await shop.ConfirmAsync(proposal, selection)).Outcome);
    }

    [Theory]
    [InlineData("UPDATE services SET archived_at = now()", ConfirmOutcome.ServiceUnavailable)]
    [InlineData("UPDATE opening_periods SET opens_minute = 615", ConfirmOutcome.SlotUnavailable)]
    [InlineData("UPDATE opening_periods SET closes_minute = 645", ConfirmOutcome.SlotUnavailable)] // the end is judged too
    [InlineData("UPDATE services SET duration_minutes = 75", ConfirmOutcome.TermsChanged)]
    public async Task The_whole_interval_and_service_are_judged_again_when_staff_confirm(string change, object expected)
    {
        await using var shop = await StartAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var selection = await shop.SelectionAsync(proposal) with { AcceptsChanges = true };
        await shop.SqlAsync(change);

        Assert.Equal((ConfirmOutcome)expected, (await shop.ConfirmAsync(proposal, selection)).Outcome);
        Assert.Equal(ProposalStatus.PendingStaffReview, (await shop.ProposalAsync(proposal)).Status);
    }

    [Fact]
    public async Task A_longer_service_needs_a_fresh_interval_even_with_its_new_terms_accepted()
    {
        await using var shop = await StartAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var selection = await shop.SelectionAsync(proposal);
        await shop.SqlAsync("UPDATE services SET duration_minutes = 75");
        var accepted = selection with { Terms = new ServiceTerms("Repair", 75, ServiceEstimate.Unpriced), AcceptsChanges = true };

        Assert.Equal(ConfirmOutcome.SlotUnavailable, (await shop.ConfirmAsync(proposal, accepted)).Outcome);
        Assert.Equal(
            ConfirmOutcome.Confirmed,
            (await shop.ConfirmAsync(proposal, accepted with { EndsAt = accepted.StartsAt.AddMinutes(75) })).Outcome);
    }

    // --- Estimates ---

    public static TheoryData<string, decimal?, decimal?, string?> EstimateChanges() => new()
    {
        { "price", 60, 90, "EUR" },
        { "now free", 0, 0, "EUR" },
        { "now on request", null, null, null },
        { "currency", 50, 90, "USD" },
    };

    [Theory]
    [MemberData(nameof(EstimateChanges))]
    public async Task A_changed_estimate_is_shown_and_must_be_accepted_and_both_snapshots_are_kept(
        string change, decimal? min, decimal? max, string? currency)
    {
        _ = change;
        await using var shop = await StartAsync();
        var service = await shop.AddServiceAsync(60, 50, 90);
        var proposal = await shop.ProposeAsync(service, hour: 10);
        var selection = await shop.SelectionAsync(proposal);
        var original = selection.Terms;
        await shop.ChangePriceAsync(min, max, currency);
        var current = new ServiceTerms(
            "Repair", 60, currency is null ? ServiceEstimate.Unpriced : ServiceEstimate.Priced(min!.Value, max!.Value, currency));

        // Accepting changes in general does not accept terms that staff did not see.
        var unseen = await shop.ConfirmAsync(proposal, selection with { AcceptsChanges = true });
        var seen = await shop.ConfirmAsync(proposal, selection with { Terms = current });
        var accepted = await shop.ConfirmAsync(proposal, selection with { Terms = current, AcceptsChanges = true });

        Assert.Equal(new ConfirmResult(ConfirmOutcome.TermsChanged, CurrentTerms: current), unseen);
        Assert.Equal(new ConfirmResult(ConfirmOutcome.ChangesNotAccepted, CurrentTerms: current), seen);
        Assert.Equal(ConfirmOutcome.Confirmed, accepted.Outcome);

        await shop.SqlAsync("UPDATE services SET archived_at = now(), price_min = NULL, price_max = NULL, price_currency = NULL");
        Assert.Equal(current, (await shop.AppointmentAsync(accepted.AppointmentId!.Value)).Terms);
        Assert.Equal(original, (await shop.ProposalAsync(proposal)).Terms);
    }

    [Fact]
    public async Task Unpriced_is_not_free()
    {
        await using var shop = await StartAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var selection = await shop.SelectionAsync(proposal);
        Assert.Equal(EstimateKind.Unpriced, selection.Terms.Estimate.Kind);
        await shop.ChangePriceAsync(0, 0, "EUR");

        Assert.Equal(ConfirmOutcome.TermsChanged, (await shop.ConfirmAsync(proposal, selection)).Outcome);

        foreach (var wrong in new[]
        {
            "estimate_kind = 'Priced'",
            "estimate_min = 0, estimate_max = 0, estimate_currency = 'EUR'",
            "estimate_kind = 'Priced', estimate_min = 2, estimate_max = 1, estimate_currency = 'EUR'",
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync($"UPDATE appointment_proposals SET {wrong}"));
            Assert.Equal("ck_appointment_proposals_estimate", error.ConstraintName);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_service_or_time_needs_acceptance_and_the_proposal_keeps_the_customers_choice(bool changeService)
    {
        await using var shop = await StartAsync();
        var service = await shop.AddServiceAsync(60);
        var other = await shop.AddServiceAsync(60);
        var proposal = await shop.ProposeAsync(service, hour: 10);
        var original = await shop.SelectionAsync(proposal);
        var changed = changeService
            ? original with { ServiceId = other }
            : original with { StartsAt = original.StartsAt.AddHours(1), EndsAt = original.EndsAt.AddHours(1) };

        Assert.Equal(ConfirmOutcome.ChangesNotAccepted, (await shop.ConfirmAsync(proposal, changed)).Outcome);
        var confirmed = await shop.ConfirmAsync(proposal, changed with { AcceptsChanges = true });

        var appointment = await shop.AppointmentAsync(confirmed.AppointmentId!.Value);
        Assert.Equal((changed.ServiceId, changed.StartsAt), (appointment.ServiceId, appointment.Time.StartsAt));
        var kept = await shop.ProposalAsync(proposal);
        Assert.Equal((original.ServiceId, original.StartsAt), (kept.ServiceId, kept.Time.StartsAt));
    }

    // --- Edits beside a booking ---

    [Theory]
    [InlineData("hours")]
    [InlineData("profile")]
    [InlineData("service")]
    [InlineData("archive")]
    [InlineData("closure")]
    [InlineData("closure-edit")]
    [InlineData("closure-delete")]
    public async Task An_edit_waits_for_a_booking_that_relied_on_what_it_changes(string edit)
    {
        await using var shop = await StartAsync();
        var service = await shop.AddServiceAsync(60);
        using var owner = await shop.SignInAsync();
        var closure = await CreateClosureAsync(owner);
        var proposal = await shop.ProposeAsync(service, hour: 10);
        var selection = await shop.SelectionAsync(proposal);

        await using var booking = await shop.BeginAsync();
        Assert.Equal(ConfirmOutcome.Confirmed, (await booking.ConfirmAsync(proposal, selection)).Outcome);
        var request = edit switch
        {
            "hours" => owner.Http.PutAsJsonAsync("/api/shop/hours", new UpdateWeeklyHoursRequest(1, []), Ct),
            "profile" => owner.Http.PutAsJsonAsync("/api/shop", new UpdateShopRequest("Shop", "Asia/Tokyo", "EUR", "en", 1, 1), Ct),
            "service" => owner.Http.PutAsJsonAsync(
                $"/api/shop/services/{service}", new UpdateServiceRequest(1, "Repair", 30, null, null), Ct),
            "archive" => owner.Http.DeleteAsync($"/api/shop/services/{service}?version=1", Ct),
            "closure" => owner.Http.PostAsJsonAsync("/api/shop/closures", Monday, Ct),
            "closure-edit" => owner.Http.PutAsJsonAsync(
                $"/api/shop/closures/{closure.Id}", new UpdateClosureRequest(1, new(2026, 6, 1), new(2026, 6, 1), null, null), Ct),
            _ => owner.Http.DeleteAsync($"/api/shop/closures/{closure.Id}?version=1", Ct),
        };
        await fixture.WaitUntilBlockedByAsync(booking.Connection, request, Ct);
        await booking.EndAsync(commit: true);

        using var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}");
        Assert.Equal(1, await shop.CountAsync()); // the edit cancels nothing
    }

    [Theory]
    [InlineData("UPDATE shop_schedules SET version = version + 1; DELETE FROM opening_periods", ConfirmOutcome.SlotUnavailable)]
    [InlineData("UPDATE shop_profiles SET time_zone = 'Asia/Tokyo', version = version + 1", ConfirmOutcome.SlotUnavailable)]
    [InlineData("UPDATE services SET duration_minutes = 30, version = version + 1", ConfirmOutcome.TermsChanged)]
    [InlineData("UPDATE services SET archived_at = now(), version = version + 1", ConfirmOutcome.ServiceUnavailable)]
    [InlineData("SELECT 1 FROM shop_schedules FOR SHARE; INSERT INTO closures (id, tenant_id, first_date, last_date, version) SELECT gen_random_uuid(), tenant_id, '2026-06-01', '2026-06-01', 1 FROM shop_profiles", ConfirmOutcome.SlotUnavailable)]
    public async Task A_booking_waits_for_an_edit_and_sees_what_it_committed(string edit, object expected)
    {
        await using var shop = await StartAsync();
        var proposal = await shop.ProposeAsync(await shop.AddServiceAsync(60), hour: 10);
        var selection = await shop.SelectionAsync(proposal) with { AcceptsChanges = true };

        await using var other = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await other.ExecuteAsync(edit, Ct);
        var waiting = shop.ConfirmAsync(proposal, selection);
        await fixture.WaitUntilBlockedByAsync(other, waiting, Ct);
        await other.ExecuteAsync("COMMIT", Ct);

        Assert.Equal((ConfirmOutcome)expected, (await waiting).Outcome);
        Assert.Equal(0, await shop.CountAsync());
    }

    private static readonly CreateClosureRequest Monday = new(new(2026, 6, 1), new(2026, 6, 1), null, null);

    private static async Task<ClosureResponse> CreateClosureAsync(ApiClient owner)
    {
        using var response = await owner.Http.PostAsJsonAsync("/api/shop/closures", Monday with { FirstDate = new(2026, 6, 9), LastDate = new(2026, 6, 9) }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ClosureResponse>(Ct))!;
    }

    // --- A shop with a movable clock ---

    private Task<BookingShop> StartAsync(int capacity = 1) => StartAsync(fixture, capacity);

    internal static async Task<BookingShop> StartAsync(
        IntegrationFixture fixture, int capacity = 1, Action<IWebHostBuilder>? configure = null)
    {
        var clock = new MovableClock { Now = Monday7Am };
        var host = fixture.Api.WithWebHostBuilder(b =>
        {
            b.ConfigureTestServices(s => s.AddSingleton<IClock>(clock));
            configure?.Invoke(b);
        });
        var shop = new BookingShop(fixture, host, clock, await TestShop.CreateAsync(fixture.Api.Services, Ct, Berlin));
        await shop.SqlAsync($"""
            UPDATE shop_profiles SET capacity = {capacity};
            INSERT INTO opening_periods (tenant_id, weekday, opens_minute, closes_minute)
            SELECT tenant_id, 1, 540, 1020 FROM shop_profiles
            """); // Monday 09:00-17:00
        shop.Conversation = await shop.AddConversationAsync();
        return shop;
    }

    internal sealed class MovableClock : IClock
    {
        public Instant Now { get; set; }

        public Instant GetCurrentInstant() => Now;
    }

    internal sealed class BookingShop(
        IntegrationFixture fixture, WebApplicationFactory<Program> host, MovableClock clock, TestShop shop) : IAsyncDisposable
    {
        public Guid TenantId => shop.TenantId;

        public MovableClock Clock => clock;

        public TestShop Account => shop;

        public Guid Conversation { get; set; }

        public Task<ApiClient> SignInAsync() => SignInAsync(shop.OwnerEmail);

        public async Task<ApiClient> SignInAsync(string email)
        {
            var client = new ApiClient(host.CreateClient(
                new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false }));
            await client.SignInAsync(email, shop.OwnerPassword, Ct);
            return client;
        }

        public async Task SqlAsync(string sql)
        {
            await using var connection = await fixture.OpenTenantTransactionAsync(TenantId, Ct);
            await connection.ExecuteAsync(sql, Ct);
            await connection.ExecuteAsync("COMMIT", Ct);
        }

        public async Task<Guid> AddConversationAsync()
        {
            var id = Guid.NewGuid();
            var address = "+1" + string.Concat(id.ToByteArray().Take(10).Select(b => b % 10));
            await SqlAsync($"""
                INSERT INTO customers (id, tenant_id, created_at) VALUES ('{id}', '{TenantId}', now());
                INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
                VALUES ('{id}', '{TenantId}', '{id}', 'Simulated', '{address}');
                INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at) VALUES ('{id}', '{TenantId}', '{id}', now())
                """);
            return id;
        }

        public async Task<Guid> AddServiceAsync(int minutes, int? min = null, int? max = null)
        {
            var id = Guid.NewGuid();
            var price = min is null ? "NULL, NULL, NULL" : $"{min}, {max}, 'EUR'";
            await SqlAsync($"""
                INSERT INTO services (id, tenant_id, name, duration_minutes, price_min, price_max, price_currency, version)
                VALUES ('{id}', '{TenantId}', 'Repair', {minutes}, {price}, 1)
                """);
            return id;
        }

        /// <summary>Through the state a currency change needs: no prices, the new currency, the new price.</summary>
        public Task ChangePriceAsync(decimal? min, decimal? max, string? currency) => SqlAsync(
            "UPDATE services SET price_min = NULL, price_max = NULL, price_currency = NULL;"
            + (currency is null ? "" : $"""
                UPDATE shop_profiles SET currency = '{currency}';
                UPDATE services SET price_min = {min}, price_max = {max}, price_currency = '{currency}'
                """));

        public async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
        {
            await using var scope = host.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(TenantId);
            return await work(scope.ServiceProvider);
        }

        /// <summary>One transaction of its own, like a request's.</summary>
        public Task<T> RunAsync<T>(Func<IServiceProvider, Task<T>> work) => InScopeAsync(async services =>
        {
            await using var transaction = await services.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);
            var result = await work(services);
            await transaction.CommitAsync(Ct);
            return result;
        });

        public Task<Guid> OfferAsync(Guid service, int hour, int minute, Guid conversation) => RunAsync(async services =>
        {
            var view = (await services.GetRequiredService<ShopCalendar>().ReadAsync(service, Ct))!;
            var monday = new LocalDate(2026, 6, 1);
            var slot = view.Slots(monday, monday).Single(s => s.Start.Hour == hour && s.Start.Minute == minute);
            var offers = await services.GetRequiredService<SlotOffers>().StoreAsync(conversation, service, view, [slot], Ct);
            return offers.Single().Id;
        });

        public Task<(RequestOutcome Outcome, Guid? ProposalId)> RequestAsync(Guid conversation, Guid service, Guid offer) =>
            RunAsync(s => s.GetRequiredService<SlotOffers>().RequestAsync(conversation, service, offer, Ct));

        public async Task<Guid> ProposeAsync(Guid service, int hour, int minute = 0, Guid? conversation = null)
        {
            var offer = await OfferAsync(service, hour, minute, conversation ?? Conversation);
            var (outcome, id) = await RequestAsync(conversation ?? Conversation, service, offer);
            Assert.Equal(RequestOutcome.Proposed, outcome);
            return id!.Value;
        }

        /// <summary>Exactly what the customer asked for.</summary>
        public async Task<StaffSelection> SelectionAsync(Guid proposal)
        {
            var p = await ProposalAsync(proposal);
            return new StaffSelection(p.ServiceId, p.Time.StartsAt, p.Time.EndsAt, p.Terms, AcceptsChanges: false);
        }

        public Task<ConfirmResult> ConfirmAsync(Guid proposal, StaffSelection selection) =>
            RunAsync(s => s.GetRequiredService<ConfirmProposal>().HandleAsync(proposal, selection, Staff, Ct));

        public Task<RejectOutcome> RejectAsync(Guid proposal) =>
            RunAsync(s => s.GetRequiredService<RejectProposal>().HandleAsync(proposal, Staff, Ct));

        public async Task<CancelOutcome> CancelAsync(Guid appointment, Guid user) => (await CancelWithResultAsync(appointment, user)).Outcome;

        public Task<CancelResult> CancelWithResultAsync(Guid appointment, Guid user) =>
            RunAsync(s => s.GetRequiredService<CancelAppointment>().HandleAsync(appointment, user, Ct));

        public Task<AppointmentProposal> ProposalAsync(Guid id) =>
            RunAsync(s => s.GetRequiredService<AppDbContext>().Set<AppointmentProposal>().AsNoTracking().SingleAsync(p => p.Id == id, Ct));

        public Task<Appointment> AppointmentAsync(Guid id) =>
            RunAsync(s => s.GetRequiredService<AppDbContext>().Set<Appointment>().AsNoTracking().SingleAsync(a => a.Id == id, Ct));

        public Task<int> CountAsync() => RunAsync(s => s.GetRequiredService<AppDbContext>().Set<Appointment>().CountAsync(Ct));

        /// <summary>Monday's starts, over HTTP.</summary>
        public async Task<string[]> StartsAsync(Guid service)
        {
            using var owner = await SignInAsync();
            var availability = await owner.Http.GetFromJsonAsync<AvailabilityResponse>(
                $"/api/availability?serviceId={service}&from=2026-06-01&to=2026-06-01", Ct);
            return [.. availability!.Slots.Select(s => $"{s.Start:HH:mm}")];
        }

        public async Task<OpenBooking> BeginAsync()
        {
            var scope = host.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(TenantId);
            return new OpenBooking(scope, await scope.ServiceProvider.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct));
        }

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    /// <summary>A transaction that the test ends.</summary>
    internal sealed class OpenBooking(AsyncServiceScope scope, IDbContextTransaction transaction) : IAsyncDisposable
    {
        public NpgsqlConnection Connection =>
            (NpgsqlConnection)scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetDbConnection();

        public AsyncServiceScope Scope => scope;

        public Task<ConfirmResult> ConfirmAsync(Guid proposal, StaffSelection selection) =>
            scope.ServiceProvider.GetRequiredService<ConfirmProposal>().HandleAsync(proposal, selection, Staff, Ct);

        public Task EndAsync(bool commit) => commit ? transaction.CommitAsync(Ct) : transaction.RollbackAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await scope.DisposeAsync();
        }
    }
}
