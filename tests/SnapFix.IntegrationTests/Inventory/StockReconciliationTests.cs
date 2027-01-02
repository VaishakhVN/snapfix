using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// The reconciliation compares each stored figure with the movements and the estimate lines that explain it (ADR 0027, R9, F1 and F10).
/// The other part tests rely on its silence, so this one shows that it speaks.
/// </summary>
public sealed class StockReconciliationTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Each_figure_that_its_movements_do_not_explain_is_reported_and_none_is_repaired()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("REC-2", (5, 2m));
        var work = await shop.ApprovedAsync((part, 6));
        await shop.WaivedAsync(work, part, 1);
        await shop.MovedAsync(work, "InRepair");
        await shop.UsedAsync(work, part, 1);
        await shop.AssertBalancedAsync();

        // One figure at a time is changed past the commands, and put back afterwards.
        foreach (var (table, column, right, wrong, problem) in new[]
        {
            ("stock_balances", "on_hand", "4", "5", "on hand is 5; the ledger says 4"),
            ("stock_balances", "reserved", "4", "3", "reserved is 3; the ledger says 4"),
            ("stock_balances", "value", "8", "8.0001", "value is 8.0001; the ledger says 8.0000"),
            ("estimate_part_demands", "reserved_total", "4", "3", "reserved for the work order is 3; the ledger says 4"),
            ("estimate_part_demands", "consumed_total", "1", "0", "used on the work order is 0; the ledger says 1"),
            ("estimate_part_demands", "waived_total", "1", "0", "waived for the work order is 0; the ledger says 1"),
            ("estimate_part_demands", "approved_total", "6", "7", "approved for the work order is 7; the estimate's lines say 6"),
        })
        {
            await shop.Shop.SqlAsync($"UPDATE {table} SET {column} = {wrong}");
            var before = await shop.StateAsync();

            var report = await shop.ReconcileAsync();

            Assert.False(report.Balanced);
            var finding = Assert.Single(report.Findings);
            Assert.Equal((part, "REC-2", problem), (finding.PartId, finding.Sku, finding.Problem));
            Assert.Equal(table == "stock_balances" ? null : work, finding.WorkOrderId);
            Assert.Equal(before, await shop.StateAsync());
            await shop.Shop.SqlAsync($"UPDATE {table} SET {column} = {right}");
        }

        await shop.AssertBalancedAsync();

        // Movements without their balance are reported too: a missing row counts as zero.
        await shop.Shop.SqlAsync("DELETE FROM stock_balances");
        Assert.Equal(
            ["on hand is 0; the ledger says 4", "reserved is 0; the ledger says 4", "value is 0; the ledger says 8.0000"],
            (await shop.ReconcileAsync()).Findings.Select(f => f.Problem));
    }
}
