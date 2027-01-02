using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// The gates WorkOrders declares, implemented from the estimates (ADR 0026, section 12). WorkOrders calls them under the work order's
/// own lock. The reads take no lock of their own. <see cref="EndAuthorityAsync"/> changes the approved estimate in the caller's
/// transaction, and the caller saves it with the work order's change.
/// </summary>
internal sealed class RepairAuthority(AppDbContext db, ITenantContext tenant, PartReservations reservations, TimeProvider time)
    : IRepairAuthority
{
    /// <summary>The withdrawal reason an unrepaired return records (ADR 0026, section 6).</summary>
    internal const string ReturnedUnrepairedReason = "ReturnedUnrepaired";

    public Task<bool> HasOpenEstimateAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.Estimates.AsNoTracking().AnyAsync(
            e => e.TenantId == tenantId && e.WorkOrderId == workOrderId
                && (e.Status == EstimateStatus.Draft || e.Status == EstimateStatus.Confirmed),
            cancellationToken);
    }

    public Task<bool> HasAuthorityAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.Estimates.AsNoTracking().AnyAsync(
            e => e.TenantId == tenantId && e.WorkOrderId == workOrderId && e.Status == EstimateStatus.Approved,
            cancellationToken);
    }

    public Task<bool> HasShortfallAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.EstimatePartDemands.AsNoTracking().AnyAsync(
            d => d.TenantId == tenantId && d.WorkOrderId == workOrderId && d.ReleasedAt == null
                && d.ApprovedTotal > d.ReservedTotal + d.ConsumedTotal + d.WaivedTotal,
            cancellationToken);
    }

    public async Task<EndedEstimate?> EndAuthorityAsync(
        Guid workOrderId, AuthorityEnd reason, Guid actorUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var approved = await db.Estimates.SingleOrDefaultAsync(
            e => e.TenantId == tenantId && e.WorkOrderId == workOrderId && e.Status == EstimateStatus.Approved,
            cancellationToken);
        if (approved is null)
        {
            return null;
        }

        var now = time.GetUtcNow();

        // Ending the authority ends the approved estimate's reservations too (ADR 0027, F3). The work order's lock is held.
        await reservations.ReleaseAllAsync(workOrderId, actorUserId, now, cancellationToken);
        if (reason == AuthorityEnd.ReturnedUnrepaired)
        {
            approved.Withdraw(ReturnedUnrepairedReason, now);
        }
        else
        {
            approved.Complete(now);
        }

        // An approved estimate always has its terms: it was confirmed with them (ADR 0026, section 13).
        return new EndedEstimate(
            approved.Number,
            approved.Version,
            approved.Currency ?? throw new InvalidOperationException("An approved estimate has a currency."),
            approved.PayableMax ?? throw new InvalidOperationException("An approved estimate has a price limit."));
    }
}
