namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>
/// A change to the shelf alone, as a person asked for it: a receipt, a count correction or a write-off (ADR 0027, C1).
/// </summary>
/// <param name="SubmissionId">
/// The one-time ID of the form that asked for it. Asking again with the same ID and the same change is a repeat, and is recorded once.
/// </param>
/// <param name="Kind">Receipt, AdjustIn, AdjustOut or WriteOff.</param>
/// <param name="PartId">The part.</param>
/// <param name="Quantity">Always positive: the kind gives the direction.</param>
/// <param name="UnitCost">The unit cost of stock that comes in. Null when stock goes out.</param>
/// <param name="Reason">Why, for everything but a receipt.</param>
/// <param name="ActorUserId">Who asked for it.</param>
public sealed record ShelfChange(
    Guid SubmissionId, StockMovementKind Kind, Guid PartId, int Quantity, decimal? UnitCost, string? Reason, Guid ActorUserId)
{
    public bool AddsStock => Kind is StockMovementKind.Receipt or StockMovementKind.AdjustIn;

    public static ShelfChange Receipt(Guid submissionId, Guid partId, int quantity, decimal unitCost, Guid actor) =>
        new(submissionId, StockMovementKind.Receipt, partId, quantity, unitCost, Reason: null, actor);

    /// <summary>A count correction upward. The owner enters the unit cost of the units found (ADR 0027, F6).</summary>
    public static ShelfChange CountUp(Guid submissionId, Guid partId, int quantity, decimal unitCost, string reason, Guid actor) =>
        new(submissionId, StockMovementKind.AdjustIn, partId, quantity, unitCost, reason, actor);

    public static ShelfChange CountDown(Guid submissionId, Guid partId, int quantity, string reason, Guid actor) =>
        new(submissionId, StockMovementKind.AdjustOut, partId, quantity, UnitCost: null, reason, actor);

    public static ShelfChange WriteOff(Guid submissionId, Guid partId, int quantity, string reason, Guid actor) =>
        new(submissionId, StockMovementKind.WriteOff, partId, quantity, UnitCost: null, reason, actor);
}
