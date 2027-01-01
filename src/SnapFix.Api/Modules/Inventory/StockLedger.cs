using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Inventory.Domain;
using SnapFix.Api.Modules.Inventory.Persistence;

namespace SnapFix.Api.Modules.Inventory;

/// <summary>
/// Stock as Estimates uses it (ADR 0027, decisions 4 and 5, R1 to R3). A reservation never exceeds what is available, and the database
/// refuses a reservation above the stock on hand. Callers do the locking order; see <see cref="IStockLedger"/>.
/// </summary>
internal sealed class StockLedger(AppDbContext db, ITenantContext tenant, TimeProvider time, JobEnqueuer jobs) : IStockLedger
{
    public async Task<PartInfo?> FindPartAsync(Guid partId, CancellationToken cancellationToken)
    {
        var part = await db.Parts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == partId, cancellationToken);
        return part is null ? null : new PartInfo(part.Id, part.Name, part.Sku, part.IsArchived);
    }

    public async Task<PartStock?> LockPartAsync(Guid partId, CancellationToken cancellationToken)
    {
        if (!await db.Parts.AnyAsync(p => p.Id == partId, cancellationToken))
        {
            return null;
        }

        // The balance is locked before the archived flag is read, so an archive that holds the lock finishes first (ADR 0027, R8).
        var balance = await StockBalanceLock.LockAsync(db, tenant.TenantId, partId, cancellationToken);
        var part = await db.Parts.AsNoTracking().SingleAsync(p => p.Id == partId, cancellationToken);
        return new PartStock(partId, part.Sku, part.IsArchived, balance.OnHand, balance.Reserved);
    }

    public async Task<int> ReserveAsync(
        Guid partId, int requested, Guid workOrderId, Guid estimateId, Guid? actorUserId, CancellationToken cancellationToken)
    {
        if (requested < 1)
        {
            return 0;
        }

        var balance = await StockBalanceLock.LockAsync(db, tenant.TenantId, partId, cancellationToken);
        var reserved = balance.Reserve(requested);
        if (reserved > 0)
        {
            db.StockMovements.Add(StockMovement.Reserved(balance, partId, reserved, workOrderId, estimateId, actorUserId, time.GetUtcNow()));
        }

        return reserved;
    }

    public async Task ReleaseAsync(
        Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid? actorUserId, CancellationToken cancellationToken)
    {
        if (quantity < 1)
        {
            return;
        }

        var balance = await StockBalanceLock.LockAsync(db, tenant.TenantId, partId, cancellationToken);
        balance.Release(quantity);
        db.StockMovements.Add(StockMovement.Released(balance, partId, quantity, workOrderId, estimateId, actorUserId, time.GetUtcNow()));
    }

    public Task RequestFillAsync(Guid partId, CancellationToken cancellationToken) =>
        jobs.EnqueueAsync(StockFill.Kind, partId, orderingKey: null, delay: TimeSpan.Zero, cancellationToken);
}
