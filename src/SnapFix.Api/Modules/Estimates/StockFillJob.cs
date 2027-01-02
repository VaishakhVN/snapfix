using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// Reserves stock for the oldest open shortfall of one part (ADR 0027, D14). Whatever frees or adds stock adds this job in its own
/// transaction, so the fill is as durable as the stock.
/// </summary>
/// <remarks>
/// All of it runs in the job's completion: the reservation, its movement and the job's own success commit together or not at all. A
/// crash, a lost lease or an error leaves nothing behind, and a rerun starts again from what is stored. The lock order is the work
/// order, then the part (R7). The candidate is first read without a lock, so it is read again under both.
/// </remarks>
internal sealed class StockFillJob(AppDbContext db, ITenantContext tenant, IWorkOrderTimeline timeline, IStockLedger stock) : IJobHandler
{
    public Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken) =>
        Task.FromResult<JobCompletion>(ct => FillAsync(job.SubjectId, ct));

    /// <summary>
    /// Nothing to record: the shortfall is still stored, and it still blocks its repair. The owner sees the dead job and may retry it,
    /// which is safe because a fill may always be repeated (ADR 0027, C2). The next receipt, count, return or release of the part also asks
    /// for a new fill.
    /// </summary>
    public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
        Task.FromResult<JobCompletion>(_ => Task.CompletedTask);

    private async Task FillAsync(Guid partId, CancellationToken cancellationToken)
    {
        if (await FindOldestShortfallAsync(partId, cancellationToken) is not { } candidate)
        {
            return;
        }

        var work = await timeline.LockAsync(candidate.WorkOrderId, cancellationToken);
        var part = await stock.LockPartAsync(partId, cancellationToken);

        // An archived part takes no new reservation, so its shortfalls wait until it is unarchived (ADR 0027, R8).
        if (part is null || part.Archived || part.Available == 0)
        {
            return;
        }

        // The shortfall may have been filled, waived or released, or the device collected, while this waited for the locks.
        var tenantId = tenant.TenantId;
        var demand = await db.EstimatePartDemands.SingleAsync(d => d.TenantId == tenantId && d.Id == candidate.DemandId, cancellationToken);
        var reserved = work is { AwaitsParts: true }
            ? await stock.ReserveAsync(
                partId, demand.Shortfall, demand.WorkOrderId, demand.EstimateId, actorUserId: null, cancellationToken)
            : 0;
        if (reserved > 0)
        {
            demand.Reserve(reserved);
            await db.SaveChangesAsync(cancellationToken);
        }

        // One run fills one shortfall, because no work order may be locked after a part. While stock is left, another run looks for the
        // next one, also when this candidate no longer needed anything. Each run either reserves stock or lost its candidate to a
        // change that the next one will see, so the runs end.
        if (part.Available > reserved)
        {
            await stock.RequestFillAsync(partId, cancellationToken);
        }
    }

    /// <summary>
    /// The part's oldest open shortfall, by approval time and then ID (ADR 0027, R2), of a work order that still waits for parts. It
    /// reads without a lock.
    /// </summary>
    private async Task<(Guid DemandId, Guid WorkOrderId)?> FindOldestShortfallAsync(Guid partId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var shortfalls = await db.EstimatePartDemands.AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.PartId == partId && d.ReleasedAt == null
                && d.ApprovedTotal > d.ReservedTotal + d.ConsumedTotal + d.WaivedTotal)
            .OrderBy(d => d.ApprovedAt).ThenBy(d => d.Id)
            .Select(d => new { d.Id, d.WorkOrderId })
            .ToListAsync(cancellationToken);
        if (shortfalls.Count == 0)
        {
            return null;
        }

        var waiting = await timeline.ReadAwaitingPartsAsync([.. shortfalls.Select(s => s.WorkOrderId)], cancellationToken);
        return shortfalls.FirstOrDefault(s => waiting.Contains(s.WorkOrderId)) is { } oldest ? (oldest.Id, oldest.WorkOrderId) : null;
    }
}
