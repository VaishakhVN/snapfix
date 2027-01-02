using System.Net;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.IntegrationTests.Estimates;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// Reservations against approved estimates (ADR 0027, decisions 4 and 5, R1 to R4). A reservation never exceeds the stock; a shortfall is
/// recorded, not refused, and filled once stock arrives; every path that ends an approval gives its reservations back.
/// </summary>
public sealed class ReservationTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Approval_reserves_the_part_lines_and_the_stock_reconciles()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RES-1", (5, 4m));

        var work = await shop.ApprovedAsync((part, 2));

        var stock = await shop.StockAsync(part);
        Assert.Equal((5, 2, 3, 20m), (stock.OnHand, stock.Reserved, stock.Available, stock.Value));
        var reserved = Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Reserve");
        Assert.Equal((2, null, 0m, work), (reserved.Quantity, reserved.UnitCost, reserved.ValueDelta, reserved.WorkOrderId));
        Assert.NotNull(reserved.ActorEmail);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_partial_shortfall_approves_reserves_what_is_available_and_shows_the_rest()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RES-2", (1, 9m));
        var none = await shop.PartAsync("RES-2B");

        var work = await shop.ApprovedAsync((part, 3), (none, 1));

        Assert.Equal((1, 0), ((await shop.StockAsync(part)).Reserved, (await shop.StockAsync(part)).Available));
        var parts = (await shop.PartsAsync(work)).Parts;
        Assert.Equal([("RES-2", 3, 1, 2), ("RES-2B", 1, 0, 1)], parts.Select(p => (p.Sku, p.Approved, p.Reserved, p.Shortfall)));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Stock_that_arrives_fills_the_oldest_approval_first_and_then_the_next()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RES-3", (1, 2m));
        Guid[] approved = [await shop.ApprovedAsync((part, 3)), await shop.ApprovedAsync((part, 1)), await shop.ApprovedAsync((part, 1))];

        // Two more units: the oldest approval takes both, and the newer ones wait.
        await PartShop.ReceiveAsync(shop.Owner, part, 2, 2m);
        await shop.SettleFillsAsync();
        await ExpectReservedAsync(3, 0, 0);

        // Units that a count finds serve repairs as a receipt does, and one change may serve several: two of the three units go to the
        // newer approvals, and the last one to nobody.
        await shop.CountedUpAsync(part, 3, 2m);
        await shop.SettleFillsAsync();
        await ExpectReservedAsync(3, 1, 1);
        Assert.Equal(1, (await shop.StockAsync(part)).Available);
        await shop.AssertBalancedAsync();

        async Task ExpectReservedAsync(params int[] expected)
        {
            var reserved = new List<int>();
            foreach (var work in approved)
            {
                reserved.Add((await shop.NeedAsync(work, part)).Reserved);
            }

            Assert.Equal(expected, reserved);
        }
    }

    [Fact]
    public async Task Approving_a_new_estimate_replaces_the_reservations_of_the_one_it_supersedes()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var kept = await shop.PartAsync("RES-4", (3, 20m));
        var dropped = await shop.PartAsync("RES-4B", (3, 20m));
        var added = await shop.PartAsync("RES-4C", (3, 20m));
        var work = await shop.ApprovedAsync((kept, 2), (dropped, 1));
        var waiting = await shop.ApprovedAsync((dropped, 3));
        Assert.Equal(1, (await shop.NeedAsync(waiting, dropped)).Shortfall);

        await shop.ReviseAsync(work, (kept, 1), (added, 2));
        await shop.SettleFillsAsync();

        // The unit it no longer needs is free, and the repair that was waiting for it has it.
        Assert.Equal((1, 2), ((await shop.StockAsync(kept)).Reserved, (await shop.StockAsync(added)).Reserved));
        Assert.Equal(3, (await shop.NeedAsync(waiting, dropped)).Reserved);
        Assert.False((await shop.NeedAsync(work, dropped)).Open);
        await shop.AssertBalancedAsync();

        // The part it dropped was never used, and the repair no longer waits for it.
        await shop.MovedAsync(work, "InRepair");
    }

    [Fact]
    public async Task A_declined_estimate_leaves_the_approved_reservation_alone()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RES-5", (3, 5m));
        var work = await shop.ApprovedAsync((part, 2));

        var decide = await shop.CounterDecisionAsync(work, await shop.ConfirmLinesAsync(work, (part, 1)));
        Assert.Equal(HttpStatusCode.OK, (await decide("decline")).StatusCode);

        Assert.Equal(2, (await shop.StockAsync(part)).Reserved);
        await shop.AssertBalancedAsync();
    }

    [Theory]
    [InlineData("NotRepaired")]
    [InlineData("Repaired")]
    public async Task The_end_of_the_work_gives_back_what_was_not_used(string outcome)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RES-6", (3, 30m));
        var work = await shop.InRepairAsync((part, 3));
        var waiting = await shop.ApprovedAsync((part, 1));
        await shop.UsedAsync(work, part, 1);

        await shop.RepairedAsync(work, outcome);
        if (outcome == "Repaired")
        {
            await shop.MovedAsync(work, "Collected");
            Assert.Equal(2, (await shop.NeedAsync(work, part)).Reserved);
            await shop.MovedAsync(work, "Closed");
        }

        await shop.SettleFillsAsync();
        var need = await shop.NeedAsync(work, part);
        Assert.Equal((false, 0, 1, 0), (need.Open, need.Reserved, need.Used, need.Shortfall));

        // One of the two units goes to the repair that waited, and the release names who ended the work.
        Assert.Equal(1, (await shop.NeedAsync(waiting, part)).Reserved);
        Assert.Equal((2, 1), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Reserved));
        var released = Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Release");
        Assert.Equal((2, shop.Shop.Account.OwnerEmail, work), (released.Quantity, released.ActorEmail, released.WorkOrderId));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task The_same_approval_sent_twice_reserves_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RES-7", (5, 8m));
        var (work, estimate) = await shop.ConfirmedAsync((part, 2));
        var deviceEmail = await shop.Shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var (session, counter) = await ApprovalScenario.StartSessionAsync(fixture, shop.Shop, shop.Owner, work, estimate, deviceEmail);
        var view = await ApprovalScenario.ExpectOkAsync<CounterApprovalResponse>(await counter.Http.GetAsync("/api/counter/approval", Ct));
        var submission = Guid.NewGuid();

        var first = await ApprovalScenario.DecideAsync(counter, session, "approve", view.Digest, submission);
        var settled = await shop.StateAsync();
        var second = await ApprovalScenario.DecideAsync(counter, session, "approve", view.Digest, submission);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        Assert.Equal(settled, await shop.StateAsync());
        Assert.Equal(2, (await shop.StockAsync(part)).Reserved);
    }

    [Fact]
    public async Task The_counter_shows_each_part_by_name_and_sku_and_never_its_cost()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RES-8", (2, 731.17m));
        var (work, estimate) = await shop.ConfirmedAsync((part, 1));
        var deviceEmail = await shop.Shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var (_, device) = await ApprovalScenario.StartSessionAsync(fixture, shop.Shop, shop.Owner, work, estimate, deviceEmail);

        var view = await ApprovalScenario.ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));

        var line = Assert.Single(view.Lines);
        Assert.Equal(("Part RES-8", "RES-8"), (line.Description, line.PartSku));
        var body = await device.Http.GetStringAsync("/api/counter/approval", Ct);
        Assert.DoesNotContain("731.17", body);
        Assert.DoesNotContain("cost", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_archived_part_refuses_the_approval_and_reserves_nothing()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("RES-9", (2, 3m));
        var (work, estimate) = await shop.ConfirmedAsync((part, 1));
        var decide = await shop.CounterDecisionAsync(work, estimate);
        await shop.ArchiveAsync(part);

        await shop.ExpectNothingWrittenAsync(() => decide("approve"), HttpStatusCode.Conflict, ProblemTypes.PartArchived);

        // Once the part is restored, the same customer may approve the same estimate.
        await shop.ArchiveAsync(part, archived: false);
        Assert.Equal(HttpStatusCode.OK, (await decide("approve")).StatusCode);
        Assert.Equal(1, (await shop.StockAsync(part)).Reserved);
    }
}
