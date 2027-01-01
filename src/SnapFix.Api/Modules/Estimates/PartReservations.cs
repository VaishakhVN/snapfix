using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.Inventory.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// Reserves an approved estimate's parts and gives them back (ADR 0027, R1 to R3, F1 and F2). Callers hold the work order's lock
/// first, then call these in the lock order: parts ascending. A part's stock is changed only through <see cref="IStockLedger"/>.
/// </summary>
internal sealed class PartReservations(AppDbContext db, ITenantContext tenant, IStockLedger stock)
{
    /// <summary>
    /// Whether every part on the lines is stocked and unarchived. Takes each part's lock, so the answer holds until the caller ends its
    /// transaction. Call it before anything is changed: an archived part refuses the approval (ADR 0027, R8).
    /// </summary>
    public async Task<bool> AllPartsAvailableAsync(IReadOnlyList<EstimateLine> lines, CancellationToken cancellationToken)
    {
        foreach (var partId in PartOrder(lines.Where(l => l.PartId is not null).Select(l => l.PartId!.Value)))
        {
            var part = await stock.LockPartAsync(partId, cancellationToken);
            if (part is null || part.Archived)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Reserves each part the approved estimate lists, up to what is available. A shortfall is recorded, not refused: the approval
    /// succeeds and the shortfall is filled later (ADR 0027, decision 5). Caller holds the work order's lock.
    /// </summary>
    public async Task ReserveAsync(
        Guid workOrderId, Guid estimateId, IReadOnlyList<EstimateLine> lines, Guid? actorUserId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var quantities = lines
            .Where(l => l.PartId is not null)
            .GroupBy(l => l.PartId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));

        foreach (var partId in PartOrder(quantities.Keys))
        {
            var quantity = quantities[partId];
            var reserved = await stock.ReserveAsync(partId, quantity, workOrderId, estimateId, actorUserId, cancellationToken);
            db.EstimatePartDemands.Add(EstimatePartDemand.Create(tenant.TenantId, estimateId, workOrderId, partId, quantity, reserved, now));
        }
    }

    /// <summary>
    /// Gives back the reservations of one estimate, and closes its demand rows. Freed stock may cover other shortfalls, so each part
    /// that gave something back gets a fill (ADR 0027, D14). Caller holds the work order's lock.
    /// </summary>
    public async Task ReleaseAsync(Guid estimateId, Guid? actorUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var open = await db.EstimatePartDemands
            .Where(d => d.TenantId == tenantId && d.EstimateId == estimateId && d.ReleasedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var demand in open.OrderBy(d => PartKey(d.PartId), StringComparer.Ordinal))
        {
            var workOrderId = demand.WorkOrderId;
            var released = demand.Release(now);
            if (released > 0)
            {
                await stock.ReleaseAsync(demand.PartId, released, workOrderId, estimateId, actorUserId, cancellationToken);
                await stock.RequestFillAsync(demand.PartId, cancellationToken);
            }
        }
    }

    /// <summary>The parts in the one order every transaction takes them in: PostgreSQL's byte order for uuid values.</summary>
    internal static IEnumerable<Guid> PartOrder(IEnumerable<Guid> partIds) => partIds.OrderBy(PartKey, StringComparer.Ordinal);

    private static string PartKey(Guid partId) => partId.ToString("D");
}
