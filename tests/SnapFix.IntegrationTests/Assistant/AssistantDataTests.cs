using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using BookingShop = SnapFix.IntegrationTests.Scheduling.BookingTests.BookingShop;

namespace SnapFix.IntegrationTests.Assistant;

/// <summary>What the assistant may say and record, against real PostgreSQL.</summary>
public sealed class AssistantDataTests(IntegrationFixture fixture)
{
    private static readonly Guid Staff = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- References ---

    [Fact]
    public async Task References_resolve_in_their_shop_and_conversation_only()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var other = await BookingTests.StartAsync(fixture);
        var service = await shop.AddServiceAsync(60, 50, 90);
        var offer = await shop.OfferAsync(service, 10, 0, shop.Conversation);
        await shop.RequestAsync(shop.Conversation, service, offer);
        var elsewhere = await shop.AddConversationAsync();
        var times = Reply("offer-times", (ReferenceKind.Service, service), (ReferenceKind.Estimate, service), (ReferenceKind.Slot, offer));
        var awaiting = Reply("awaiting-staff", (ReferenceKind.Service, service), (ReferenceKind.PendingRequest, offer));

        foreach (var reply in new[] { times, awaiting })
        {
            var composed = await ComposeAsync(shop, shop.Conversation, reply);
            Assert.Null(composed.Handoff);
            Assert.Contains("Monday, 1 June 2026, 10:00 (UTC+02:00) to 11:00 (UTC+02:00)", composed.Text, StringComparison.Ordinal);
            await AssertRefusedAsync(shop, elsewhere, reply, PolicyViolation.UnknownReference);
            await AssertRefusedAsync(other, shop.Conversation, reply, PolicyViolation.UnknownReference);
            await AssertRefusedAsync(other, other.Conversation, reply, PolicyViolation.UnknownReference);
        }

        // Once staff decide, there is no pending request to speak of.
        await shop.RejectAsync((await PendingAsync(shop))!.Value);
        await AssertRefusedAsync(shop, shop.Conversation, awaiting, PolicyViolation.UnknownReference);
    }

    [Theory]
    [InlineData("UPDATE services SET price_max = 95")]
    [InlineData("UPDATE services SET archived_at = now(), price_min = NULL, price_max = NULL, price_currency = NULL")]
    [InlineData("UPDATE opening_periods SET opens_minute = 615")]
    [InlineData("UPDATE shop_profiles SET time_zone = 'Europe/Paris'")]
    public async Task An_offer_that_no_longer_holds_is_not_repeated_to_the_customer(string change)
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var service = await shop.AddServiceAsync(60, 50, 90);
        var offer = await shop.OfferAsync(service, 10, 0, shop.Conversation);
        await shop.SqlAsync(change);

        await AssertRefusedAsync(
            shop,
            shop.Conversation,
            Reply("offer-times", (ReferenceKind.Service, service), (ReferenceKind.Estimate, service), (ReferenceKind.Slot, offer)),
            PolicyViolation.UnknownReference);
    }

    [Fact]
    public async Task A_price_that_changes_after_the_facts_were_read_cannot_reach_the_text()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var service = await shop.AddServiceAsync(60, 50, 90);
        var offer = await shop.OfferAsync(service, 10, 0, shop.Conversation);
        var reply = Reply("offer-times", (ReferenceKind.Service, service), (ReferenceKind.Estimate, service), (ReferenceKind.Slot, offer));

        // The price changes between the two reads that a reply needs: offers are read first, then services.
        var composed = await shop.RunAsync(async services => await new ReplyComposer(
            services.GetRequiredService<SnapFix.Api.Modules.Shops.Contracts.IShopConfigurationReader>(),
            new ChangingSlots(services.GetRequiredService<ISlotFacts>(), () => shop.SqlAsync("UPDATE services SET price_max = 95")))
            .ComposeAsync(shop.Conversation, reply, Ct));

        Assert.Equal((HandoffReason.Policy, PolicyViolation.MismatchedReferences), (composed.Handoff!.Reason, composed.Violation));
        Assert.DoesNotContain("90", composed.Text, StringComparison.Ordinal);
    }

    // --- Intake ---

    [Fact]
    public async Task A_staff_correction_stays_active_whatever_the_assistant_records_later()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await RecordAsync(shop, IntakeField.Device, "A");
        await CorrectAsync(shop, IntakeField.Device, "B");
        await RecordAsync(shop, IntakeField.Device, "A");
        await RecordAsync(shop, IntakeField.Symptoms, "no sound");
        await RecordAsync(shop, IntakeField.PhotoObservation, "a crack");

        var revisions = await ReadAsync(shop);
        Assert.Equal(
            ["Assistant A", "Staff B", "Assistant A"],
            revisions.Where(r => r.Field == IntakeField.Device).Select(r => $"{r.Author} {r.Value}"));
        Assert.Equal([null, Staff, null], revisions.Take(3).Select(r => r.StaffUserId));
        var effective = EffectiveIntake.From(revisions);
        Assert.Equal(new EffectiveIntakeValue("B", IntakeAuthor.Staff, "A", false), effective[IntakeField.Device]);
        Assert.Equal(new EffectiveIntakeValue("no sound", IntakeAuthor.Assistant, "no sound", false), effective[IntakeField.Symptoms]);
        Assert.Equal(new EffectiveIntakeValue("a crack", IntakeAuthor.Assistant, "a crack", true), effective[IntakeField.PhotoObservation]);

        // Clearing is a correction too, and only a later correction replaces one.
        await CorrectAsync(shop, IntakeField.Device, null);
        await RecordAsync(shop, IntakeField.Device, "A");
        Assert.Equal(new EffectiveIntakeValue(null, IntakeAuthor.Staff, "A", false), EffectiveIntake.From(await ReadAsync(shop))[IntakeField.Device]);
        await CorrectAsync(shop, IntakeField.Device, "C");
        Assert.Equal("C", EffectiveIntake.From(await ReadAsync(shop))[IntakeField.Device].Value);
    }

    [Fact]
    public async Task Revisions_are_append_only_checked_and_isolated()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var other = await BookingTests.StartAsync(fixture);
        await RecordAsync(shop, IntakeField.Device, "A");

        Assert.False(await other.RunAsync(s => s.GetRequiredService<IntakeLog>().RecordAsync(shop.Conversation, IntakeField.Device, "x", Ct)));
        Assert.Empty(await other.RunAsync(s => s.GetRequiredService<IntakeLog>().ReadAsync(shop.Conversation, Ct)));
        Assert.Equal("0", await fixture.ReadAsTenantAsync(other.TenantId, "SELECT count(*)::text FROM intake_revisions", Ct));
        foreach (var value in new[] { "", " ", "a\0", "\uD800", new string('x', IntakeRevision.ValueMaxLength + 1) })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => RecordAsync(shop, IntakeField.Device, value));
        }

        const string insert = "INSERT INTO intake_revisions (id, tenant_id, conversation_id, field, value, author, staff_user_id, recorded_at) VALUES ";
        foreach (var (sql, state) in new[]
        {
            ("UPDATE intake_revisions SET value = 'x'", PostgresErrorCodes.InsufficientPrivilege),
            ("DELETE FROM intake_revisions", PostgresErrorCodes.InsufficientPrivilege),
            ($"{insert} (gen_random_uuid(), '{shop.TenantId}', '{shop.Conversation}', 'Device', 'x', 'Staff', NULL, now())", PostgresErrorCodes.CheckViolation),
            ($"{insert} (gen_random_uuid(), '{shop.TenantId}', '{shop.Conversation}', 'Device', NULL, 'Assistant', NULL, now())", PostgresErrorCodes.CheckViolation),
            ($"{insert} (gen_random_uuid(), '{shop.TenantId}', '{shop.Conversation}', 'Diagnosis', 'x', 'Assistant', NULL, now())", PostgresErrorCodes.CheckViolation),
            ($"{insert} (gen_random_uuid(), '{shop.TenantId}', '{other.Conversation}', 'Device', 'x', 'Assistant', NULL, now())", PostgresErrorCodes.ForeignKeyViolation),
            ($"{insert} (gen_random_uuid(), '{other.TenantId}', '{other.Conversation}', 'Device', 'x', 'Assistant', NULL, now())", PostgresErrorCodes.InsufficientPrivilege),
        })
        {
            Assert.Equal(state, (await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync(sql))).SqlState);
        }

        Assert.Equal("A", Assert.Single(await ReadAsync(shop)).Value);
    }

    [Fact]
    public async Task Owners_and_staff_correct_what_the_assistant_noted_and_see_who_did()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var staffEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var owner = await shop.SignInAsync();
        using var staff = await shop.SignInAsync(staffEmail);
        await RecordAsync(shop, IntakeField.Device, "Pixel 7");
        Assert.True((await IntakeAsync(staff, shop)).Single(f => f.Field == "Device").IsUnverified);

        // Also after confirming: the appointment keeps its own snapshot.
        var service = await shop.AddServiceAsync(60, 50, 90);
        var proposal = await shop.ProposeAsync(service, 10);
        var appointment = (await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal))).AppointmentId!.Value;
        var before = await RowAsync(shop, appointment);
        foreach (var _ in new[] { 1, 2 }) // repeating records nothing
        {
            Assert.Equal(HttpStatusCode.NoContent, await PutAsync(staff, shop, "Device", " Pixel 8 "));
        }

        await RecordAsync(shop, IntakeField.Device, "Pixel 7");
        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(owner, shop, "Symptoms", "cracked"));
        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(owner, shop, "Symptoms", null));

        var fields = await IntakeAsync(owner, shop);
        Assert.Equal(["Device", "Symptoms", "PhotoObservation"], fields.Select(f => f.Field));
        Assert.Equal(("Pixel 8", "Staff", "Pixel 7", false), (fields[0].Value, fields[0].Author, fields[0].AssistantValue, fields[0].IsUnverified));
        Assert.Equal(
            [("Pixel 7", "Assistant", null), ("Pixel 8", "Staff", staffEmail), ("Pixel 7", "Assistant", null)],
            fields[0].History.Select(h => (h.Value, h.Author, h.StaffEmail)));
        Assert.Equal((null, "Staff", null), (fields[1].Value, fields[1].Author, fields[1].AssistantValue));
        Assert.Equal(
            [("cracked", shop.Account.OwnerEmail), (null, shop.Account.OwnerEmail)],
            fields[1].History.Select(h => (h.Value, h.StaffEmail)));
        Assert.Empty(fields[2].History);
        Assert.Null(fields[2].Author);
        Assert.Equal(before, await RowAsync(shop, appointment));
    }

    [Fact]
    public async Task Intake_needs_a_sign_in_the_right_shop_a_field_and_a_valid_value()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var other = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        using var stranger = await other.SignInAsync();
        await RecordAsync(shop, IntakeField.Device, "A");
        var path = $"/api/conversations/{shop.Conversation}/intake";

        using var anonymous = fixture.Api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Http.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await PutAsync(stranger, shop, "Device", "B"));
        Assert.Equal(HttpStatusCode.NotFound, await PutAsync(owner, shop, "Diagnosis", "B"));
        foreach (var value in new[] { "", "  ", "a\0", new string('x', 1001) })
        {
            Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(owner, shop, "Device", value));
        }

        owner.RemoveAntiforgeryToken();
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(owner, shop, "Device", "B"));
        Assert.Equal("A", Assert.Single(await ReadAsync(shop)).Value);
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        // An account of another shop is never named, even if a row were to refer to it.
        var strangerId = Guid.Parse(await fixture.ReadAsTenantAsync(
            other.TenantId, $"SELECT id::text FROM users WHERE tenant_id = '{other.TenantId}' LIMIT 1", Ct));
        await shop.RunAsync(s => s.GetRequiredService<IntakeLog>().CorrectAsync(shop.Conversation, IntakeField.Device, "C", strangerId, Ct));
        Assert.Null((await IntakeAsync(owner, shop))[0].History[^1].StaffEmail);
    }

    [Fact]
    public async Task Requests_and_appointments_can_be_read_for_one_conversation()
    {
        await using var shop = await BookingTests.StartAsync(fixture, capacity: 3);
        using var client = await shop.SignInAsync();
        var service = await shop.AddServiceAsync(60);
        var elsewhere = await shop.AddConversationAsync();
        var booked = await shop.ProposeAsync(service, 10);
        await shop.ConfirmAsync(booked, await shop.SelectionAsync(booked));
        await shop.ProposeAsync(service, 11, conversation: elsewhere);

        Assert.Equal((1, 1), await CountsAsync(""));
        Assert.Equal((0, 1), await CountsAsync($"?conversationId={shop.Conversation}"));
        Assert.Equal((1, 0), await CountsAsync($"?conversationId={elsewhere}"));

        async Task<(int, int)> CountsAsync(string query) => (
            (await client.Http.GetFromJsonAsync<ProposalList>($"/api/proposals{query}", Ct))!.Items.Count,
            (await client.Http.GetFromJsonAsync<AppointmentList>($"/api/appointments{query}", Ct))!.Items.Count);
    }

    private static async Task<IReadOnlyList<IntakeFieldResponse>> IntakeAsync(ApiClient client, BookingShop shop) =>
        (await client.Http.GetFromJsonAsync<IntakeResponse>($"/api/conversations/{shop.Conversation}/intake", Ct))!.Fields;

    private static async Task<HttpStatusCode> PutAsync(ApiClient client, BookingShop shop, string field, string? value)
    {
        using var response = await client.Http.PutAsJsonAsync(
            $"/api/conversations/{shop.Conversation}/intake/{field}", new CorrectIntakeRequest(value), Ct);
        return response.StatusCode;
    }

    private Task<string> RowAsync(BookingShop shop, Guid appointment) => fixture.ReadAsTenantAsync(
        shop.TenantId, $"SELECT to_jsonb(a)::text FROM appointments a WHERE id = '{appointment}'", Ct);

    private static AssistantReply Reply(string template, params (ReferenceKind Kind, Guid Id)[] references) =>
        new(template, [.. references.Select(r => new AssistantReference(r.Kind, r.Id.ToString()))]);

    private static Task<ComposedReply> ComposeAsync(BookingShop shop, Guid conversation, AssistantReply reply) =>
        shop.RunAsync(s => s.GetRequiredService<ReplyComposer>().ComposeAsync(conversation, reply, Ct));

    private static async Task AssertRefusedAsync(BookingShop shop, Guid conversation, AssistantReply reply, PolicyViolation expected)
    {
        var composed = await ComposeAsync(shop, conversation, reply);
        Assert.Equal(expected, composed.Violation);
        Assert.Equal(new Handoff(HandoffReason.Policy, "This automated assistant is passing your message to the shop’s staff."), composed.Handoff);
        Assert.Equal(composed.Handoff!.Text, composed.Text);
    }

    private async Task<Guid?> PendingAsync(BookingShop shop) => Guid.Parse(await fixture.ReadAsTenantAsync(
        shop.TenantId, "SELECT id::text FROM appointment_proposals WHERE status = 'PendingStaffReview'", Ct));

    private static Task<bool> RecordAsync(BookingShop shop, IntakeField field, string value) =>
        shop.RunAsync(s => s.GetRequiredService<IntakeLog>().RecordAsync(shop.Conversation, field, value, Ct));

    private static Task<bool> CorrectAsync(BookingShop shop, IntakeField field, string? value) =>
        shop.RunAsync(s => s.GetRequiredService<IntakeLog>().CorrectAsync(shop.Conversation, field, value, Staff, Ct));

    private static Task<List<IntakeRevision>> ReadAsync(BookingShop shop) =>
        shop.RunAsync(s => s.GetRequiredService<IntakeLog>().ReadAsync(shop.Conversation, Ct));

    private sealed class ChangingSlots(ISlotFacts inner, Func<Task> change) : ISlotFacts
    {
        public async Task<IReadOnlyDictionary<Guid, OfferFacts>> ReadCurrentOffersAsync(
            Guid conversationId, IReadOnlyCollection<Guid> offerIds, CancellationToken cancellationToken)
        {
            var offers = await inner.ReadCurrentOffersAsync(conversationId, offerIds, cancellationToken);
            await change();
            return offers;
        }

        public Task<OfferFacts?> ReadPendingRequestAsync(Guid conversationId, CancellationToken cancellationToken) =>
            inner.ReadPendingRequestAsync(conversationId, cancellationToken);

        public Task<ProposalOutcomeFacts?> ReadProposalOutcomeAsync(Guid proposalId, CancellationToken cancellationToken) =>
            inner.ReadProposalOutcomeAsync(proposalId, cancellationToken);
    }
}
