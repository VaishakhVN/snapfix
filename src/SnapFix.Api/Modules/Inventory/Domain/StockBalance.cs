using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>
/// The stock of one part: what is on the shelf, what is reserved for approved work, and its value (ADR 0027, decisions 3 and 4). The
/// row is locked before any change to it. The database refuses a negative stock and a reservation above the stock on hand. The
/// reservation column is used from PR 3; until then it stays zero.
/// </summary>
public sealed class StockBalance : ITenantOwned
{
    private StockBalance(Guid tenantId, Guid partId)
    {
        TenantId = tenantId;
        PartId = partId;
    }

    public Guid TenantId { get; private set; }

    public Guid PartId { get; private set; }

    public int OnHand { get; private set; }

    public int Reserved { get; private set; }

    /// <summary>The value of the stock on hand, to four decimal places (see <see cref="StockValuation"/>).</summary>
    public decimal Value { get; private set; }

    public long Version { get; private set; }

    public static StockBalance Empty(Guid tenantId, Guid partId) => new(tenantId, partId);

    public int Available => OnHand - Reserved;

    /// <summary>The average unit cost, for display.</summary>
    public decimal AverageCost => StockValuation.AverageCost(OnHand, Value);

    public void Receive(int quantity, decimal unitCost)
    {
        Value += StockValuation.ValueOfReceipt(quantity, unitCost);
        OnHand += quantity;
        Version++;
    }

    /// <summary>Takes units off the shelf. Returns the value removed, which the movement records.</summary>
    public decimal Remove(int quantity)
    {
        var removed = StockValuation.ValueRemoved(OnHand, Value, quantity);
        OnHand -= quantity;
        Value -= removed;
        if (OnHand == 0)
        {
            Value = 0m;
        }

        Version++;
        return removed;
    }
}
