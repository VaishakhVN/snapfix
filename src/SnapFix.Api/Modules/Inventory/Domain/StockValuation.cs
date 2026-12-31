namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>
/// The weighted-average arithmetic of stock (ADR 0027, decisions 8 and D15). The stock value is the ledger's own quantity: it is
/// stored to four decimal places and changes only by the amounts these methods return, so the value never drifts from its movements.
/// The average is derived from the value and is only displayed. Each amount is rounded once, half to even, so that a long run of
/// small rounding steps does not bias the total.
/// </summary>
public static class StockValuation
{
    /// <summary>The number of decimal places the value is kept to.</summary>
    public const int Scale = 4;

    /// <summary>Rounds an amount to the stored precision (half to even, so rounding does not drift in one direction).</summary>
    public static decimal Round(decimal amount) => Math.Round(amount, Scale, MidpointRounding.ToEven);

    /// <summary>The value added by receiving <paramref name="quantity"/> units at <paramref name="unitCost"/>.</summary>
    public static decimal ValueOfReceipt(int quantity, decimal unitCost) => Round(quantity * unitCost);

    /// <summary>
    /// The value removed by taking <paramref name="quantity"/> units out of a stock of <paramref name="onHand"/> units worth
    /// <paramref name="value"/>. Taking the whole stock removes all of its value, so none is left behind by rounding.
    /// </summary>
    public static decimal ValueRemoved(int onHand, decimal value, int quantity)
    {
        if (quantity <= 0 || quantity > onHand)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), "Only a quantity from 1 to the stock on hand can be removed.");
        }

        return quantity == onHand ? value : Round(value * quantity / onHand);
    }

    /// <summary>The average unit cost, for display. Zero when there is no stock.</summary>
    public static decimal AverageCost(int onHand, decimal value) => onHand == 0 ? 0m : Round(value / onHand);
}
