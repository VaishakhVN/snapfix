using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Inventory.Domain;
using SnapFix.Api.Modules.Inventory.Persistence;

namespace SnapFix.Api.Modules.Inventory;

/// <summary>
/// Stock as Estimates uses it (ADR 0027, decisions 4 to 7, R1 to R3). A reservation never exceeds what is available, only reserved
/// units are used, and a return never exceeds what its consumption still has out; the database refuses a reservation above the stock on
/// hand. Callers do the locking order; see <see cref="IStockLedger"/>.
/// </summary>
internal sealed class StockLedger(AppDbContext db, ITenantContext tenant, TimeProvider time, JobEnqueuer jobs) : IStockLedger
{
    public async Task<IReadOnlyDictionary<Guid, PartInfo>> ReadPartsSharedAsync(
        IReadOnlyCollection<Guid> partIds, CancellationToken cancellationToken)
    {
        var known = await db.Parts.AsNoTracking().Where(p => partIds.Contains(p.Id)).Select(p => p.Id).ToListAsync(cancellationToken);
        foreach (var partId in PartOrder.Sort(known))
        {
            await StockBalanceLock.ShareAsync(db, tenant.TenantId, partId, cancellationToken);
        }

        // Read after the locks, so an archive that held one has finished and is seen.
        return await db.Parts.AsNoTracking()
            .Where(p => known.Contains(p.Id))
            .Select(p => new PartInfo(p.Id, p.Name, p.Sku, p.ArchivedAt != null))
            .ToDictionaryAsync(p => p.PartId, cancellationToken);
    }

    public async Task<PartStock?> LockPartAsync(Guid partId, CancellationToken cancellationToken)
    {
        if (!await db.Parts.AnyAsync(p => p.Id == partId, cancellationToken))
        {
            return null;
        }

        // The balance is locked before the archived flag is read, so an archive that holds the lock finishes first (ADR 0027, R8).
        var balance = await LockAsync(partId, cancellationToken);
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

        var balance = await LockAsync(partId, cancellationToken);
        var reserved = balance.Reserve(requested);
        if (reserved > 0)
        {
            db.StockMovements.Add(StockMovement.Reserved(balance, partId, reserved, workOrderId, estimateId, actorUserId, time.GetUtcNow()));
        }

        return reserved;
    }

    public async Task ReleaseAsync(
        Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid actorUserId, CancellationToken cancellationToken)
    {
        if (quantity < 1)
        {
            return;
        }

        var balance = await LockAsync(partId, cancellationToken);
        balance.Release(quantity);
        db.StockMovements.Add(StockMovement.Released(balance, partId, quantity, workOrderId, estimateId, actorUserId, time.GetUtcNow()));
    }

    public async Task<Guid> ConsumeAsync(
        Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid estimateLineId, Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var balance = await LockAsync(partId, cancellationToken);
        var movement = StockMovement.Consumed(
            balance, partId, quantity, workOrderId, estimateId, estimateLineId, actorUserId, time.GetUtcNow());
        db.StockMovements.Add(movement);
        return movement.Id;
    }

    public async Task<Guid?> ReturnAsync(
        Guid consumptionId, int quantity, string reason, Guid actorUserId, CancellationToken cancellationToken)
    {
        var consumption = await db.StockMovements.AsNoTracking()
            .SingleAsync(m => m.Id == consumptionId && m.Kind == StockMovementKind.Consume, cancellationToken);

        // The part's lock is taken before the earlier returns are read, so two returns of one consumption are added up one after the
        // other (ADR 0027, F14).
        var balance = await LockAsync(consumption.PartId, cancellationToken);
        var earlier = await db.StockMovements.AsNoTracking()
            .Where(m => m.ConsumptionId == consumptionId && m.Kind == StockMovementKind.Return)
            .Select(m => new { m.Quantity, m.ValueDelta })
            .ToListAsync(cancellationToken);
        var outstanding = consumption.Quantity - earlier.Sum(m => m.Quantity);
        if (quantity > outstanding)
        {
            return null;
        }

        var outstandingValue = -consumption.ValueDelta - earlier.Sum(m => m.ValueDelta);
        var movement = StockMovement.Returned(
            balance, consumption, outstanding, outstandingValue, quantity, reason, actorUserId, time.GetUtcNow());
        db.StockMovements.Add(movement);
        return movement.Id;
    }

    public async Task<Guid> RecordWaiverAsync(
        Guid partId, int quantity, Guid workOrderId, Guid estimateId, string reason, Guid actorUserId, CancellationToken cancellationToken)
    {
        var balance = await LockAsync(partId, cancellationToken);
        var movement = StockMovement.Waived(balance, partId, quantity, reason, workOrderId, estimateId, actorUserId, time.GetUtcNow());
        db.StockMovements.Add(movement);
        return movement.Id;
    }

    public Task RequestFillAsync(Guid partId, CancellationToken cancellationToken) =>
        jobs.EnqueueAsync(StockFill.Kind, partId, orderingKey: null, delay: TimeSpan.Zero, cancellationToken);

    private Task<StockBalance> LockAsync(Guid partId, CancellationToken cancellationToken) =>
        StockBalanceLock.LockAsync(db, tenant.TenantId, partId, cancellationToken);
}

/// <summary>What happened to parts on a work order, without any cost (see <see cref="WorkOrderPartMovement"/>).</summary>
internal sealed class WorkOrderParts(AppDbContext db) : IWorkOrderParts
{
    public async Task<IReadOnlyList<WorkOrderPartMovement>> ReadMovementsAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var rows = await (from m in db.StockMovements.AsNoTracking()
                          join p in db.Parts.AsNoTracking() on m.PartId equals p.Id
                          where m.WorkOrderId == workOrderId
                              && (m.Kind == StockMovementKind.Consume || m.Kind == StockMovementKind.Return || m.Kind == StockMovementKind.Waive)
                          orderby m.OccurredAt, m.Id
                          select new { Movement = m, p.Sku, p.Name })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new WorkOrderPartMovement(
            r.Movement.Id,
            r.Movement.Kind switch
            {
                StockMovementKind.Consume => PartMovementKind.Used,
                StockMovementKind.Return => PartMovementKind.Returned,
                _ => PartMovementKind.Waived,
            },
            r.Movement.PartId,
            r.Sku,
            r.Name,
            r.Movement.Quantity,
            r.Movement.EstimateId!.Value,
            r.Movement.EstimateLineId,
            r.Movement.ConsumptionId,
            r.Movement.Reason,
            r.Movement.ActorUserId!.Value,
            r.Movement.OccurredAt))];
    }

    public async Task<IReadOnlyDictionary<Guid, PartInfo>> ReadPartsAsync(
        IReadOnlyCollection<Guid> partIds, CancellationToken cancellationToken) =>
        await db.Parts.AsNoTracking()
            .Where(p => partIds.Contains(p.Id))
            .Select(p => new PartInfo(p.Id, p.Name, p.Sku, p.ArchivedAt != null))
            .ToDictionaryAsync(p => p.PartId, cancellationToken);
}
