using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// The interleavings of acceptance criterion AC-L (ADR 0027, R3, R7 and F3). Each test holds a row on a second connection, so that the
/// requests meet at a known point, and then releases it. Every wait is bounded, so a cycle or a missing lock fails the test.
/// </summary>
public sealed class StockInterleavingTests(IntegrationFixture fixture)
{
    /// <summary>The longest a request may take to finish once the lock it waited for is released.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Two_approvals_for_the_last_unit_reserve_it_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RACE-1", (1, 8m));
        var (first, firstEstimate) = await shop.ConfirmedAsync((part, 1));
        var (second, secondEstimate) = await shop.ConfirmedAsync((part, 1));
        var decideFirst = await shop.CounterDecisionAsync(first, firstEstimate);
        var decideSecond = await shop.CounterDecisionAsync(second, secondEstimate);

        var responses = await MeetAsync(
            shop, "stock_balances", $"part_id = '{part}'", () => decideFirst("approve"), () => decideSecond("approve"));

        // Both customers' approvals stand (decision 5). The one that queued first has the unit, and the other waits for the next.
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal((1, 0), await CoveredAsync(shop, first, part));
        Assert.Equal((0, 1), await CoveredAsync(shop, second, part));
        Assert.Equal((1, 1), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Reserved));
        await shop.AssertBalancedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_use_and_a_count_down_on_one_part_take_their_own_units(bool useFirst)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RACE-2", (3, 8m));
        var work = await shop.InRepairAsync((part, 2));
        var version = await shop.VersionAsync(work);
        Func<Task<HttpResponseMessage>> use = () => shop.UseAsync(shop.Technician, work, part, 2, version);
        Func<Task<HttpResponseMessage>> count = () => CountDownAsync(shop, part, 2);

        var responses = await MeetAsync(
            shop, "stock_balances", $"part_id = '{part}'", useFirst ? use : count, useFirst ? count : use);

        // One unit is free and two are reserved. The count may not take a reserved one, whether it is still on the shelf or already used.
        var (used, counted) = useFirst ? (responses[0], responses[1]) : (responses[1], responses[0]);
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, counted.StatusCode);
        Assert.Equal(ProblemTypes.InsufficientStock, await ProblemTypeAsync(counted));
        Assert.Equal((1, 0), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Reserved));
        Assert.Equal(HttpStatusCode.OK, (await CountDownAsync(shop, part, 1)).StatusCode);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Approvals_that_list_two_parts_in_opposite_orders_both_complete()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var parts = PartOrder.Sort([await shop.PartAsync("RACE-3", (4, 1m)), await shop.PartAsync("RACE-3B", (4, 1m))]).ToList();
        var (first, firstEstimate) = await shop.ConfirmedAsync((parts[0], 2), (parts[1], 2));
        var (second, secondEstimate) = await shop.ConfirmedAsync((parts[1], 2), (parts[0], 2));
        var decideFirst = await shop.CounterDecisionAsync(first, firstEstimate);
        var decideSecond = await shop.CounterDecisionAsync(second, secondEstimate);

        // Both wait at the part that sorts first. If either had taken the other part before it, they would now wait for each other.
        var responses = await MeetAsync(
            shop, "stock_balances", $"part_id = '{parts[0]}'", () => decideFirst("approve"), () => decideSecond("approve"));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal([(4, 4), (4, 4)], new[] { await shop.StockAsync(parts[0]), await shop.StockAsync(parts[1]) }.Select(s => (s.OnHand, s.Reserved)));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_revision_locks_the_parts_it_drops_and_the_parts_it_adds_in_one_order()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var parts = PartOrder.Sort([await shop.PartAsync("RACE-4", (4, 1m)), await shop.PartAsync("RACE-4B", (4, 1m))]).ToList();
        var first = await shop.ApprovedAsync((parts[1], 2));
        var second = await shop.ApprovedAsync((parts[0], 2));
        var decideFirst = await shop.CounterDecisionAsync(first, await shop.ConfirmLinesAsync(first, (parts[0], 1)));
        var decideSecond = await shop.CounterDecisionAsync(second, await shop.ConfirmLinesAsync(second, (parts[1], 1)));

        // The first drops the later part and adds the earlier one, and the second does the reverse. The second is first in the queue for
        // the earlier part. If the first had taken the part it drops before it waited there, each would now hold what the other needs.
        var responses = await MeetAsync(
            shop, "stock_balances", $"part_id = '{parts[0]}'", () => decideSecond("approve"), () => decideFirst("approve"));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        await shop.SettleFillsAsync();
        Assert.Equal([1, 1], new[] { await shop.StockAsync(parts[0]), await shop.StockAsync(parts[1]) }.Select(s => s.Reserved));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_repair_starts_while_another_approval_waits_for_the_same_part()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RACE-5", (3, 8m));
        var ready = await shop.ApprovedAsync((part, 1));
        var (work, estimate) = await shop.ConfirmedAsync((part, 2));
        var decide = await shop.CounterDecisionAsync(work, estimate);

        // The gate reads what its own work order has reserved, so it waits for no part (F3).
        await using var holder = await shop.HoldAsync("stock_balances", $"part_id = '{part}'");
        var approval = decide("approve");
        await fixture.WaitUntilQueuedAsync(holder.ProcessID, 1, Ct, approval);
        var started = await shop.MoveAsync(ready, "InRepair").WaitAsync(Limit, Ct);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.False(approval.IsCompleted, "The approval finished while its part was still held.");
        await holder.ExecuteAsync("COMMIT", Ct);

        Assert.Equal(HttpStatusCode.OK, (await approval.WaitAsync(Limit, Ct)).StatusCode);
        Assert.Equal(3, (await shop.StockAsync(part)).Reserved);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Two_uses_of_the_last_approved_unit_use_it_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RACE-6", (5, 8m));
        var work = await shop.InRepairAsync((part, 1));
        var version = await shop.VersionAsync(work);

        var responses = await MeetAsync(
            shop, "work_orders", $"id = '{work}'",
            () => shop.UseAsync(shop.Technician, work, part, 1, version),
            () => shop.UseAsync(shop.Owner, work, part, 1, version));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode));
        Assert.Equal(ProblemTypes.StaleWorkOrder, await ProblemTypeAsync(responses[1]));
        Assert.Equal(1, (await shop.NeedAsync(work, part)).Used);
        await shop.AssertBalancedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_use_and_a_revision_that_drops_the_part_cannot_both_succeed(bool useFirst)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RACE-7", (5, 8m));
        var other = await shop.PartAsync("RACE-7B", (5, 8m));
        var work = await shop.InRepairAsync((part, 1));
        var decide = await shop.CounterDecisionAsync(work, await shop.ConfirmLinesAsync(work, (other, 1)));
        var version = await shop.VersionAsync(work);
        Func<Task<HttpResponseMessage>> use = () => shop.UseAsync(shop.Technician, work, part, 1, version);
        Func<Task<HttpResponseMessage>> approve = () => decide("approve");

        var responses = await MeetAsync(shop, "work_orders", $"id = '{work}'", useFirst ? use : approve, useFirst ? approve : use);

        // The approval does not name a version, so it must see the use itself. The use names the one the approval has just replaced.
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode));
        Assert.Equal(
            useFirst ? ProblemTypes.EstimateOmitsConsumedPart : ProblemTypes.StaleWorkOrder, await ProblemTypeAsync(responses[1]));
        var need = await shop.NeedAsync(work, part);
        Assert.Equal(useFirst ? (true, 1) : (false, 0), (need.Open, need.Used));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task An_archive_that_meets_an_approval_takes_effect_before_or_after_it_and_never_in_between()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RACE-8", (5, 8m));
        var (work, estimate) = await shop.ConfirmedAsync((part, 1));
        var decide = await shop.CounterDecisionAsync(work, estimate);

        // The archive is first in the queue, so the approval reads the part only after it, although it asked while the part was active.
        var responses = await MeetAsync(
            shop, "stock_balances", $"part_id = '{part}'",
            () => shop.Owner.Http.PostAsync($"/api/inventory/parts/{part}/archive", null, Ct),
            () => decide("approve"));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode));
        Assert.Equal(ProblemTypes.PartArchived, await ProblemTypeAsync(responses[1]));
        Assert.Equal(0, await shop.CountAsync("estimate_part_demands", "true"));
        Assert.DoesNotContain(await shop.MovementsAsync(part), m => m.Kind == "Reserve");
    }

    [Fact]
    public async Task A_confirmation_waits_for_an_archive_of_its_part_and_is_then_refused()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RACE-10", (5, 8m));
        var work = await shop.DiagnosedAsync();
        var draft = await shop.DraftLinesAsync(work, [new EstimateLineRequest("Part", null, null, 1, 10m, 10m, part)]);
        var request = new ConfirmRequest(await shop.VersionAsync(work), draft.Version, DateTimeOffset.UtcNow.AddDays(7));

        // A confirmation changes no stock, yet it takes the part's lock, so it cannot confirm a part that is just being archived (F7).
        var responses = await MeetAsync(
            shop, "stock_balances", $"part_id = '{part}'",
            () => shop.Owner.Http.PostAsync($"/api/inventory/parts/{part}/archive", null, Ct),
            () => shop.Owner.Http.PostAsJsonAsync($"/api/estimates/{draft.Id}/confirm", request, Ct));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode));
        Assert.Equal(ProblemTypes.PartArchived, await ProblemTypeAsync(responses[1]));
        Assert.Equal("Draft", await shop.ReadAsync($"SELECT status FROM estimates WHERE id = '{draft.Id}'"));
    }

    [Fact]
    public async Task A_change_that_forgot_its_lock_cannot_overwrite_a_later_one()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RACE-9", (3, 8m));
        var work = await shop.InRepairAsync((part, 2));
        await using var careless = await shop.Shop.BeginAsync();
        var db = careless.Scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var balance = await db.StockBalances.SingleAsync(b => b.PartId == part, Ct);
        var demand = await db.EstimatePartDemands.SingleAsync(d => d.WorkOrderId == work, Ct);

        await shop.UsedAsync(work, part, 1);

        balance.Release(1);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync(Ct));
        db.Entry(balance).State = EntityState.Detached;
        demand.Consume(1);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync(Ct));
    }

    /// <summary>What the work order has reserved of the part, and what it still misses.</summary>
    private static async Task<(int Reserved, int Shortfall)> CoveredAsync(PartShop shop, Guid work, Guid part)
    {
        var need = await shop.NeedAsync(work, part);
        return (need.Reserved, need.Shortfall);
    }

    private static Task<HttpResponseMessage> CountDownAsync(PartShop shop, Guid part, int quantity) =>
        shop.Owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/count-down", new AdjustStockRequest(Guid.NewGuid(), quantity, "Counted", null), Ct);

    /// <summary>
    /// Holds the row until each request has queued behind it, in the given order, and then lets them go. PostgreSQL grants a row to its
    /// waiters in the order they queued.
    /// </summary>
    private async Task<HttpResponseMessage[]> MeetAsync(
        PartShop shop, string table, string condition, params Func<Task<HttpResponseMessage>>[] sends)
    {
        await using var holder = await shop.HoldAsync(table, condition);
        var requests = new List<Task<HttpResponseMessage>>();
        foreach (var send in sends)
        {
            requests.Add(send());
            await fixture.WaitUntilQueuedAsync(holder.ProcessID, requests.Count, Ct, [.. requests]);
        }

        await holder.ExecuteAsync("COMMIT", Ct);
        return await Task.WhenAll(requests).WaitAsync(Limit, Ct);
    }
}
