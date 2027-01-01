using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// Reserves stock for the oldest open shortfall of one part (ADR 0027, D14). It runs after a receipt, an upward count or a release, in
/// a job of the same transaction, so a failed or repeated run changes nothing twice: each run re-reads the shortfall under its locks.
/// </summary>
/// <remarks>
/// The lock order is the work order, then the part, then the demand row (ADR 0027, R7). The first read takes no lock; the locks
/// follow, and the row is read again under them. A run fills one shortfall and requeues only if it reserved something, so a part with
/// no stock ends its fills without looping.
/// </remarks>
internal sealed class StockFillJob(
    AppDbContext db, ITenantContext tenant, TenantUnitOfWork unitOfWork, IWorkOrderTimeline timeline, IStockLedger stock, JobLease lease)
    : IJobHandler
{
    public async Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var partId = job.SubjectId;
        var tenantId = tenant.TenantId;
        await using (var transaction = await unitOfWork.BeginAsync(cancellationToken))
        {
            var candidate = await db.EstimatePartDemands.AsNoTracking()
                .Where(d => d.TenantId == tenantId && d.PartId == partId && d.ReleasedAt == null && d.ApprovedTotal > d.ReservedTotal)
                .OrderBy(d => d.ApprovedAt).ThenBy(d => d.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (candidate is not null)
            {
                await timeline.LockAsync(candidate.WorkOrderId, cancellationToken);
                var part = await stock.LockPartAsync(partId, cancellationToken);
                if (part is not null)
                {
                    var demand = await db.EstimatePartDemands
                        .FromSql($"SELECT * FROM estimate_part_demands WHERE tenant_id = {tenantId} AND id = {candidate.Id} FOR UPDATE")
                        .SingleAsync(cancellationToken);
                    if (demand.Shortfall > 0)
                    {
                        // The ledger reserves no more than is available, so a short part fills what it can.
                        var reserved = await stock.ReserveAsync(
                            partId, demand.Shortfall, demand.WorkOrderId, demand.EstimateId, actorUserId: null, cancellationToken);
                        if (reserved > 0)
                        {
                            demand.Reserve(reserved);
                            await db.SaveChangesAsync(cancellationToken);
                            // The part may still have shortfalls and stock. Another run fills the next one.
                            await stock.RequestFillAsync(partId, cancellationToken);
                        }
                    }
                }
            }

            // Last, so that as little as possible lies between the reads and the commit.
            if (!await lease.IsHeldAsync(cancellationToken))
            {
                throw new InvalidOperationException("The job's lease was lost before the fill was saved.");
            }

            await transaction.CommitAsync(cancellationToken);
        }

        return _ => Task.CompletedTask;
    }

    /// <summary>Nothing to record: a dead fill is retried by hand, and the next receipt or release requests a fresh one.</summary>
    public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
        Task.FromResult<JobCompletion>(_ => Task.CompletedTask);
}
