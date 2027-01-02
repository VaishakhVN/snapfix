using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Inventory.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// What work orders need of parts, for Inventory's reconciliation (ADR 0027, R9 and F1). It gives the stored figures next to what the
/// estimate's own lines list, and leaves the comparing to the caller.
/// </summary>
internal sealed class PartDemands(AppDbContext db, ITenantContext tenant) : IPartDemands
{
    public async Task<IReadOnlyList<PartDemandRecord>> ReadAllAsync(CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var demands = await db.EstimatePartDemands.AsNoTracking()
            .Where(d => d.TenantId == tenantId)
            .ToListAsync(cancellationToken);
        var listed = (await db.EstimateLines.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.PartId != null)
            .GroupBy(l => new { l.EstimateId, l.PartId })
            .Select(g => new { g.Key.EstimateId, g.Key.PartId, Quantity = g.Sum(l => l.Quantity) })
            .ToListAsync(cancellationToken))
            .ToDictionary(l => (l.EstimateId, l.PartId!.Value), l => l.Quantity);
        return [.. demands.Select(d => new PartDemandRecord(
            d.WorkOrderId, d.PartId, d.EstimateId, d.IsOpen, d.ApprovedTotal, listed.GetValueOrDefault((d.EstimateId, d.PartId)),
            d.ReservedTotal, d.ConsumedTotal, d.WaivedTotal))];
    }
}
