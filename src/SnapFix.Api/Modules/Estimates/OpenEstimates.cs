using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>The work orders with an open estimate, for the work order list's waiting filter (ADR 0026, section 6).</summary>
internal sealed class OpenEstimates(AppDbContext db, ITenantContext tenant) : IOpenEstimates
{
    public async Task<IReadOnlyList<Guid>> ReadWorkOrderIdsAsync(CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return await db.Estimates.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.Status == EstimateStatus.Confirmed)
            .Select(e => e.WorkOrderId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }
}
