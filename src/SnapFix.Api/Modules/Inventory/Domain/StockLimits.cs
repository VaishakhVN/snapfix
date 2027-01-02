namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>
/// The most that a receipt or a count may enter. A mistyped number is refused with a message instead of failing at a column it does not
/// fit: at both limits together, the value of a part's stock still fits numeric(18,4).
/// </summary>
public static class StockLimits
{
    /// <summary>The most units of one part that a receipt or a count may leave on hand.</summary>
    public const int MaxOnHand = 1_000_000;

    /// <summary>The highest cost of one unit, in the shop's currency.</summary>
    public const decimal MaxUnitCost = 1_000_000m;

    public static bool IsQuantity(int quantity) => quantity is >= 1 and <= MaxOnHand;

    /// <summary>A unit cost has two decimals (ADR 0027, decision 8). One with more is refused, so that nothing is rounded silently.</summary>
    public static bool IsUnitCost(decimal cost) => cost is >= 0m and <= MaxUnitCost && decimal.Round(cost, 2) == cost;
}
