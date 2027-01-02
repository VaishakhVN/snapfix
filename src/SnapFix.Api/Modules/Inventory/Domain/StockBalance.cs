using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>
/// The stock of one part: what is on the shelf, what is reserved for approved work, and its value (ADR 0027, decisions 3 and 4). The
/// row is locked before any change to it. The database refuses a negative stock and a reservation above the stock on hand.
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

    /// <summary>Reserves up to the requested units, never more than is available. Returns the number reserved (ADR 0027, R3).</summary>
    public int Reserve(int requested)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(requested, 1);
        var quantity = Math.Min(requested, Available);
        if (quantity > 0)
        {
            Reserved += quantity;
            Version++;
        }

        return Math.Max(quantity, 0);
    }

    /// <summary>Releases reserved units. Only reserved units can be released.</summary>
    public void Release(int quantity)
    {
        if (quantity < 1 || quantity > Reserved)
        {
            throw new InvalidOperationException("Only reserved stock can be released.");
        }

        Reserved -= quantity;
        Version++;
    }

    /// <summary>
    /// Uses reserved units: they leave the shelf and the reservation together (ADR 0027, decision 6), so nothing unreserved can be
    /// used. Returns the value removed.
    /// </summary>
    public decimal Consume(int quantity)
    {
        if (quantity < 1 || quantity > Reserved)
        {
            throw new InvalidOperationException("Only reserved stock can be used.");
        }

        // Both fall before the row is saved, so the database never sees a reservation above the stock on hand.
        Reserved -= quantity;
        return Remove(quantity);
    }

    /// <summary>Puts used units back on the shelf at the value they left with (ADR 0027, R10). They come back unreserved.</summary>
    public void TakeBack(int quantity, decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quantity, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        OnHand += quantity;
        Value += value;
        Version++;
    }
}
