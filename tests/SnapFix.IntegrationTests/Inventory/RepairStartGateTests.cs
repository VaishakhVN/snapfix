using System.Net;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// A repair needs all of its approved parts (ADR 0027, decision 12): it does not start, resume or count as done while one is missing.
/// What counts is what is reserved, used or waived for the work order, never what is merely in stock.
/// </summary>
public sealed class RepairStartGateTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task A_repair_does_not_start_while_any_part_is_missing()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var covered = await shop.PartAsync("GATE-1", (5, 2m));
        var missing = await shop.PartAsync("GATE-1B", (1, 2m));
        var work = await shop.ApprovedAsync((covered, 2), (missing, 2));

        await shop.ExpectNothingWrittenAsync(
            () => shop.MoveAsync(work, "InRepair"), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);

        // It starts once the last unit has arrived and was reserved for it.
        await PartShop.ReceiveAsync(shop.Technician, missing, 1, 2m);
        await shop.SettleFillsAsync();
        await shop.MovedAsync(work, "InRepair");
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Stock_that_is_not_reserved_for_the_work_order_does_not_open_the_gate()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("GATE-2");
        var work = await shop.ApprovedAsync((part, 1));

        // The work order's lock keeps the fill waiting, so the unit that arrives is in stock and not yet reserved.
        await using var holder = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await holder.ExecuteAsync($"SELECT 1 FROM work_orders WHERE id = '{work}' FOR UPDATE", Ct);
        await PartShop.ReceiveAsync(shop.Owner, part, 1, 2m);
        var start = shop.MoveAsync(work, "InRepair");
        await fixture.WaitUntilBlockedByAsync(holder, start, Ct);
        var stock = await shop.StockAsync(part);
        Assert.Equal((1, 0), (stock.OnHand, stock.Reserved));
        await holder.ExecuteAsync("COMMIT", Ct);

        // Whichever of the two came first, the repair starts only with its unit reserved.
        using var started = await start.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        if (started.StatusCode != HttpStatusCode.OK)
        {
            Assert.Equal(ProblemTypes.PartsNotReserved, await ProblemTypeAsync(started));
            await shop.SettleFillsAsync();
            await shop.MovedAsync(work, "InRepair");
        }

        Assert.Equal(1, (await shop.NeedAsync(work, part)).Reserved);
    }

    [Fact]
    public async Task A_repair_is_not_reported_as_done_from_diagnosis_while_a_part_is_missing()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("GATE-3");
        var work = await shop.ApprovedAsync((part, 1));

        await shop.ExpectNothingWrittenAsync(
            () => shop.MoveAsync(work, "ReadyForCollection", "Repaired"), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);

        // A device that goes back unrepaired needs no parts, and its shortfall ends with the approval.
        await shop.MovedAsync(work, "ReadyForCollection", "NotRepaired");
        var need = await shop.NeedAsync(work, part);
        Assert.Equal((false, 0), (need.Open, need.Shortfall));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_repair_does_not_resume_while_a_part_is_missing()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("GATE-4", (1, 2m));
        var work = await shop.InRepairAsync((part, 1));
        var use = await shop.UsedAsync(work, part, 1);
        await shop.RepairedAsync(work);

        // What was used is covered, so nothing is missing and the repair may resume.
        await shop.MovedAsync(work, "InRepair");
        await shop.RepairedAsync(work);

        // An archived part is not reserved again, so the unit that came back leaves the work order short.
        await shop.ArchiveAsync(part);
        await shop.ReturnedAsync(work, use.Id, 1);
        await shop.ExpectNothingWrittenAsync(
            () => shop.MoveAsync(work, "InRepair"), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);

        await shop.ArchiveAsync(part, archived: false);
        await shop.SettleFillsAsync();
        await shop.MovedAsync(work, "InRepair");
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_shortfall_that_a_revision_adds_during_the_repair_blocks_the_use_and_not_the_work()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("GATE-5", (1, 2m));
        var work = await shop.InRepairAsync((part, 1));

        await shop.ReviseAsync(work, (part, 2));

        Assert.Equal("InRepair", (await DetailAsync(shop.Owner, work)).Status);
        Assert.Equal(1, (await shop.NeedAsync(work, part)).Shortfall);
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 2), HttpStatusCode.Conflict, ProblemTypes.PartsNotReserved);
        await shop.UsedAsync(work, part, 1);

        // The gate is at the start. A repair that runs may also be finished without the unit that never came.
        await shop.RepairedAsync(work);
        Assert.Equal("ReadyForCollection", (await DetailAsync(shop.Owner, work)).Status);
        await shop.AssertBalancedAsync();
    }
}
