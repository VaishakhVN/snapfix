using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Npgsql;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.Estimates.ApprovalScenario;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Estimates;

/// <summary>
/// Counter approval (ADR 0026, sections 9 to 11, 13 and 16): the staff start and cancel, the device's read, decision and close, the
/// replay rule, the ends of a session, and the database's refusals. Each test starts its own shop.
/// </summary>
public sealed class ApprovalTests(IntegrationFixture fixture)
{
    private const string ZeroDigest = "0000000000000000000000000000000000000000000000000000000000000000";

    private static readonly string[] ApprovalSentThenApproved = ["ApprovalSent", "EstimateApproved"];

    [Fact]
    public async Task Approving_at_the_counter_approves_the_estimate_and_the_timeline_names_the_device()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        Assert.Equal(session, view.SessionId);
        Assert.Equal(estimate.Number, view.Number);

        var decided = await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid()));
        Assert.Equal("approve", decided.Decision);
        Assert.Equal("Approved", await StatusAsync(owner, work, estimate.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await device.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal(ApprovalSentThenApproved, (await EventKindsAsync(shop, work))[^2..]);
    }

    [Fact]
    public async Task Declining_at_the_counter_declines_the_estimate()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));

        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "decline", view.Digest, Guid.NewGuid()));

        Assert.Equal("Declined", await StatusAsync(owner, work, estimate.Id));
        Assert.Equal("EstimateDeclined", (await EventKindsAsync(shop, work))[^1]);

        // A declined estimate cannot be opened for approval again.
        var refusedStart = await RequestStartAsync(owner, work, estimate, await IdOfAsync(fixture, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services)));
        Assert.Equal(HttpStatusCode.Conflict, refusedStart.StatusCode);
        Assert.Equal(ProblemTypes.EstimateNotOpen, await ProblemTypeAsync(refusedStart));
    }

    [Fact]
    public async Task The_same_submission_returns_the_recorded_decision_and_writes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        var submission = Guid.NewGuid();

        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, submission));
        var events = (await EventKindsAsync(shop, work)).Length;
        var replay = await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, submission));

        Assert.Equal("approve", replay.Decision);
        Assert.Equal(events, (await EventKindsAsync(shop, work)).Length);
        Assert.Equal("1", await ScalarAsync(shop, $"SELECT count(*)::text FROM estimate_decisions WHERE session_id = '{session}'"));
    }

    [Fact]
    public async Task A_new_submission_with_the_same_decision_and_digest_is_refused_as_not_open()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid()));
        var events = (await EventKindsAsync(shop, work)).Length;

        // Only the submission differs: the replay rule is keyed by the submission, so this is a new request and is refused.
        var refused = await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.EstimateNotOpen, await ProblemTypeAsync(refused));
        Assert.Equal(events, (await EventKindsAsync(shop, work)).Length);
        Assert.Equal("1", await ScalarAsync(shop, $"SELECT count(*)::text FROM estimate_decisions WHERE session_id = '{session}'"));
    }

    [Fact]
    public async Task A_different_request_on_a_decided_session_is_refused_as_not_open()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid()));

        var refused = await DecideAsync(device, session, "decline", view.Digest, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.EstimateNotOpen, await ProblemTypeAsync(refused));
        Assert.Equal("Approved", await StatusAsync(owner, work, estimate.Id));
    }

    [Fact]
    public async Task A_digest_that_does_not_match_is_refused_as_changed_and_leaves_the_session_open()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        var refused = await DecideAsync(device, session, "approve", ZeroDigest, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.EstimateChanged, await ProblemTypeAsync(refused));
        Assert.Equal(HttpStatusCode.OK, (await device.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal("Confirmed", await StatusAsync(owner, work, estimate.Id));
    }

    [Fact]
    public async Task Staff_cannot_decide_and_a_device_cannot_reach_another_devices_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        var other = await shop.SignInAsync(await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        await other.RefreshAntiforgeryTokenAsync(Ct);

        var byStaff = await DecideAsync(owner, session, "approve", view.Digest, Guid.NewGuid());
        var byOther = await DecideAsync(other, session, "approve", view.Digest, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, byStaff.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byOther.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal("Confirmed", await StatusAsync(owner, work, estimate.Id));
    }

    [Fact]
    public async Task A_second_start_for_the_same_estimate_replaces_the_first_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (_, first) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var (_, second) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        Assert.Equal(HttpStatusCode.NotFound, (await first.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal("1", await ScalarAsync(shop,
            $"SELECT count(*)::text FROM counter_approval_sessions WHERE estimate_id = '{estimate.Id}' AND closed_at IS NULL"));
    }

    [Fact]
    public async Task An_intake_start_replaces_the_approval_and_an_approval_start_replaces_the_intake()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var deviceEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var (approval, device) = await StartSessionAsync(shop, owner, work, estimate, deviceEmail);

        var intake = await device.Http.PostAsync("/api/counter/sessions", null, Ct);
        Assert.Equal(HttpStatusCode.OK, intake.StatusCode);
        var intakeId = (await intake.Content.ReadFromJsonAsync<CounterSessionResponse>(Ct))!.SessionId;
        Assert.Equal(HttpStatusCode.NotFound, (await device.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal("Replaced", await ScalarAsync(shop, $"SELECT closed_reason FROM counter_approval_sessions WHERE id = '{approval}'"));

        // A new approval start closes the open intake session, and the intake can no longer be read.
        var (_, reopened) = await StartSessionAsync(shop, owner, work, estimate, deviceEmail);
        Assert.Equal("Replaced", await ScalarAsync(shop, $"SELECT close_reason FROM counter_sessions WHERE id = '{intakeId}'"));
        Assert.Equal(HttpStatusCode.NotFound, (await reopened.Http.GetAsync($"/api/counter/sessions/{intakeId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reopened.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_later_confirmation_leaves_the_approved_estimate_in_force()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, first) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, first, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid()));

        var second = await QuoteAsync(owner, work);

        Assert.Equal("Approved", await StatusAsync(owner, work, first.Id));
        Assert.Equal("Confirmed", await StatusAsync(owner, work, second.Id));
    }

    [Fact]
    public async Task Approving_a_later_estimate_supersedes_the_approved_one_and_the_event_names_it()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, first) = await ConfirmedAsync(shop, owner);
        var (firstSession, firstDevice) = await StartSessionAsync(shop, owner, work, first, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var firstView = await ExpectOkAsync<CounterApprovalResponse>(await firstDevice.Http.GetAsync("/api/counter/approval", Ct));
        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(firstDevice, firstSession, "approve", firstView.Digest, Guid.NewGuid()));
        var second = await QuoteAsync(owner, work);
        var (session, device) = await StartSessionAsync(shop, owner, work, second, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));

        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid()));

        Assert.Equal("Superseded", await StatusAsync(owner, work, first.Id));
        Assert.Equal("Approved", await StatusAsync(owner, work, second.Id));
        Assert.Equal(first.Number.ToString(CultureInfo.InvariantCulture), await ScalarAsync(shop,
            $"SELECT estimate_superseded_number::text FROM work_order_events WHERE work_order_id = '{work}' AND kind = 'EstimateApproved' ORDER BY version DESC LIMIT 1"));
    }

    [Fact]
    public async Task A_re_quote_ends_the_open_session_of_the_estimate_it_replaces()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));

        await QuoteAsync(owner, work);

        Assert.Equal("Superseded", await StatusAsync(owner, work, estimate.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await device.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid())).StatusCode);
        Assert.Equal("EstimateEnded", await ScalarAsync(shop, $"SELECT closed_reason FROM counter_approval_sessions WHERE id = '{session}'"));

        // A superseded estimate cannot be opened for approval.
        var refusedStart = await RequestStartAsync(owner, work, estimate, await IdOfAsync(fixture, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services)));
        Assert.Equal(HttpStatusCode.Conflict, refusedStart.StatusCode);
        Assert.Equal(ProblemTypes.EstimateNotOpen, await ProblemTypeAsync(refusedStart));
    }

    [Fact]
    public async Task Withdrawing_the_estimate_ends_its_open_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (_, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        var withdrawn = await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/withdraw",
            new WithdrawRequest(await VersionAsync(owner, work), estimate.Version, "Customer left"),
            Ct);

        Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await device.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);

        // A withdrawn estimate cannot be opened for approval.
        var refusedStart = await RequestStartAsync(owner, work, estimate, await IdOfAsync(fixture, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services)));
        Assert.Equal(HttpStatusCode.Conflict, refusedStart.StatusCode);
        Assert.Equal(ProblemTypes.EstimateNotOpen, await ProblemTypeAsync(refusedStart));
    }

    [Fact]
    public async Task Staff_cancel_closes_the_session_once_and_records_it()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        var cancelled = await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/approval-sessions/cancel", new CancelApprovalRequest(await VersionAsync(owner, work)), Ct);
        var again = await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/approval-sessions/cancel", new CancelApprovalRequest(await VersionAsync(owner, work)), Ct);

        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await device.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal("Cancelled", await ScalarAsync(shop, $"SELECT closed_reason FROM counter_approval_sessions WHERE id = '{session}'"));
        Assert.Equal("ApprovalClosed", (await EventKindsAsync(shop, work))[^1]);
        Assert.Equal("Cancelled", await ScalarAsync(shop,
            $"SELECT closed_reason FROM work_order_events WHERE work_order_id = '{work}' AND kind = 'ApprovalClosed'"));
        Assert.Equal("Cancelled", (await ClosedReasonsAsync(owner, work)).Single());
    }

    [Fact]
    public async Task The_device_can_close_its_session_without_a_decision()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));

        var closed = await device.Http.PostAsync($"/api/counter/approval/{session}/close", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, closed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await device.Http.GetAsync("/api/counter/approval", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid())).StatusCode);
        Assert.Equal("Closed", await ScalarAsync(shop, $"SELECT closed_reason FROM counter_approval_sessions WHERE id = '{session}'"));
        Assert.Equal("ApprovalClosed", (await EventKindsAsync(shop, work))[^1]);
        Assert.Equal("Closed", await ScalarAsync(shop,
            $"SELECT closed_reason FROM work_order_events WHERE work_order_id = '{work}' AND kind = 'ApprovalClosed'"));
        Assert.Equal("Closed", (await ClosedReasonsAsync(owner, work)).Single());
    }

    [Fact]
    public async Task A_staff_account_is_refused_as_a_counter_device()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);

        var refused = await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/approval-sessions",
            new StartApprovalRequest(await VersionAsync(owner, work), await IdOfAsync(fixture, shop.Account.OwnerEmail)),
            Ct);

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(ProblemTypes.CounterDeviceNotFound, await ProblemTypeAsync(refused));
    }

    [Fact]
    public async Task A_stale_work_order_version_refuses_the_start()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var deviceId = await IdOfAsync(fixture, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        var stale = await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/approval-sessions",
            new StartApprovalRequest(await VersionAsync(owner, work) - 1, deviceId),
            Ct);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(ProblemTypes.StaleWorkOrder, await ProblemTypeAsync(stale));
    }

    [Fact]
    public async Task An_expired_estimate_refuses_a_new_approval_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner, TimeSpan.FromSeconds(3));
        await WaitPastAsync(estimate.ValidUntil);

        var refused = await RequestStartAsync(owner, work, estimate, await IdOfAsync(fixture, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services)));

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.EstimateExpired, await ProblemTypeAsync(refused));
    }

    [Fact]
    public async Task An_estimate_that_lapses_during_the_session_refuses_the_decision_and_stays_confirmed()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner, TimeSpan.FromSeconds(10));
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        await WaitPastAsync(estimate.ValidUntil);

        var refused = await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.EstimateExpired, await ProblemTypeAsync(refused));
        Assert.Equal("Confirmed", await StatusAsync(owner, work, estimate.Id));
    }

    [Theory]
    [InlineData("idle_expires_at")]
    [InlineData("absolute_expires_at")]
    public async Task A_session_expiry_cannot_be_extended_in_the_database(string expiryColumn)
    {
        // The expiry is the server's: the database refuses to change a session's identity or times (ADR 0026, section 9), so a
        // session cannot be kept open past the time the server set.
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, _) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => connection.ExecuteAsync(
            $"UPDATE counter_approval_sessions SET {expiryColumn} = now() + interval '1 day' WHERE id = '{session}'", Ct));

        Assert.Equal("42501", refused.SqlState);
    }

    [Fact]
    public async Task The_database_refuses_to_change_or_delete_a_decision_or_reopen_a_closed_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid()));

        // Each refusal runs in its own transaction, because a refused statement aborts the transaction it ran in.
        Assert.Equal("42501", await RefusedAsync(shop, "UPDATE estimate_decisions SET decision = 'Decline'"));
        Assert.Equal("42501", await RefusedAsync(shop, "DELETE FROM estimate_decisions"));
        Assert.Equal("42501", await RefusedAsync(shop, $"UPDATE counter_approval_sessions SET closed_at = NULL, closed_reason = NULL WHERE id = '{session}'"));
        Assert.Equal("42501", await RefusedAsync(shop, $"DELETE FROM counter_approval_sessions WHERE id = '{session}'"));
    }

    [Fact]
    public async Task The_open_session_indexes_and_the_decision_guard_are_in_the_schema()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        Assert.Equal("2", await ScalarAsync(shop,
            "SELECT count(*)::text FROM pg_indexes WHERE indexname IN ('ux_counter_approval_sessions_one_open_per_device', 'ux_counter_approval_sessions_one_open_per_estimate')"));

        // The bits of pg_trigger.tgtype: DELETE 8, UPDATE 16, TRUNCATE 32. The decision guard fires on all three.
        var bits = int.Parse(
            await ScalarAsync(shop,
                "SELECT COALESCE(bit_or(tgtype), 0)::int::text FROM pg_trigger WHERE tgrelid = 'estimate_decisions'::regclass AND NOT tgisinternal"),
            CultureInfo.InvariantCulture);
        Assert.NotEqual(0, bits & 8);
        Assert.NotEqual(0, bits & 16);
        Assert.NotEqual(0, bits & 32);
    }

    [Fact]
    public async Task The_counter_response_carries_the_digest_inputs()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (_, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));

        Assert.Equal(estimate.Id, view.EstimateId);
        Assert.Equal(estimate.PricingVersion, view.PricingVersion);
        Assert.Equal(estimate.TaxMin, view.TaxMin);
        Assert.Equal(estimate.TaxMax, view.TaxMax);
        Assert.Equal(estimate.Digest, view.Digest);
    }

    [Fact]
    public async Task The_open_session_flag_follows_the_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var deviceEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        Assert.False(await OpenFlagAsync(owner, work, estimate));

        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, deviceEmail);
        Assert.True(await OpenFlagAsync(owner, work, estimate));

        Assert.Equal(HttpStatusCode.NoContent, (await device.Http.PostAsync($"/api/counter/approval/{session}/close", null, Ct)).StatusCode);
        Assert.False(await OpenFlagAsync(owner, work, estimate));

        await StartSessionAsync(shop, owner, work, estimate, deviceEmail);
        Assert.True(await OpenFlagAsync(owner, work, estimate));

        var cancelled = await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/approval-sessions/cancel", new CancelApprovalRequest(await VersionAsync(owner, work)), Ct);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.False(await OpenFlagAsync(owner, work, estimate));
    }

    [Fact]
    public async Task The_database_names_a_close_reason_only_for_an_approval_closed_event()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(shop, owner);
        var (session, device) = await StartSessionAsync(shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        Assert.Equal(HttpStatusCode.NoContent, (await device.Http.PostAsync($"/api/counter/approval/{session}/close", null, Ct)).StatusCode);

        // Each copy breaks only the reason check: an approval closure with no reason, and another kind that names one.
        Assert.Equal("ck_work_order_events_closed_reason", await RefusedConstraintAsync(shop, CopyOfClosureSql(work, "kind", "NULL")));
        Assert.Equal("ck_work_order_events_closed_reason", await RefusedConstraintAsync(shop, CopyOfClosureSql(work, "'ApprovalSent'", "'Closed'")));
    }

    /// <summary>Starts an approval session for the estimate on the device account, and signs the device in.</summary>
    private Task<(Guid Session, ApiClient Device)> StartSessionAsync(
        BookingTests.BookingShop shop, ApiClient owner, Guid work, EstimateResponse estimate, string deviceEmail) =>
        ApprovalScenario.StartSessionAsync(fixture, shop, owner, work, estimate, deviceEmail);

    /// <summary>A work order diagnosing, with its pricing terms set and one priced estimate confirmed.</summary>
    private Task<(Guid Work, EstimateResponse Estimate)> ConfirmedAsync(
        BookingTests.BookingShop shop, ApiClient owner, TimeSpan? validFor = null) =>
        ApprovalScenario.ConfirmedAsync(fixture, shop, owner, validFor);

    /// <summary>A staff request to open an approval session for the estimate on the given device account.</summary>
    private static async Task<HttpResponseMessage> RequestStartAsync(ApiClient owner, Guid work, EstimateResponse estimate, Guid deviceId) =>
        await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/approval-sessions",
            new StartApprovalRequest(await VersionAsync(owner, work), deviceId),
            Ct);

    /// <summary>Waits until the estimate's validity has lapsed. The test and the API share one process, so both read the same clock.</summary>
    private static async Task WaitPastAsync(DateTimeOffset? validUntil)
    {
        var remaining = validUntil!.Value - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, Ct);
        }
    }

    /// <summary>The kinds of the work order's events, in version order.</summary>
    private async Task<string[]> EventKindsAsync(BookingTests.BookingShop shop, Guid work)
    {
        var joined = await fixture.ReadAsTenantAsync(
            shop.TenantId,
            $"SELECT COALESCE(string_agg(kind, ',' ORDER BY version), '') FROM work_order_events WHERE work_order_id = '{work}'",
            Ct);
        return joined.Split(',', StringSplitOptions.RemoveEmptyEntries);
    }

    private async Task<string> ScalarAsync(BookingTests.BookingShop shop, string sql) =>
        await fixture.ReadAsTenantAsync(shop.TenantId, sql, Ct);

    /// <summary>The close reasons of the work order's approval closures, in version order, as the timeline returns them.</summary>
    private static async Task<string?[]> ClosedReasonsAsync(ApiClient owner, Guid work) =>
        (await DetailAsync(owner, work)).Events.Where(e => e.Kind == "ApprovalClosed").Select(e => e.ClosedReason).ToArray();

    /// <summary>Whether the estimate's list reports an open approval session.</summary>
    private static async Task<bool> OpenFlagAsync(ApiClient owner, Guid work, EstimateResponse estimate) =>
        (await ExpectOkAsync<EstimateList>(await owner.Http.GetAsync($"/api/work-orders/{work}/estimates", Ct)))
            .Items.Single(e => e.Id == estimate.Id).ApprovalSessionOpen;

    /// <summary>An insert that copies the work order's approval closure as a new event, with the given kind and close reason.</summary>
    private static string CopyOfClosureSql(Guid work, string kind, string reason) => $"""
        INSERT INTO work_order_events (tenant_id, work_order_id, version, kind, actor_user_id, occurred_at, from_status, to_status,
          technician_before, technician_after, outcome, note_id, estimate_number, estimate_version, estimate_currency,
          estimate_payable_max, estimate_superseded_number, counter_device_user_id, closed_reason)
        SELECT tenant_id, work_order_id, (SELECT max(version) + 1 FROM work_order_events WHERE work_order_id = '{work}'),
          {kind}, actor_user_id, occurred_at, from_status, to_status, technician_before, technician_after, outcome, note_id,
          estimate_number, estimate_version, estimate_currency, estimate_payable_max, estimate_superseded_number,
          counter_device_user_id, {reason}
        FROM work_order_events WHERE work_order_id = '{work}' AND kind = 'ApprovalClosed'
        """;

    /// <summary>The name of the constraint the database refused, run in its own tenant transaction.</summary>
    private async Task<string?> RefusedConstraintAsync(BookingTests.BookingShop shop, string sql)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(sql, Ct));
        return error.ConstraintName;
    }

    /// <summary>The SQLSTATE of the statement the database refused, run in its own tenant transaction.</summary>
    private async Task<string> RefusedAsync(BookingTests.BookingShop shop, string sql)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(sql, Ct));
        return error.SqlState;
    }
}
