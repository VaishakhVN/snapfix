using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Inventory.Contracts;

/// <summary>A new part. The SKU is unique within the shop, ignoring case. A part has no price (ADR 0027, decision 1).</summary>
public sealed record CreatePartRequest(
    [property: JsonRequired, Description("1-40 letters, digits or hyphens, starting with a letter or digit.")] string Sku,
    [property: JsonRequired, Description("1-120 characters.")] string Name,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int? ReorderLevel);

/// <summary>An edit. The SKU cannot change (D17). The version must be the one the edit was based on.</summary>
public sealed record UpdatePartRequest(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] long Version,
    [property: JsonRequired] string Name,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int? ReorderLevel);

/// <summary>A part as the shop sees it. Carries no cost to anyone: a part has no price and no cost of its own.</summary>
public sealed record PartResponse(
    Guid Id,
    string Sku,
    string Name,
    int? ReorderLevel,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] long Version,
    bool Archived);

/// <summary>A receipt. Staff enter the quantity and the unit cost; the response never returns the cost to staff (ADR 0027, R11).</summary>
public sealed record ReceiveStockRequest(
    [property: JsonRequired, Description("The form's one-time ID. The same change sent again with it is recorded once.")] Guid SubmissionId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] Guid PartId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Quantity,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal UnitCost);

/// <summary>A count correction or write-off. Owner only. Adjustments that add stock carry the unit cost the owner enters.</summary>
public sealed record AdjustStockRequest(
    [property: JsonRequired, Description("The form's one-time ID. The same change sent again with it is recorded once.")] Guid SubmissionId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Quantity,
    [property: JsonRequired] string Reason,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] decimal? UnitCost);

/// <summary>Stock as staff see it: quantities only. Cost, value and average cost are owner-only (ADR 0027, AC-K).</summary>
public sealed record StockLevelResponse(
    Guid PartId,
    string Sku,
    string Name,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int OnHand,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Reserved,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Available,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int? ReorderLevel,
    bool Low);

/// <summary>Stock as the owner sees it: the quantities and the stock's value and average cost.</summary>
public sealed record OwnerStockLevelResponse(
    Guid PartId,
    string Sku,
    string Name,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int OnHand,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Reserved,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Available,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int? ReorderLevel,
    bool Low,
    decimal Value,
    decimal AverageCost);

/// <summary>One movement as the owner sees it, with its cost, the value it moved and who made it. Owner only (ADR 0027, F5).</summary>
/// <param name="Id">The movement.</param>
/// <param name="Kind">
/// Receipt, AdjustIn, AdjustOut, WriteOff, Reserve, Release, Consume, Return or Waive. A Waive is the record of the owner's decision and
/// changes no stock.
/// </param>
/// <param name="Quantity">Always positive: the kind gives the direction.</param>
/// <param name="UnitCost">The cost entered, or for a use and its return the average cost the units left at.</param>
/// <param name="ValueDelta">The change in the stock's value.</param>
/// <param name="ValueAfter">The stock's value after it.</param>
/// <param name="OnHandAfter">The stock on hand after it.</param>
/// <param name="Reason">Why, where a person must say so.</param>
/// <param name="OccurredAt">When.</param>
/// <param name="ActorEmail">Who made it. Null when SnapFix filled a shortfall by itself.</param>
/// <param name="WorkOrderId">The work order it was for, if it was for one.</param>
/// <param name="ConsumptionId">For a return: the use it reverses.</param>
public sealed record OwnerMovementResponse(
    Guid Id,
    string Kind,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Quantity,
    decimal? UnitCost,
    decimal ValueDelta,
    decimal ValueAfter,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int OnHandAfter,
    string? Reason,
    DateTimeOffset OccurredAt,
    string? ActorEmail,
    Guid? WorkOrderId,
    Guid? ConsumptionId);

/// <summary>
/// The result of the reconciliation check (ADR 0027, R9). Each finding names a stored figure that its movements do not explain: a part's
/// balance or, when it names a work order, what that work order needs of the part.
/// </summary>
public sealed record ReconciliationResponse(bool Balanced, IReadOnlyList<ReconciliationFinding> Findings);

public sealed record ReconciliationFinding(Guid PartId, string Sku, Guid? WorkOrderId, string Problem);
