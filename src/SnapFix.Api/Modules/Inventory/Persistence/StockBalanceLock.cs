using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Inventory.Domain;

namespace SnapFix.Api.Modules.Inventory.Persistence;

/// <summary>
/// The one way to lock a part's stock. It creates the balance row if it is missing, then locks it until the transaction ends. The
/// insert is a no-op for a part that has one, so two first changes cannot both fail. Every change to a balance, here or in Estimates
/// through <see cref="Contracts.IStockLedger"/>, takes the exclusive lock first.
/// </summary>
internal static class StockBalanceLock
{
    /// <summary>Locks the balance FOR UPDATE, to change it or to archive the part.</summary>
    public static async Task<StockBalance> LockAsync(AppDbContext db, Guid tenantId, Guid partId, CancellationToken cancellationToken)
    {
        await EnsureAsync(db, tenantId, partId, cancellationToken);
        return await db.StockBalances
            .FromSql($"SELECT * FROM stock_balances WHERE tenant_id = {tenantId} AND part_id = {partId} FOR UPDATE")
            .SingleAsync(cancellationToken);
    }

    /// <summary>
    /// Locks the balance FOR SHARE, so that the part cannot be archived before the transaction ends (ADR 0027, F7). A transaction that
    /// will change the balance takes <see cref="LockAsync"/> at once instead: two that upgraded would wait for each other.
    /// </summary>
    public static async Task ShareAsync(AppDbContext db, Guid tenantId, Guid partId, CancellationToken cancellationToken)
    {
        await EnsureAsync(db, tenantId, partId, cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM stock_balances WHERE tenant_id = {tenantId} AND part_id = {partId} FOR SHARE", cancellationToken);
    }

    private static Task<int> EnsureAsync(AppDbContext db, Guid tenantId, Guid partId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync(
            $"INSERT INTO stock_balances (tenant_id, part_id, on_hand, reserved, value, version) VALUES ({tenantId}, {partId}, 0, 0, 0, 1) ON CONFLICT DO NOTHING",
            cancellationToken);
}
