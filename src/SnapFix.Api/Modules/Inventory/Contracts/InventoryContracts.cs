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
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] Guid PartId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Quantity,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal UnitCost);

/// <summary>A count correction or write-off. Owner only. Adjustments that add stock carry the unit cost the owner enters.</summary>
public sealed record AdjustStockRequest(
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

/// <summary>One movement as staff see it: no cost.</summary>
public sealed record StaffMovementResponse(
    Guid Id,
    string Kind,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int OnHandAfter,
    string? Reason,
    DateTimeOffset OccurredAt);

/// <summary>One movement as the owner sees it, with its cost and the value it moved.</summary>
public sealed record OwnerMovementResponse(
    Guid Id,
    string Kind,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Quantity,
    decimal? UnitCost,
    decimal ValueDelta,
    decimal ValueAfter,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int OnHandAfter,
    string? Reason,
    DateTimeOffset OccurredAt);

/// <summary>The result of the reconciliation check (ADR 0027, R9). Each finding names a part whose balance disagrees with its ledger.</summary>
public sealed record ReconciliationResponse(bool Balanced, IReadOnlyList<ReconciliationFinding> Findings);

public sealed record ReconciliationFinding(Guid PartId, string Sku, string Problem);
