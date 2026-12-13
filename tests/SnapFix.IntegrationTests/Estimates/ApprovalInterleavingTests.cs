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
/// The interleavings of acceptance criterion AC14 (ADR 0026, section 10). Each test holds a lock on a second connection, so that two
/// requests meet at a known point, and then releases it. Every wait is bounded: a request that never reaches the lock, or never finishes
/// once the lock is released, fails the test instead of hanging it.
/// </summary>
public sealed class ApprovalInterleavingTests(IntegrationFixture fixture)
{
    /// <summary>The longest a request may take to finish once the lock it waited for is released.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_decision_and_a_re_quote_of_the_same_estimate_race_and_exactly_one_succeeds(bool decisionFirst)
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(fixture, shop, owner);
        var (session, device) = await StartSessionAsync(
            fixture, shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        var redraft = await SecondDraftAsync(owner, work);
        var seen = await VersionAsync(owner, work);

        // Both requests carry the work order's version as it was before the holder took its lock. So the re-quote is stale if the
        // decision goes first, and the decision finds its session closed if the re-quote goes first.
        await using var holder = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await holder.ExecuteAsync($"SELECT 1 FROM work_orders WHERE tenant_id = '{shop.TenantId}' AND id = '{work}' FOR UPDATE", Ct);
        Task<HttpResponseMessage> Decide() => DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid());
        Task<HttpResponseMessage> Requote() => owner.Http.PostAsJsonAsync(
            $"/api/estimates/{redraft.Id}/confirm", new ConfirmRequest(seen, redraft.Version, DateTimeOffset.UtcNow.AddDays(7)), Ct);

        // The first request queues on the work order before the second is sent, so the theory fixes the order. PostgreSQL grants the row
        // to the waiters in the order they queued.
        var queuedFirst = decisionFirst ? Decide() : Requote();
        await WaitUntilWaitingOnAsync(holder.ProcessID, 1, queuedFirst);
        var queuedSecond = decisionFirst ? Requote() : Decide();
        await WaitUntilWaitingOnAsync(holder.ProcessID, 2, queuedFirst, queuedSecond);
        await holder.ExecuteAsync("COMMIT", Ct);

        var decision = decisionFirst ? queuedFirst : queuedSecond;
        var requote = decisionFirst ? queuedSecond : queuedFirst;
        using var decided = await decision.WaitAsync(Limit, Ct);
        using var confirmed = await requote.WaitAsync(Limit, Ct);
        var decisionWon = decided.StatusCode == HttpStatusCode.OK;
        Assert.True(
            decisionWon != (confirmed.StatusCode == HttpStatusCode.OK),
            $"Exactly one must succeed: the decision got {(int)decided.StatusCode} and the re-quote {(int)confirmed.StatusCode}.");
        Assert.Equal(decisionFirst, decisionWon);

        if (decisionWon)
        {
            Assert.Equal(HttpStatusCode.Conflict, confirmed.StatusCode);
            Assert.Equal(ProblemTypes.StaleWorkOrder, await ProblemTypeAsync(confirmed));
            Assert.Equal("Approved", await StatusAsync(owner, work, estimate.Id));
            Assert.Equal("Draft", await StatusAsync(owner, work, redraft.Id));
        }
        else
        {
            Assert.Equal(HttpStatusCode.NotFound, decided.StatusCode);
            Assert.Equal("Superseded", await StatusAsync(owner, work, estimate.Id));
            Assert.Equal("Confirmed", await StatusAsync(owner, work, redraft.Id));
        }

        Assert.Equal(
            decisionWon ? "1" : "0",
            await SqlAsync(shop, $"SELECT count(*)::text FROM estimate_decisions WHERE estimate_id = '{estimate.Id}'"));
    }

    [Fact]
    public async Task Two_starts_for_one_estimate_on_different_devices_leave_one_open_session()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(fixture, shop, owner);
        var first = await IdOfAsync(fixture, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var second = await IdOfAsync(fixture, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var seen = await VersionAsync(owner, work);

        // Both starts carry the version read before the holder took the work order's lock. Whichever gets the lock first starts its
        // session; the other finds the version moved on, is refused, and writes nothing.
        await using var holder = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await holder.ExecuteAsync($"SELECT 1 FROM work_orders WHERE tenant_id = '{shop.TenantId}' AND id = '{work}' FOR UPDATE", Ct);
        var starts = new[] { RequestStartAsync(owner, estimate, seen, first), RequestStartAsync(owner, estimate, seen, second) };
        await WaitUntilWaitingOnAsync(holder.ProcessID, 2, starts);
        await holder.ExecuteAsync("COMMIT", Ct);

        var responses = await Task.WhenAll(starts).WaitAsync(Limit, Ct);
        var started = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var refused = Assert.Single(responses, r => r.StatusCode != HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.StaleWorkOrder, await ProblemTypeAsync(refused));
        var sessionId = (await ExpectOkAsync<ApprovalStartedResponse>(started)).SessionId;

        Assert.Equal("1", await SqlAsync(shop, $"SELECT count(*)::text FROM counter_approval_sessions WHERE estimate_id = '{estimate.Id}'"));
        Assert.Equal("1", await SqlAsync(
            shop, $"SELECT count(*)::text FROM counter_approval_sessions WHERE id = '{sessionId}' AND closed_at IS NULL"));
    }

    [Fact]
    public async Task A_decision_and_a_start_on_another_work_order_of_the_same_device_both_complete()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(fixture, shop, owner);
        var deviceEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var (session, device) = await StartSessionAsync(fixture, shop, owner, work, estimate, deviceEmail);
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        var (otherWork, otherEstimate) = await SecondConfirmedAsync(fixture, shop, owner, hour: 13);
        var deviceId = await IdOfAsync(fixture, deviceEmail);

        // The holder keeps the device's start lock, which the start for the other work order must take. A decision takes no start lock,
        // so it completes while that start waits.
        await using var holder = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await holder.ExecuteAsync($"SELECT pg_advisory_xact_lock(hashtextextended('{CounterDeviceLock.KeyFor(deviceId)}', 0))", Ct);
        var start = RequestStartAsync(owner, otherEstimate, await VersionAsync(owner, otherWork), deviceId);
        await WaitUntilWaitingOnAsync(holder.ProcessID, 1, start);

        using var decided = await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid()).WaitAsync(Limit, Ct);
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        Assert.False(start.IsCompleted, "The start finished while the device's start lock was still held.");
        await holder.ExecuteAsync("COMMIT", Ct);

        using var started = await start.WaitAsync(Limit, Ct);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal("Approved", await StatusAsync(owner, work, estimate.Id));
        Assert.Equal("Confirmed", await StatusAsync(owner, otherWork, otherEstimate.Id));
        Assert.Equal("Decided", await SqlAsync(shop, $"SELECT closed_reason FROM counter_approval_sessions WHERE id = '{session}'"));
        Assert.Equal("1", await SqlAsync(
            shop,
            $"SELECT count(*)::text FROM counter_approval_sessions WHERE counter_device_user_id = '{deviceId}' AND closed_at IS NULL"));
    }

    [Fact]
    public async Task An_intake_start_and_a_decision_on_one_device_complete_one_after_the_other()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(fixture, shop, owner);
        var deviceEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var (session, device) = await StartSessionAsync(fixture, shop, owner, work, estimate, deviceEmail);
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        var deviceId = await IdOfAsync(fixture, deviceEmail);

        // The holder keeps the estimate's row. The decision takes the session row and then waits for the estimate. The intake start, which
        // runs under the device's start lock, waits for the session row the decision holds. Nothing waits in a cycle, so releasing the
        // holder lets each finish in turn.
        await using var holder = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await holder.ExecuteAsync($"SELECT 1 FROM estimates WHERE tenant_id = '{shop.TenantId}' AND id = '{estimate.Id}' FOR UPDATE", Ct);
        var decision = DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid());
        var decisionPid = (await WaitUntilWaitingOnAsync(holder.ProcessID, 1, decision)).Single();
        var intake = device.Http.PostAsync("/api/counter/sessions", null, Ct);
        await WaitUntilWaitingOnAsync(decisionPid, 1, intake);
        await holder.ExecuteAsync("COMMIT", Ct);

        using var decided = await decision.WaitAsync(Limit, Ct);
        using var started = await intake.WaitAsync(Limit, Ct);
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        Assert.True(started.IsSuccessStatusCode, $"The intake start was refused with {(int)started.StatusCode}.");
        Assert.Equal("Approved", await StatusAsync(owner, work, estimate.Id));
        Assert.Equal("Decided", await SqlAsync(shop, $"SELECT closed_reason FROM counter_approval_sessions WHERE id = '{session}'"));
        Assert.Equal("1", await SqlAsync(
            shop, $"SELECT count(*)::text FROM counter_sessions WHERE device_user_id = '{deviceId}' AND closed_at IS NULL"));
    }

    /// <summary>A second draft for the work order, made while its estimate is still confirmed. It is not confirmed here.</summary>
    private static async Task<EstimateResponse> SecondDraftAsync(ApiClient owner, Guid work)
    {
        var draft = await owner.Http.PostAsJsonAsync(
            $"/api/work-orders/{work}/estimates", new DraftRequest(await VersionAsync(owner, work)), Ct);
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var created = (await draft.Content.ReadFromJsonAsync<EstimateResponse>(Ct))!;
        return await ExpectOkAsync<EstimateResponse>(await owner.Http.PutAsJsonAsync(
            $"/api/estimates/{created.Id}",
            new EditDraftRequest(await VersionAsync(owner, work), created.Version, "Charge", null, null, [Screen(55m, "Screen")]),
            Ct));
    }

    /// <summary>
    /// A second work order, checked in at another hour in its own conversation, diagnosing, with one estimate confirmed. It does not set
    /// the shop's pricing terms again, which would make the first estimate's terms changed.
    /// </summary>
    private static async Task<(Guid Work, EstimateResponse Estimate)> SecondConfirmedAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, int hour)
    {
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var checkedIn = await CheckedInAsync(shop, owner, hour, await shop.AddConversationAsync());
        var assigned = await ExpectChangedAsync(
            await AssignAsync(owner, checkedIn.Id, await AccountIdAsync(owner, technicianEmail), checkedIn.Version));
        var diagnosing = await ExpectChangedAsync(await TransitionAsync(technician, checkedIn.Id, "Diagnosing", assigned.Version));
        return (diagnosing.Id, await QuoteAsync(owner, diagnosing.Id));
    }

    /// <summary>A staff request to open an approval session for the estimate on a device account.</summary>
    private static Task<HttpResponseMessage> RequestStartAsync(ApiClient owner, EstimateResponse estimate, long version, Guid device) =>
        owner.Http.PostAsJsonAsync($"/api/estimates/{estimate.Id}/approval-sessions", new StartApprovalRequest(version, device), Ct);

    private async Task<string> SqlAsync(BookingTests.BookingShop shop, string sql) =>
        await fixture.ReadAsTenantAsync(shop.TenantId, sql, Ct);

    /// <summary>
    /// Waits until at least <paramref name="expected"/> sessions are queued behind the blocker, and returns their process IDs. Each request
    /// must still be running while it waits. The wait is bounded, so a request that never reaches the lock fails the test.
    /// </summary>
    private async Task<int[]> WaitUntilWaitingOnAsync(int blocker, int expected, params Task[] requests)
    {
        await using var observer = new NpgsqlConnection(fixture.AppConnectionString());
        await observer.OpenAsync(Ct);
        for (var attempt = 0; attempt < 400; attempt++)
        {
            var waiting = await WaitersAsync(observer, blocker);
            if (waiting.Length >= expected)
            {
                return waiting;
            }

            foreach (var request in requests)
            {
                Assert.False(request.IsCompleted, "A request finished without waiting for the lock it was meant to wait for.");
            }

            await Task.Delay(25, Ct);
        }

        Assert.Fail($"Expected {expected} request(s) to wait for session {blocker}, but they did not.");
        return [];
    }

    /// <summary>
    /// The sessions queued behind the blocker, directly or through another queued session. PostgreSQL makes a second waiter for a row wait
    /// on the first waiter, so it reports the first one, not the holder, as its blocker.
    /// </summary>
    private static async Task<int[]> WaitersAsync(NpgsqlConnection observer, int blocker)
    {
        await using var command = new NpgsqlCommand(
            """
            WITH RECURSIVE waiters AS (
                SELECT pid FROM pg_stat_activity WHERE @blocker = ANY (pg_blocking_pids(pid))
                UNION
                SELECT a.pid FROM pg_stat_activity a JOIN waiters w ON w.pid = ANY (pg_blocking_pids(a.pid))
            )
            SELECT pid FROM waiters ORDER BY pid
            """,
            observer);
        command.Parameters.AddWithValue("blocker", blocker);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var pids = new List<int>();
        while (await reader.ReadAsync(Ct))
        {
            pids.Add(reader.GetInt32(0));
        }

        return [.. pids];
    }
}
