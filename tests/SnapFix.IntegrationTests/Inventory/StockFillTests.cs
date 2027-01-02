using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates;
using SnapFix.Api.Modules.Inventory;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Inventory.Domain;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// The job that reserves stock for the shortfalls waiting for it (ADR 0027, D14): it is as durable as the stock it is for, it may be cut
/// off, repeated or run several times at once, and it stays inside its own shop.
/// </summary>
public sealed class StockFillTests(IntegrationFixture fixture)
{
    /// <summary>The longest a fill or a request may take once the lock it waited for is free.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_fill_is_asked_for_in_the_transaction_that_brings_the_stock(bool committed)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-1");
        var owner = await IdOfAsync(fixture, shop.Shop.Account.OwnerEmail);

        await using (var receipt = await shop.Shop.BeginAsync())
        {
            var received = await receipt.Scope.ServiceProvider.GetRequiredService<InventoryCommands>()
                .RecordAsync(ShelfChange.Receipt(Guid.NewGuid(), part, 1, 2m, owner), Ct);
            Assert.True(received.Succeeded);
            await receipt.EndAsync(committed);
        }

        // Both or neither: no stock without its fill, and no fill without its stock.
        Assert.Equal(committed ? 1 : 0, (await shop.StockAsync(part)).OnHand);
        Assert.Equal(committed ? 1 : 0, await shop.CountAsync("jobs", $"kind = '{StockFill.Kind}' AND subject_id = '{part}'"));
    }

    [Fact]
    public async Task Staff_may_cause_a_fill_by_a_receipt_and_the_ledger_names_no_person_for_it()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        using var device = await shop.CounterDeviceAsync();
        var part = await shop.PartAsync("FILL-2");
        var work = await shop.ApprovedAsync((part, 2));
        var version = await shop.VersionAsync(work);

        // A counter device brings in no stock, so it causes no fill either.
        await shop.ExpectNothingWrittenAsync(
            () => device.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 1, 2m), Ct), HttpStatusCode.Forbidden);

        await PartShop.ReceiveAsync(shop.Technician, part, 1, 2m);
        await shop.SettleFillsAsync();

        var filled = Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Reserve");
        Assert.Equal((1, null, work), (filled.Quantity, filled.ActorEmail, filled.WorkOrderId));
        var received = Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Receipt");
        Assert.Equal(shop.TechnicianEmail, received.ActorEmail);

        // A fill is not a person's change to the work order, so whoever has it open does not lose their edit.
        Assert.Equal(version, await shop.VersionAsync(work));
        Assert.Equal((1, 1), ((await shop.NeedAsync(work, part)).Reserved, (await shop.NeedAsync(work, part)).Shortfall));
    }

    [Fact]
    public async Task A_fill_that_is_cut_off_leaves_nothing_behind_and_the_next_one_completes_it()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-3");
        var work = await shop.ApprovedAsync((part, 2));
        await shop.ReceiveWithoutFillAsync(part, 2);
        var before = await shop.StateAsync();

        // Everything a fill writes is in the transaction that finishes its job, so its first half alone writes nothing.
        await shop.Shop.InScopeAsync(s => s.GetRequiredService<StockFillJob>().HandleAsync(new JobContext(Guid.NewGuid(), shop.TenantId, part, 1), Ct));
        Assert.Equal(before, await shop.StateAsync());

        // The process dies after the writes and before the commit.
        await using (var cutOff = await shop.Shop.BeginAsync())
        {
            await shop.FillInAsync(cutOff.Scope.ServiceProvider, part);
            await cutOff.EndAsync(commit: false);
        }

        Assert.Equal(before, await shop.StateAsync());

        await shop.FillAsync(part);
        Assert.Equal(2, (await shop.NeedAsync(work, part)).Reserved);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task An_owner_may_retry_a_fill_that_failed_for_good_and_it_reserves_what_is_missing_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-DEAD");
        var work = await shop.ApprovedAsync((part, 2));
        await shop.ReceiveWithoutFillAsync(part, 5);
        var job = Guid.NewGuid();
        await shop.Shop.SqlAsync($"""
            INSERT INTO jobs (id, tenant_id, kind, subject_id, status, attempts, created_at, available_at, finished_at)
            VALUES ('{job}', '{shop.TenantId}', '{StockFill.Kind}', '{part}', 'Dead', 5, now() - interval '1 hour', now() - interval '1 hour', now() - interval '1 minute')
            """);
        Task<HttpResponseMessage> ActAsync(ApiClient who, string action) => who.Http.PostAsync($"/api/jobs/{job}/{action}", null, Ct);

        // It is the owner's to retry, and it cannot be put aside: its shortfall is still there (ADR 0027, C2).
        await shop.ExpectNothingWrittenAsync(() => ActAsync(shop.Technician, "retry"), HttpStatusCode.Forbidden);
        await shop.ExpectNothingWrittenAsync(() => ActAsync(shop.Owner, "handled"), HttpStatusCode.Conflict);
        var status = await shop.Owner.Http.GetStringAsync("/api/jobs/status", Ct);
        Assert.Contains("\"action\":\"Retry\"", status, StringComparison.Ordinal);
        Assert.Contains("\"label\":\"Stock fill\"", status, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, (await ActAsync(shop.Owner, "retry")).StatusCode);
        await shop.SettleFillsAsync();
        Assert.Equal((2, 0), ((await shop.NeedAsync(work, part)).Reserved, (await shop.NeedAsync(work, part)).Shortfall));

        await shop.ExpectNothingWrittenAsync(() => ActAsync(shop.Owner, "retry"), HttpStatusCode.Conflict);
        Assert.Equal(2, Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Reserve").Quantity);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Repeated_and_duplicate_fills_reserve_each_unit_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-4");
        var work = await shop.ApprovedAsync((part, 2));
        await shop.ReceiveWithoutFillAsync(part, 5);

        // Five jobs for the same part, which every runner of this process may take.
        await shop.Shop.RunAsync(async services =>
        {
            for (var request = 0; request < 5; request++)
            {
                await services.GetRequiredService<IStockLedger>().RequestFillAsync(part, Ct);
            }

            return true;
        });
        await shop.SettleFillsAsync();
        Assert.Equal((5, 2), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Reserved));

        var settled = await shop.StateAsync();
        await shop.FillAsync(part);
        await shop.FillAsync(part);

        Assert.Equal(settled, await shop.StateAsync());
        Assert.Equal(2, Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Reserve").Quantity);
        Assert.Equal(2, (await shop.NeedAsync(work, part)).Reserved);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Fills_that_meet_at_one_work_order_reserve_each_unit_once_and_go_on_to_the_next()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-5");
        var first = await shop.ApprovedAsync((part, 2));
        var second = await shop.ApprovedAsync((part, 2));
        await shop.ReceiveWithoutFillAsync(part, 3);

        // All three chose the first work order before any of them could reserve for it, so two of them come too late.
        await using var holder = await shop.HoldAsync("work_orders", $"id = '{first}'");
        var fills = Enumerable.Range(0, 3).Select(_ => shop.FillAsync(part)).ToArray();
        await fixture.WaitUntilQueuedAsync(holder.ProcessID, 3, Ct, fills);
        await holder.ExecuteAsync("COMMIT", Ct);
        await Task.WhenAll(fills).WaitAsync(Limit, Ct);
        await shop.SettleFillsAsync();

        Assert.Equal(2, (await shop.NeedAsync(first, part)).Reserved);
        Assert.Equal((1, 1), ((await shop.NeedAsync(second, part)).Reserved, (await shop.NeedAsync(second, part)).Shortfall));
        Assert.Equal([1, 2], (await shop.MovementsAsync(part)).Where(m => m.Kind == "Reserve").Select(m => m.Quantity));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_fill_and_an_approval_that_meet_at_a_part_share_its_stock()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-6");
        var waiting = await shop.ApprovedAsync((part, 2));
        var (work, estimate) = await shop.ConfirmedAsync((part, 2));
        var decide = await shop.CounterDecisionAsync(work, estimate);
        await shop.ReceiveWithoutFillAsync(part, 3);

        // Both already hold their own work order, so they meet at the part, the fill first.
        await using var holder = await shop.HoldAsync("stock_balances", $"part_id = '{part}'");
        var fill = shop.FillAsync(part);
        await fixture.WaitUntilQueuedAsync(holder.ProcessID, 1, Ct, fill);
        var approval = decide("approve");
        await fixture.WaitUntilQueuedAsync(holder.ProcessID, 2, Ct, fill, approval);
        await holder.ExecuteAsync("COMMIT", Ct);
        await fill.WaitAsync(Limit, Ct);
        Assert.Equal(HttpStatusCode.OK, (await approval.WaitAsync(Limit, Ct)).StatusCode);
        await shop.SettleFillsAsync();

        Assert.Equal(2, (await shop.NeedAsync(waiting, part)).Reserved);
        Assert.Equal((1, 1), ((await shop.NeedAsync(work, part)).Reserved, (await shop.NeedAsync(work, part)).Shortfall));
        Assert.Equal((3, 3), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Reserved));
        await shop.AssertBalancedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_fill_that_meets_the_end_of_the_approval_leaves_nothing_reserved(bool fillFirst)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-7");
        var work = await shop.ApprovedAsync((part, 2));
        var version = await shop.VersionAsync(work);
        await shop.ReceiveWithoutFillAsync(part, 2);

        var ended = await MeetAtAsync(
            shop, work, part, fillFirst, () => TransitionAsync(shop.Owner, work, "ReadyForCollection", version, "NotRepaired"));

        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        Assert.Equal((2, 0), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Reserved));
        var moved = (await shop.MovementsAsync(part)).Where(m => m.Kind != "Receipt").Select(m => m.Kind);
        Assert.Equal(fillFirst ? ["Release", "Reserve"] : [], moved);
        await shop.AssertBalancedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_fill_and_a_use_on_one_work_order_both_count(bool fillFirst)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-8", (1, 2m));
        var work = await shop.InRepairAsync((part, 1));
        await shop.ReviseAsync(work, (part, 3));
        var version = await shop.VersionAsync(work);
        await shop.ReceiveWithoutFillAsync(part, 2);

        var used = await MeetAtAsync(shop, work, part, fillFirst, () => shop.UseAsync(shop.Technician, work, part, 1, version));

        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        var need = await shop.NeedAsync(work, part);
        Assert.Equal((3, 2, 1, 0), (need.Approved, need.Reserved, need.Used, need.Shortfall));
        Assert.Equal((2, 2), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Reserved));
        await shop.AssertBalancedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_fill_and_a_waiver_of_the_same_units_cover_them_once(bool fillFirst)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-9");
        var work = await shop.ApprovedAsync((part, 2));
        var version = await shop.VersionAsync(work);
        await shop.ReceiveWithoutFillAsync(part, 2);

        var waived = await MeetAtAsync(shop, work, part, fillFirst, () => shop.WaiveAsync(shop.Owner, work, part, 2, version: version));

        var need = await shop.NeedAsync(work, part);
        if (fillFirst)
        {
            // Nothing is missing any more, so there is nothing to waive.
            Assert.Equal(HttpStatusCode.Conflict, waived.StatusCode);
            Assert.Equal(ProblemTypes.WaiverExceedsShortfall, await ProblemTypeAsync(waived));
            Assert.Equal((2, 0), (need.Reserved, need.Waived));
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, waived.StatusCode);
            Assert.Equal((0, 2), (need.Reserved, need.Waived));
            Assert.Equal(2, (await shop.StockAsync(part)).Available);
        }

        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_device_that_is_collected_while_its_fill_waits_gets_nothing_and_the_next_repair_is_served()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-10", (1, 2m));
        var work = await shop.InRepairAsync((part, 1));
        await shop.UsedAsync(work, part, 1);
        await shop.ReviseAsync(work, (part, 2));
        await shop.RepairedAsync(work);
        var version = await shop.VersionAsync(work);
        var next = await shop.ApprovedAsync((part, 1));
        await shop.ReceiveWithoutFillAsync(part, 1);

        // The fill chose this work order while the device was still in the shop.
        var collected = await MeetAtAsync(
            shop, work, part, fillFirst: false, () => TransitionAsync(shop.Owner, work, "Collected", version, collectorName: "Ana"));

        Assert.Equal(HttpStatusCode.OK, collected.StatusCode);
        Assert.Equal((0, 1), ((await shop.NeedAsync(work, part)).Reserved, (await shop.NeedAsync(work, part)).Shortfall));

        // That one fill came too late for it, and still passed the unit on to the repair that waits next.
        Assert.Equal(1, (await shop.NeedAsync(next, part)).Reserved);
        Assert.Equal((1, 1), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(part)).Reserved));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_fill_passes_over_a_collected_device_and_an_archived_part()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-11", (1, 2m));
        var gone = await shop.InRepairAsync((part, 1));
        var use = await shop.UsedAsync(gone, part, 1);
        await shop.RepairedAsync(gone);
        await shop.MovedAsync(gone, "Collected");
        var waiting = await shop.ApprovedAsync((part, 1));

        // The unit comes back while the part is archived: nobody gets it, however long they have waited.
        await shop.ArchiveAsync(part);
        await shop.ReturnedAsync(gone, use.Id, 1);
        await shop.SettleFillsAsync();
        await shop.FillAsync(part);
        Assert.Equal(0, (await shop.NeedAsync(waiting, part)).Reserved);

        // Once it is restored the unit goes to the repair that still waits, not to the older one whose device has left.
        await shop.ArchiveAsync(part, archived: false);
        await shop.SettleFillsAsync();
        Assert.Equal((true, 0, 1), ((await shop.NeedAsync(gone, part)).Open, (await shop.NeedAsync(gone, part)).Reserved, (await shop.NeedAsync(gone, part)).Shortfall));
        Assert.Equal(1, (await shop.NeedAsync(waiting, part)).Reserved);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_fill_reaches_only_the_shop_it_belongs_to()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        await using var other = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("FILL-12");
        var otherPart = await other.PartAsync("FILL-12");
        var work = await shop.ApprovedAsync((part, 1));
        var otherWork = await other.ApprovedAsync((otherPart, 1));
        await shop.ReceiveWithoutFillAsync(part, 2);
        var (before, otherBefore) = (await shop.StateAsync(), await other.NeedAsync(otherWork, otherPart));

        // A job of the other shop that names this shop's part finds nothing: the job row's shop is the only one it sees.
        await other.Shop.RunAsync(async services =>
        {
            await services.GetRequiredService<IStockLedger>().RequestFillAsync(part, Ct);
            return true;
        });
        await other.SettleFillsAsync();
        Assert.Equal(before, await shop.StateAsync());
        Assert.Equal(1, await other.CountAsync("jobs", $"tenant_id = '{other.TenantId}' AND subject_id = '{part}' AND status = 'Succeeded'"));
        Assert.Equal(0, await other.CountAsync("stock_balances", $"part_id = '{part}'"));

        // This shop's own fill serves its own repair, and never the other shop's with the same SKU.
        await shop.FillAsync(part);
        Assert.Equal(1, (await shop.NeedAsync(work, part)).Reserved);
        Assert.Equal(otherBefore, await other.NeedAsync(otherWork, otherPart));
        await shop.AssertBalancedAsync();
        await other.AssertBalancedAsync();
    }

    /// <summary>
    /// Lets a fill of the part and a request meet at the work order, which both have chosen and neither has locked yet, in the given
    /// order. Returns the request's answer, after every follow-up fill.
    /// </summary>
    private async Task<HttpResponseMessage> MeetAtAsync(
        PartShop shop, Guid work, Guid part, bool fillFirst, Func<Task<HttpResponseMessage>> send)
    {
        await using var holder = await shop.HoldAsync("work_orders", $"id = '{work}'");
        Task? fill = null;
        Task<HttpResponseMessage>? request = null;
        for (var queued = 1; queued <= 2; queued++)
        {
            Task next = (queued == 1) == fillFirst ? fill = shop.FillAsync(part) : request = send();
            await fixture.WaitUntilQueuedAsync(holder.ProcessID, queued, Ct, next);
        }

        await holder.ExecuteAsync("COMMIT", Ct);
        await fill!.WaitAsync(Limit, Ct);
        var response = await request!.WaitAsync(Limit, Ct);
        await shop.SettleFillsAsync();
        return response;
    }
}
