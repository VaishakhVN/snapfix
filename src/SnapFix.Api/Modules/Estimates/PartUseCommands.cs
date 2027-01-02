using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>How a change to a work order's parts ended (ADR 0027). Every refusal writes nothing.</summary>
internal enum PartUseOutcome
{
    Changed,

    /// <summary>No such work order, or no such use on it.</summary>
    NotFound,

    /// <summary>Parts are used by the assigned technician or an owner (decision 9).</summary>
    NotTheTechnician,

    /// <summary>The work order's version is not the one the caller saw, which a repeated request's never is.</summary>
    StaleWorkOrder,

    /// <summary>Parts are used only while the work is InRepair (decision 6).</summary>
    NotInRepair,

    /// <summary>The device was collected, so its repair waits for nothing that could be waived.</summary>
    DeviceCollected,

    /// <summary>The part is not on the approved estimate (decision 6).</summary>
    PartNotApproved,

    /// <summary>More would be used than the customer approved (decision 6, R5).</summary>
    ExceedsApproval,

    /// <summary>The units are approved, but not reserved: nothing unreserved is ever used (decision 6 and D16).</summary>
    NotReserved,

    /// <summary>More would come back than is still out from that use (R10 and F14).</summary>
    ExceedsUse,

    /// <summary>More would be waived than is missing (D16).</summary>
    ExceedsShortfall,
}

/// <param name="Outcome">How the change ended.</param>
/// <param name="CurrentVersion">For a stale request: the work order's version now.</param>
internal sealed record PartUseResult(PartUseOutcome Outcome, long? CurrentVersion = null);

/// <summary>
/// Using approved parts on a repair, putting them back, and waiving what is missing (ADR 0027, decisions 6, 7 and D16). Each runs in its
/// request's transaction, which the tenant filter rolls back on a refusal.
/// </summary>
/// <remarks>
/// The lock order is the work order, the approved estimate (shared, for a use) and then the part (R7). Whatever changes a work order's
/// part demands takes the work order's lock first, so a demand read under that lock stays as it was read. A return takes it too, though
/// R7 would let it lock the part alone: the repair gate then cannot read the demand while a return changes it, and the return can be put
/// on the timeline. Each change names the version the person saw and advances it, so the same request sent twice counts once.
/// </remarks>
internal sealed class PartUseCommands(
    AppDbContext db, ITenantContext tenant, IWorkOrderTimeline timeline, IStockLedger stock, IWorkOrderParts history)
{
    /// <summary>
    /// Uses units of a part that are reserved for the work order. They are bounded by what the customer approved for the part on the
    /// whole work order, whatever estimate or line they were first used under (R5).
    /// </summary>
    public async Task<PartUseResult> UseAsync(
        Guid workOrderId, long expectedVersion, Guid partId, int quantity, Guid actorUserId, bool actorIsOwner,
        CancellationToken cancellationToken)
    {
        var work = await timeline.LockAsync(workOrderId, cancellationToken);
        if (work is null)
        {
            return new PartUseResult(PartUseOutcome.NotFound);
        }

        if (!actorIsOwner && work.TechnicianUserId != actorUserId)
        {
            return new PartUseResult(PartUseOutcome.NotTheTechnician);
        }

        if (work.Version != expectedVersion)
        {
            return Stale(work);
        }

        if (!work.AcceptsPartUse)
        {
            return new PartUseResult(PartUseOutcome.NotInRepair);
        }

        // The approval the use relies on is locked shared, so it cannot end before the use is recorded.
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM estimates WHERE tenant_id = {tenantId} AND work_order_id = {workOrderId} AND status = 'Approved' FOR SHARE",
            cancellationToken);
        var demand = await FindOpenAsync(workOrderId, partId, cancellationToken);
        if (demand is null || !await IsApprovedAsync(demand.EstimateId, cancellationToken))
        {
            return new PartUseResult(PartUseOutcome.PartNotApproved);
        }

        // Written so that no quantity, however large, can overflow its way past the limit.
        if (quantity > demand.ApprovedTotal - demand.ConsumedTotal)
        {
            return new PartUseResult(PartUseOutcome.ExceedsApproval);
        }

        if (quantity > demand.ReservedTotal)
        {
            return new PartUseResult(PartUseOutcome.NotReserved);
        }

        foreach (var (lineId, units) in await AttributeAsync(demand, quantity, cancellationToken))
        {
            var movementId = await stock.ConsumeAsync(
                partId, units, workOrderId, demand.EstimateId, lineId, actorUserId, cancellationToken);
            await timeline.RecordPartAsync(workOrderId, PartTimelineKind.Used, movementId, actorUserId, cancellationToken);
        }

        demand.Consume(quantity);
        await db.SaveChangesAsync(cancellationToken);
        return new PartUseResult(PartUseOutcome.Changed);
    }

    /// <summary>
    /// Puts units of one use back into stock, at the cost they left with. Owners only, enforced by the route. It is allowed in every
    /// status, also once the work order closed, because the part itself has come back (R7).
    /// </summary>
    public async Task<PartUseResult> ReturnAsync(
        Guid workOrderId, Guid consumptionId, long expectedVersion, int quantity, string reason, Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var work = await timeline.LockAsync(workOrderId, cancellationToken);
        if (work is null)
        {
            return new PartUseResult(PartUseOutcome.NotFound);
        }

        var use = (await history.ReadMovementsAsync(workOrderId, cancellationToken))
            .SingleOrDefault(m => m.Id == consumptionId && m.Kind == PartMovementKind.Used);
        if (use is null)
        {
            return new PartUseResult(PartUseOutcome.NotFound);
        }

        if (work.Version != expectedVersion)
        {
            return Stale(work);
        }

        if (await stock.ReturnAsync(consumptionId, quantity, reason, actorUserId, cancellationToken) is not { } movementId)
        {
            return new PartUseResult(PartUseOutcome.ExceedsUse);
        }

        var tenantId = tenant.TenantId;
        var demand = await db.EstimatePartDemands.SingleAsync(
            d => d.TenantId == tenantId && d.WorkOrderId == workOrderId && d.PartId == use.PartId, cancellationToken);
        demand.TakeBack(quantity);
        await timeline.RecordPartAsync(workOrderId, PartTimelineKind.Returned, movementId, actorUserId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        // The units are back on the shelf and may cover a shortfall (F2), this work order's own among them.
        await stock.RequestFillAsync(use.PartId, cancellationToken);
        return new PartUseResult(PartUseOutcome.Changed);
    }

    /// <summary>
    /// Waives units of a shortfall, so that the repair does not wait for them (D16). Owners only, enforced by the route. It adds no
    /// stock and nothing can be used against it: a use still needs reserved units, within what the customer approved.
    /// </summary>
    public async Task<PartUseResult> WaiveAsync(
        Guid workOrderId, long expectedVersion, Guid partId, int quantity, string reason, Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var work = await timeline.LockAsync(workOrderId, cancellationToken);
        if (work is null)
        {
            return new PartUseResult(PartUseOutcome.NotFound);
        }

        if (work.Version != expectedVersion)
        {
            return Stale(work);
        }

        if (!work.AwaitsParts)
        {
            return new PartUseResult(PartUseOutcome.DeviceCollected);
        }

        var demand = await FindOpenAsync(workOrderId, partId, cancellationToken);
        if (demand is null)
        {
            return new PartUseResult(PartUseOutcome.PartNotApproved);
        }

        if (quantity > demand.Shortfall)
        {
            return new PartUseResult(PartUseOutcome.ExceedsShortfall);
        }

        var movementId = await stock.RecordWaiverAsync(
            partId, quantity, workOrderId, demand.EstimateId, reason, actorUserId, cancellationToken);
        demand.Waive(quantity);
        await timeline.RecordPartAsync(workOrderId, PartTimelineKind.ShortfallWaived, movementId, actorUserId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new PartUseResult(PartUseOutcome.Changed);
    }

    private static PartUseResult Stale(LockedWorkOrder work) => new(PartUseOutcome.StaleWorkOrder, work.Version);

    private Task<EstimatePartDemand?> FindOpenAsync(Guid workOrderId, Guid partId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.EstimatePartDemands.SingleOrDefaultAsync(
            d => d.TenantId == tenantId && d.WorkOrderId == workOrderId && d.PartId == partId && d.ReleasedAt == null, cancellationToken);
    }

    private Task<bool> IsApprovedAsync(Guid estimateId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.Estimates.AsNoTracking().AnyAsync(
            e => e.TenantId == tenantId && e.Id == estimateId && e.Status == EstimateStatus.Approved, cancellationToken);
    }

    /// <summary>The approved estimate's lines that the units belong to (see <see cref="PartLines"/>).</summary>
    private async Task<IReadOnlyList<(Guid LineId, int Quantity)>> AttributeAsync(
        EstimatePartDemand demand, int quantity, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var lines = await db.EstimateLines.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.EstimateId == demand.EstimateId && l.PartId == demand.PartId)
            .OrderBy(l => l.Position)
            .Select(l => new { l.Id, l.Quantity })
            .ToListAsync(cancellationToken);
        var used = (await history.ReadMovementsAsync(demand.WorkOrderId, cancellationToken))
            .Where(m => m.EstimateId == demand.EstimateId && m.PartId == demand.PartId && m.EstimateLineId is not null)
            .GroupBy(m => m.EstimateLineId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(m => m.Kind == PartMovementKind.Used ? m.Quantity : -m.Quantity));
        var uses = lines.Select(l => new PartLineUse(l.Id, l.Quantity, used.GetValueOrDefault(l.Id))).ToList();
        return PartLines.Attribute(uses, demand.ConsumedTotal - uses.Sum(l => l.Used), quantity);
    }
}
