namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>
/// What one unit of each movement kind does, as plus one, minus one or nothing (ADR 0027, F10). A movement's quantity is always
/// positive, so this is the one place that gives a kind its direction when the ledger is added up.
/// </summary>
public static class StockEffects
{
    /// <summary>The effect on the stock on the shelf.</summary>
    public static int OnHand(StockMovementKind kind) => kind switch
    {
        StockMovementKind.Receipt or StockMovementKind.AdjustIn or StockMovementKind.Return => 1,
        StockMovementKind.AdjustOut or StockMovementKind.WriteOff or StockMovementKind.Consume => -1,
        StockMovementKind.Reserve or StockMovementKind.Release or StockMovementKind.Waive => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "An unknown movement kind."),
    };

    /// <summary>The effect on the stock that is reserved. A use counts here and on the shelf: it leaves both together (R9).</summary>
    public static int Reserved(StockMovementKind kind) => kind switch
    {
        StockMovementKind.Reserve => 1,
        StockMovementKind.Release or StockMovementKind.Consume => -1,
        StockMovementKind.Receipt or StockMovementKind.AdjustIn or StockMovementKind.AdjustOut or StockMovementKind.WriteOff
            or StockMovementKind.Return or StockMovementKind.Waive => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "An unknown movement kind."),
    };

    /// <summary>The effect on what a work order has used.</summary>
    public static int Consumed(StockMovementKind kind) => kind switch
    {
        StockMovementKind.Consume => 1,
        StockMovementKind.Return => -1,
        StockMovementKind.Receipt or StockMovementKind.AdjustIn or StockMovementKind.AdjustOut or StockMovementKind.WriteOff
            or StockMovementKind.Reserve or StockMovementKind.Release or StockMovementKind.Waive => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "An unknown movement kind."),
    };
}
