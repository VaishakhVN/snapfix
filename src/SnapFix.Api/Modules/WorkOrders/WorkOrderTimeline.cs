using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Modules.WorkOrders;

/// <summary>
/// The work order's lock and timeline, for the Estimates module (ADR 0026, section 15). It runs in the request's transaction,
/// and the caller saves. Every estimate change takes the work order's row first, then its estimate rows (ADR 0026, section 10).
/// </summary>
internal sealed class WorkOrderTimeline(AppDbContext db, ITenantContext tenant, TimeProvider time) : IWorkOrderTimeline
{
    public async Task<LockedWorkOrder?> LockAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM work_orders WHERE tenant_id = {tenantId} AND id = {workOrderId} FOR UPDATE", cancellationToken);
        var work = await db.Set<WorkOrder>()
            .SingleOrDefaultAsync(w => w.TenantId == tenantId && w.Id == workOrderId, cancellationToken);
        return work is null
            ? null
            : new LockedWorkOrder(
                work.Id,
                work.Version,
                AcceptsEstimateChanges(work.Status),
                work.TechnicianUserId,
                AcceptsPartUse: work.Status == WorkOrderStatus.InRepair,
                AwaitsParts: work.Status is not (WorkOrderStatus.Collected or WorkOrderStatus.Closed));
    }

    public Task<bool> ExistsAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.Set<WorkOrder>().AsNoTracking()
            .AnyAsync(w => w.TenantId == tenantId && w.Id == workOrderId, cancellationToken);
    }

    public Task<long?> ReadVersionAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.Set<WorkOrder>().AsNoTracking()
            .Where(w => w.TenantId == tenantId && w.Id == workOrderId)
            .Select(w => (long?)w.Version)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task RecordEstimateAsync(
        Guid workOrderId, EstimateTimelineEntry entry, Guid actorUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var work = await db.Set<WorkOrder>()
            .SingleAsync(w => w.TenantId == tenantId && w.Id == workOrderId, cancellationToken);
        var kind = entry.Kind switch
        {
            EstimateTimelineKind.Drafted => WorkOrderEventKind.EstimateDrafted,
            EstimateTimelineKind.Changed => WorkOrderEventKind.EstimateChanged,
            EstimateTimelineKind.Discarded => WorkOrderEventKind.EstimateDiscarded,
            EstimateTimelineKind.Confirmed => WorkOrderEventKind.EstimateConfirmed,
            EstimateTimelineKind.Withdrawn => WorkOrderEventKind.EstimateWithdrawn,
            EstimateTimelineKind.Approved => WorkOrderEventKind.EstimateApproved,
            EstimateTimelineKind.Declined => WorkOrderEventKind.EstimateDeclined,
            EstimateTimelineKind.ApprovalSent => WorkOrderEventKind.ApprovalSent,
            EstimateTimelineKind.ApprovalClosed => WorkOrderEventKind.ApprovalClosed,
            _ => throw new ArgumentOutOfRangeException(nameof(entry), entry.Kind, "An unknown estimate timeline kind."),
        };
        var change = work.RecordEstimateChange(
            kind, entry.EstimateNumber, entry.EstimateVersion, entry.Currency, entry.PayableMax, entry.SupersededNumber,
            actorUserId, time.GetUtcNow(), entry.CounterDeviceUserId, entry.ClosedReason);
        db.Add(change.Event);
    }

    public async Task RecordPartAsync(
        Guid workOrderId, PartTimelineKind kind, Guid movementId, Guid actorUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var work = await db.Set<WorkOrder>()
            .SingleAsync(w => w.TenantId == tenantId && w.Id == workOrderId, cancellationToken);
        var eventKind = kind switch
        {
            PartTimelineKind.Used => WorkOrderEventKind.PartsUsed,
            PartTimelineKind.Returned => WorkOrderEventKind.PartsReturned,
            PartTimelineKind.ShortfallWaived => WorkOrderEventKind.ShortfallWaived,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "An unknown part timeline kind."),
        };
        db.Add(work.RecordPartChange(eventKind, movementId, actorUserId, time.GetUtcNow()).Event);
    }

    public async Task<IReadOnlySet<Guid>> ReadAwaitingPartsAsync(
        IReadOnlyCollection<Guid> workOrderIds, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var waiting = await db.Set<WorkOrder>().AsNoTracking()
            .Where(w => w.TenantId == tenantId && workOrderIds.Contains(w.Id)
                && w.Status != WorkOrderStatus.Collected && w.Status != WorkOrderStatus.Closed)
            .Select(w => w.Id)
            .ToListAsync(cancellationToken);
        return waiting.ToHashSet();
    }

    /// <summary>Drafting, editing, confirming and withdrawing are open while the work is being diagnosed or repaired (ADR 0026, sections 6 and 9).</summary>
    private static bool AcceptsEstimateChanges(WorkOrderStatus status) =>
        status is WorkOrderStatus.Diagnosing or WorkOrderStatus.InRepair;
}
