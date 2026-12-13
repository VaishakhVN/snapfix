using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// The gates WorkOrders declares, implemented from the estimates (ADR 0026, section 12). A read only: WorkOrders calls it under the
/// work order's own lock, and the estimate rows it reads are stable under that lock.
/// </summary>
internal sealed class RepairAuthority(AppDbContext db, ITenantContext tenant) : IRepairAuthority
{
    public Task<bool> HasOpenEstimateAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.Estimates.AsNoTracking().AnyAsync(
            e => e.TenantId == tenantId && e.WorkOrderId == workOrderId
                && (e.Status == EstimateStatus.Draft || e.Status == EstimateStatus.Confirmed),
            cancellationToken);
    }
}
