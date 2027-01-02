using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Inventory.Domain;

namespace SnapFix.Api.Modules.Inventory;

/// <summary>
/// Compares every stored stock figure with the movements that explain it (ADR 0027, R9, F1 and F10): each part's balance, and each work
/// order's record of what it needs of a part. It reports every difference and repairs none. It reads in the request's one snapshot, so
/// a change made meanwhile is not taken for a difference.
/// </summary>
internal sealed class StockReconciliation(AppDbContext db, IPartDemands demands)
{
    public async Task<ReconciliationResponse> CheckAsync(CancellationToken ct)
    {
        var skus = await db.Parts.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Sku, ct);
        var balances = await db.StockBalances.AsNoTracking().ToDictionaryAsync(b => b.PartId, ct);
        var ledger = (await db.StockMovements.AsNoTracking()
            .GroupBy(m => new { m.PartId, m.WorkOrderId, m.EstimateId, m.Kind })
            .Select(g => new
            {
                g.Key.PartId,
                g.Key.WorkOrderId,
                g.Key.EstimateId,
                g.Key.Kind,
                Quantity = g.Sum(m => (long)m.Quantity),
                Value = g.Sum(m => m.ValueDelta),
            })
            .ToListAsync(ct))
            .Select(g => new Total(g.PartId, g.WorkOrderId, g.EstimateId, g.Kind, g.Quantity, g.Value))
            .ToList();
        var findings = new List<ReconciliationFinding>();

        var byPart = ledger.ToLookup(t => t.PartId);
        foreach (var partId in balances.Keys.Union(byPart.Select(g => g.Key)))
        {
            var balance = balances.GetValueOrDefault(partId);
            var movements = byPart[partId].ToList();
            Compare(partId, null, "on hand", balance?.OnHand ?? 0, movements.Sum(t => StockEffects.OnHand(t.Kind) * t.Quantity));
            Compare(partId, null, "reserved", balance?.Reserved ?? 0, movements.Sum(t => StockEffects.Reserved(t.Kind) * t.Quantity));
            Compare(partId, null, "value", balance?.Value ?? 0m, movements.Sum(t => t.Value));
        }

        // What each work order needs of a part must be explained by the same movements, and by the estimate's own lines (F1).
        var byWorkOrder = ledger.Where(t => t.WorkOrderId is not null).ToLookup(t => (t.WorkOrderId!.Value, t.PartId));
        var records = (await demands.ReadAllAsync(ct)).ToDictionary(d => (d.WorkOrderId, d.PartId));
        foreach (var key in records.Keys.Union(byWorkOrder.Select(g => g.Key)))
        {
            var (workOrderId, partId) = key;
            var record = records.GetValueOrDefault(key);
            var movements = byWorkOrder[key].ToList();
            Compare(
                partId, workOrderId, "reserved for the work order", record?.Reserved ?? 0,
                movements.Sum(t => StockEffects.Reserved(t.Kind) * t.Quantity));
            Compare(
                partId, workOrderId, "used on the work order", record?.Consumed ?? 0,
                movements.Sum(t => StockEffects.Consumed(t.Kind) * t.Quantity));

            // A waiver counts only while the approval it was given under is in force.
            Compare(
                partId, workOrderId, "waived for the work order", record?.Waived ?? 0,
                record is { Open: true }
                    ? movements.Where(t => t.Kind == StockMovementKind.Waive && t.EstimateId == record.EstimateId).Sum(t => t.Quantity)
                    : 0);
            if (record is not null && record.Approved != record.Listed)
            {
                findings.Add(Finding(
                    partId, workOrderId, $"approved for the work order is {record.Approved}; the estimate's lines say {record.Listed}"));
            }
        }

        return new ReconciliationResponse(findings.Count == 0, findings);

        void Compare(Guid partId, Guid? workOrderId, string what, decimal stored, decimal recorded)
        {
            if (stored != recorded)
            {
                findings.Add(Finding(partId, workOrderId, $"{what} is {stored}; the ledger says {recorded}"));
            }
        }

        ReconciliationFinding Finding(Guid partId, Guid? workOrderId, string problem) =>
            new(partId, skus.GetValueOrDefault(partId, "(unknown)"), workOrderId, problem);
    }

    private sealed record Total(
        Guid PartId, Guid? WorkOrderId, Guid? EstimateId, StockMovementKind Kind, long Quantity, decimal Value);
}
