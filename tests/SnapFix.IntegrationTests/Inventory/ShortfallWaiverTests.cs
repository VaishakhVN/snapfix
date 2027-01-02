using System.Net;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// The owner's waiver of a shortfall, with the limits of ADR 0027, D16: it only takes units out of what the repair waits for. It adds no
/// stock, nothing is used against it, it never widens what the customer approved, and both histories record who waived what and why.
/// </summary>
public sealed class ShortfallWaiverTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task A_waiver_lets_the_repair_start_changes_no_stock_and_is_on_both_histories()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("WVR-1", (1, 9m));
        var work = await shop.ApprovedAsync((part, 3));
        await shop.ExpectNothingWrittenAsync(
            () => shop.MoveAsync(work, "InRepair"), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);
        var version = await shop.VersionAsync(work);

        var parts = await shop.WaivedAsync(work, part, 2);

        Assert.Equal(version + 1, parts.Version);
        var need = Assert.Single(parts.Parts);
        Assert.Equal((3, 1, 0, 2, 0), (need.Approved, need.Reserved, need.Used, need.Waived, need.Shortfall));
        var stock = await shop.StockAsync(part);
        Assert.Equal((1, 1, 9m), (stock.OnHand, stock.Reserved, stock.Value));

        // The movement history and the timeline both name the actor, the reason and the quantity.
        var movement = Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Waive");
        Assert.Equal((2, null, 0m, 9m, 1), (movement.Quantity, movement.UnitCost, movement.ValueDelta, movement.ValueAfter, movement.OnHandAfter));
        Assert.Equal(
            ("The supplier is out of stock", shop.Shop.Account.OwnerEmail, work),
            (movement.Reason, movement.ActorEmail, movement.WorkOrderId));
        var entry = Assert.Single((await DetailAsync(shop.Technician, work)).Events, e => e.Kind == "ShortfallWaived");
        Assert.Equal(new WorkOrderEventPart(part, "WVR-1", "Part WVR-1", 2, "The supplier is out of stock"), entry.Part);
        Assert.Equal((version + 1, shop.Shop.Account.OwnerEmail), (entry.Version, entry.ActorEmail));

        await shop.MovedAsync(work, "InRepair");
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Nothing_is_used_against_a_waiver_even_when_stock_arrives()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("WVR-2", (1, 9m));
        var work = await shop.ApprovedAsync((part, 3));
        await shop.WaivedAsync(work, part, 2);
        await shop.MovedAsync(work, "InRepair");

        // Two units are approved and waived, one is reserved: only that one can be used.
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Owner, work, part, 2), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);
        await shop.UsedAsync(work, part, 1);
        await PartShop.ReceiveAsync(shop.Owner, part, 5, 9m);
        await shop.SettleFillsAsync();

        // The stock that arrived covers no waived unit, so it stays available for others.
        var stock = await shop.StockAsync(part);
        Assert.Equal((5, 0, 5), (stock.OnHand, stock.Reserved, stock.Available));
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Owner, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_waiver_covers_no_more_than_is_missing()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("WVR-3", (1, 9m));
        var covered = await shop.PartAsync("WVR-3B", (4, 9m));
        var unlisted = await shop.PartAsync("WVR-3C");
        var work = await shop.ApprovedAsync((part, 3), (covered, 1));

        await shop.ExpectNothingWrittenAsync(
            () => shop.WaiveAsync(shop.Owner, work, part, 3), HttpStatusCode.Conflict, ProblemTypes.WaiverExceedsShortfall);
        await shop.ExpectNothingWrittenAsync(
            () => shop.WaiveAsync(shop.Owner, work, covered, 1), HttpStatusCode.Conflict, ProblemTypes.WaiverExceedsShortfall);
        await shop.ExpectNothingWrittenAsync(
            () => shop.WaiveAsync(shop.Owner, work, unlisted, 1), HttpStatusCode.Conflict, ProblemTypes.PartNotApproved);

        // A waiver of some of the missing units leaves the repair waiting for the rest.
        await shop.WaivedAsync(work, part, 1);
        await shop.ExpectNothingWrittenAsync(
            () => shop.MoveAsync(work, "InRepair"), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);
        await shop.ExpectNothingWrittenAsync(
            () => shop.WaiveAsync(shop.Owner, work, part, 2), HttpStatusCode.Conflict, ProblemTypes.WaiverExceedsShortfall);
        await shop.WaivedAsync(work, part, 1);
        await shop.MovedAsync(work, "InRepair");
    }

    [Fact]
    public async Task Only_an_owner_waives_and_only_with_a_reason()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        using var device = await shop.CounterDeviceAsync();
        var part = await shop.PartAsync("WVR-4");
        var work = await shop.ApprovedAsync((part, 1));
        var seen = await shop.VersionAsync(work);

        await shop.ExpectNothingWrittenAsync(() => shop.WaiveAsync(shop.Technician, work, part, 1), HttpStatusCode.Forbidden);
        await shop.ExpectNothingWrittenAsync(() => shop.WaiveAsync(device, work, part, 1), HttpStatusCode.Forbidden);
        await shop.ExpectNothingWrittenAsync(() => shop.WaiveAsync(shop.Owner, work, part, 1, " "), HttpStatusCode.BadRequest);
        await shop.ExpectNothingWrittenAsync(
            () => shop.WaiveAsync(shop.Owner, work, part, 1, new string('x', 201)), HttpStatusCode.BadRequest);
        await shop.ExpectNothingWrittenAsync(() => shop.WaiveAsync(shop.Owner, work, part, 0), HttpStatusCode.BadRequest);

        // The same waiver sent twice counts once.
        await shop.WaivedAsync(work, part, 1);
        await shop.ExpectNothingWrittenAsync(
            () => shop.WaiveAsync(shop.Owner, work, part, 1, version: seen), HttpStatusCode.Conflict, ProblemTypes.StaleWorkOrder);
    }

    [Fact]
    public async Task A_waiver_ends_with_the_approval_it_was_given_under()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("WVR-5", (1, 9m));
        var work = await shop.ApprovedAsync((part, 2));
        await shop.WaivedAsync(work, part, 1);

        // A new approval is a new scope: the owner has waived nothing of it yet, so the repair waits again.
        await shop.ReviseAsync(work, (part, 3));

        var need = await shop.NeedAsync(work, part);
        Assert.Equal((3, 1, 0, 2), (need.Approved, need.Reserved, need.Waived, need.Shortfall));
        await shop.ExpectNothingWrittenAsync(
            () => shop.MoveAsync(work, "InRepair"), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Nothing_is_waived_once_the_device_was_collected()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("WVR-6", (1, 9m));
        var work = await shop.InRepairAsync((part, 1));
        var use = await shop.UsedAsync(work, part, 1);
        await shop.RepairedAsync(work);
        await shop.MovedAsync(work, "Collected");
        await shop.ReturnedAsync(work, use.Id, 1);
        await shop.SettleFillsAsync();

        // The unit that came back is not held for a device that has left, and there is nothing to waive for it either.
        Assert.Equal(0, (await shop.StockAsync(part)).Reserved);
        await shop.ExpectNothingWrittenAsync(
            () => shop.WaiveAsync(shop.Owner, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.WorkOrderFinished);
        await shop.MovedAsync(work, "Closed");
        await shop.AssertBalancedAsync();
    }
}
