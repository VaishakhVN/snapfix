using System.Net;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// Putting used parts back (ADR 0027, decision 7, R7, R10 and F14). A return names the use it reverses, gives back that use's cost and
/// never more units than are still out from it. Only an owner returns, with a reason, in any status of the work order.
/// </summary>
public sealed class PartReturnTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task A_return_gives_back_the_cost_of_its_use_and_not_the_current_average()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RET-1", (3, 10m));
        var work = await shop.InRepairAsync((part, 2));
        var use = await shop.UsedAsync(work, part, 2);

        // The average is now far above what the units left at: one unit at 10 and three at 50.
        await PartShop.ReceiveAsync(shop.Owner, part, 3, 50m);
        var version = await shop.VersionAsync(work);
        var parts = await shop.ReturnedAsync(work, use.Id, 1);

        Assert.Equal(version + 1, parts.Version);
        var returned = Assert.Single(parts.Uses);
        Assert.Equal((2, 1, 1), (returned.Quantity, returned.Returned, returned.Outstanding));
        var movement = Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Return");
        Assert.Equal((1, 10m, 10m, 170m), (movement.Quantity, movement.UnitCost, movement.ValueDelta, movement.ValueAfter));
        Assert.Equal((use.Id, work, shop.Shop.Account.OwnerEmail), (movement.ConsumptionId, movement.WorkOrderId, movement.ActorEmail));
        Assert.Equal("Not needed after all", movement.Reason);

        var entry = Assert.Single((await DetailAsync(shop.Technician, work)).Events, e => e.Kind == "PartsReturned");
        Assert.Equal(new WorkOrderEventPart(part, "RET-1", "Part RET-1", 1, "Not needed after all"), entry.Part);
        await shop.SettleFillsAsync();
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Returning_a_use_in_parts_restores_its_value_exactly()
    {
        await using var shop = await PartShop.StartAsync(fixture);

        // Five of value over three units: no unit has a cost that four decimals can hold.
        var part = await shop.PartAsync("RET-2", (1, 1m), (2, 2m));
        var work = await shop.InRepairAsync((part, 3));
        var use = await shop.UsedAsync(work, part, 2);
        Assert.Equal(1.6667m, (await shop.StockAsync(part)).Value);

        await shop.ReturnedAsync(work, use.Id, 1);
        await shop.ReturnedAsync(work, use.Id, 1);

        Assert.Equal((3, 5m), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Value));
        await shop.SettleFillsAsync();
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_return_is_bounded_by_what_is_still_out_from_its_own_use()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RET-3", (5, 2m));
        var work = await shop.InRepairAsync((part, 3));
        var first = await shop.UsedAsync(work, part, 1);
        var second = await shop.UsedAsync(work, part, 2);

        // Three units are used in all, but only one of them under the first use.
        await shop.ExpectNothingWrittenAsync(
            () => shop.ReturnAsync(shop.Owner, work, first.Id, 2), HttpStatusCode.Conflict, ProblemTypes.ReturnExceedsUse);
        await shop.ReturnedAsync(work, second.Id, 1);
        await shop.ExpectNothingWrittenAsync(
            () => shop.ReturnAsync(shop.Owner, work, second.Id, 2), HttpStatusCode.Conflict, ProblemTypes.ReturnExceedsUse);
        await shop.ReturnedAsync(work, second.Id, 1);
        await shop.ExpectNothingWrittenAsync(
            () => shop.ReturnAsync(shop.Owner, work, second.Id, 1), HttpStatusCode.Conflict, ProblemTypes.ReturnExceedsUse);

        Assert.Equal(1, (await shop.NeedAsync(work, part)).Used);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Only_an_owner_returns_parts_and_only_with_a_reason()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        using var device = await shop.CounterDeviceAsync();
        var part = await shop.PartAsync("RET-4", (5, 2m));
        var work = await shop.InRepairAsync((part, 2));
        var use = await shop.UsedAsync(work, part, 1);

        await shop.ExpectNothingWrittenAsync(() => shop.ReturnAsync(shop.Technician, work, use.Id, 1), HttpStatusCode.Forbidden);
        await shop.ExpectNothingWrittenAsync(() => shop.ReturnAsync(device, work, use.Id, 1), HttpStatusCode.Forbidden);
        await shop.ExpectNothingWrittenAsync(() => shop.ReturnAsync(shop.Owner, work, use.Id, 1, " "), HttpStatusCode.BadRequest);
        await shop.ExpectNothingWrittenAsync(
            () => shop.ReturnAsync(shop.Owner, work, use.Id, 1, new string('x', 201)), HttpStatusCode.BadRequest);
        await shop.ExpectNothingWrittenAsync(() => shop.ReturnAsync(shop.Owner, work, use.Id, 0), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_return_names_a_use_of_that_very_work_order()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RET-5", (5, 2m));
        var work = await shop.InRepairAsync((part, 1));
        var other = await shop.InRepairAsync((part, 1));
        var use = await shop.UsedAsync(work, part, 1);
        var reservation = Guid.Parse(await shop.ReadAsync(
            $"SELECT id::text FROM stock_movements WHERE kind = 'Reserve' AND work_order_id = '{other}'"));

        await shop.ExpectNothingWrittenAsync(() => shop.ReturnAsync(shop.Owner, other, use.Id, 1), HttpStatusCode.NotFound);
        await shop.ExpectNothingWrittenAsync(() => shop.ReturnAsync(shop.Owner, other, reservation, 1), HttpStatusCode.NotFound);
        await shop.ExpectNothingWrittenAsync(() => shop.ReturnAsync(shop.Owner, work, Guid.NewGuid(), 1), HttpStatusCode.NotFound);

        // A return is not itself a use, so it cannot be returned.
        await shop.ReturnedAsync(work, use.Id, 1);
        var returned = Guid.Parse(await shop.ReadAsync("SELECT id::text FROM stock_movements WHERE kind = 'Return'"));
        await shop.ExpectNothingWrittenAsync(() => shop.ReturnAsync(shop.Owner, work, returned, 1), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_same_return_sent_twice_counts_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RET-6", (5, 2m));
        var work = await shop.InRepairAsync((part, 2));
        var use = await shop.UsedAsync(work, part, 2);
        var seen = await shop.VersionAsync(work);

        Assert.Equal(HttpStatusCode.OK, (await shop.ReturnAsync(shop.Owner, work, use.Id, 1, version: seen)).StatusCode);
        await shop.ExpectNothingWrittenAsync(
            () => shop.ReturnAsync(shop.Owner, work, use.Id, 1, version: seen), HttpStatusCode.Conflict, ProblemTypes.StaleWorkOrder);

        Assert.Equal(1, (await shop.NeedAsync(work, part)).Used);
    }

    [Fact]
    public async Task A_unit_that_comes_back_during_the_repair_is_reserved_for_it_again()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RET-7", (2, 2m));
        var work = await shop.InRepairAsync((part, 2));
        var use = await shop.UsedAsync(work, part, 2);

        await shop.ReturnedAsync(work, use.Id, 1);
        await shop.SettleFillsAsync();

        var need = await shop.NeedAsync(work, part);
        Assert.Equal((2, 1, 1, 0), (need.Approved, need.Reserved, need.Used, need.Shortfall));
        await shop.UsedAsync(work, part, 1);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_unit_that_comes_back_after_the_work_order_closed_goes_to_a_repair_that_waits()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RET-8", (1, 2m));
        var closed = await shop.InRepairAsync((part, 1));
        var use = await shop.UsedAsync(closed, part, 1);
        await shop.RepairedAsync(closed);
        await shop.MovedAsync(closed, "Collected");
        await shop.MovedAsync(closed, "Closed");
        var waiting = await shop.ApprovedAsync((part, 1));
        Assert.Equal(1, (await shop.NeedAsync(waiting, part)).Shortfall);

        await shop.ReturnedAsync(closed, use.Id, 1);
        await shop.SettleFillsAsync();

        var need = await shop.NeedAsync(closed, part);
        Assert.Equal((false, 0, 0, 0), (need.Open, need.Reserved, need.Used, need.Shortfall));
        Assert.Equal(1, (await shop.NeedAsync(waiting, part)).Reserved);
        Assert.Contains((await DetailAsync(shop.Owner, closed)).Events, e => e.Kind == "PartsReturned");
        await shop.AssertBalancedAsync();
    }
}
