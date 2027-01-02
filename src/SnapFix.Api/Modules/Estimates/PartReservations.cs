using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.Inventory.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>Why an estimate's parts cannot be approved. Nothing is written on a refusal.</summary>
internal enum PartRefusal
{
    /// <summary>A line names an archived part, which takes no new reservation (ADR 0027, R8).</summary>
    Archived,

    /// <summary>The estimate lists less of a part than the work order has already used (ADR 0027, R4).</summary>
    OmitsConsumed,
}

/// <summary>
/// What an approval will do to the work order's parts: the new quantities, and the records they change. Every part in it is locked.
/// </summary>
internal sealed record ApprovedParts(
    IReadOnlyDictionary<Guid, int> Quantities, IReadOnlyDictionary<Guid, EstimatePartDemand> Demands, PartRefusal? Refusal);

/// <summary>
/// Reserves an approved estimate's parts and gives them back (ADR 0027, R1 to R5, F1 and F3). Callers hold the work order's lock, which
/// every change to its part demands takes first, so a demand read under it cannot change. Parts are then locked in
/// <see cref="PartOrder"/>, and a part's stock is changed only through <see cref="IStockLedger"/>.
/// </summary>
internal sealed class PartReservations(AppDbContext db, ITenantContext tenant, IStockLedger stock)
{
    /// <summary>
    /// Locks every part the approval touches, those of the new estimate and those the work order already has, in one ascending sort (ADR
    /// 0027, F3), and checks the new quantities. Call it before anything is changed: the answer holds until the transaction ends.
    /// </summary>
    public async Task<ApprovedParts> PrepareAsync(
        Guid workOrderId, IReadOnlyList<EstimateLine> lines, CancellationToken cancellationToken)
    {
        var quantities = lines
            .Where(l => l.PartId is not null)
            .GroupBy(l => l.PartId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        var tenantId = tenant.TenantId;
        var demands = await db.EstimatePartDemands
            .Where(d => d.TenantId == tenantId && d.WorkOrderId == workOrderId)
            .ToDictionaryAsync(d => d.PartId, cancellationToken);

        PartRefusal? refusal = null;
        foreach (var partId in PartOrder.Sort(quantities.Keys.Concat(demands.Keys)))
        {
            var part = await stock.LockPartAsync(partId, cancellationToken);
            if (quantities.ContainsKey(partId) && (part is null || part.Archived))
            {
                refusal ??= PartRefusal.Archived;
            }

            if (demands.TryGetValue(partId, out var demand) && quantities.GetValueOrDefault(partId) < demand.ConsumedTotal)
            {
                refusal ??= PartRefusal.OmitsConsumed;
            }
        }

        return new ApprovedParts(quantities, demands, refusal);
    }

    /// <summary>
    /// Gives back what the superseded estimate still had reserved, and reserves what the new one needs and the work order has not used,
    /// up to what is available. A shortfall is recorded, not refused: it is filled later (ADR 0027, decision 5 and R4).
    /// </summary>
    public async Task ApplyAsync(
        ApprovedParts parts, Guid workOrderId, Guid estimateId, Guid actorUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var partId in PartOrder.Sort(parts.Quantities.Keys.Concat(parts.Demands.Keys)))
        {
            var demand = parts.Demands.GetValueOrDefault(partId);
            var released = demand is { IsOpen: true } ? await ReleaseAsync(demand, actorUserId, now, cancellationToken) : 0;
            var reserved = 0;
            if (parts.Quantities.TryGetValue(partId, out var quantity))
            {
                if (demand is null)
                {
                    demand = EstimatePartDemand.Create(tenant.TenantId, estimateId, workOrderId, partId, quantity, now);
                    db.EstimatePartDemands.Add(demand);
                }
                else
                {
                    demand.Revise(estimateId, quantity, now);
                }

                reserved = await stock.ReserveAsync(partId, demand.Shortfall, workOrderId, estimateId, actorUserId, cancellationToken);
                if (reserved > 0)
                {
                    demand.Reserve(reserved);
                }
            }

            // Only what this work order no longer holds is free for others.
            if (released > reserved)
            {
                await stock.RequestFillAsync(partId, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Ends the approval's hold on the work order's parts: what is reserved goes back, waivers end, and what was used stays used. Freed
    /// stock may cover other shortfalls, so each part that gave something back gets a fill (ADR 0027, D14).
    /// </summary>
    public async Task ReleaseAllAsync(Guid workOrderId, Guid actorUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var open = await db.EstimatePartDemands
            .Where(d => d.TenantId == tenantId && d.WorkOrderId == workOrderId && d.ReleasedAt == null)
            .ToDictionaryAsync(d => d.PartId, cancellationToken);
        foreach (var partId in PartOrder.Sort(open.Keys))
        {
            await stock.LockPartAsync(partId, cancellationToken);
            if (await ReleaseAsync(open[partId], actorUserId, now, cancellationToken) > 0)
            {
                await stock.RequestFillAsync(partId, cancellationToken);
            }
        }
    }

    private async Task<int> ReleaseAsync(
        EstimatePartDemand demand, Guid actorUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var released = demand.Release(now);
        await stock.ReleaseAsync(demand.PartId, released, demand.WorkOrderId, demand.EstimateId, actorUserId, cancellationToken);
        return released;
    }
}
