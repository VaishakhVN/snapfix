using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Estimates.Contracts;

/// <summary>
/// Uses approved parts on a repair (ADR 0027, decision 6). The assigned technician, or an owner. <paramref name="ExpectedVersion"/> is the
/// work order's version the person saw.
/// </summary>
public sealed record UsePartsRequest(
    [property: JsonRequired] Guid PartId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict), Description("Whole units, 1 or more.")] int Quantity,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] long ExpectedVersion);

/// <summary>Puts units of one use back into stock (ADR 0027, decision 7). Owners only, with a reason.</summary>
public sealed record ReturnPartsRequest(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict), Description("Whole units, 1 or more.")] int Quantity,
    [property: JsonRequired, Description("1-200 characters.")] string Reason,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] long ExpectedVersion);

/// <summary>Waives units that are missing, so that the repair does not wait for them (ADR 0027, D16). Owners only, with a reason.</summary>
public sealed record WaiveShortfallRequest(
    [property: JsonRequired] Guid PartId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict), Description("Whole units, 1 or more.")] int Quantity,
    [property: JsonRequired, Description("1-200 characters.")] string Reason,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] long ExpectedVersion);

/// <summary>What a work order needs of one part, and how much of it is covered. Never a cost (ADR 0027, F5).</summary>
/// <param name="PartId">The part.</param>
/// <param name="Sku">Its SKU.</param>
/// <param name="Name">Its name.</param>
/// <param name="Archived">Whether it is archived, so that a shortfall is not filled until an owner restores it.</param>
/// <param name="Open">Whether an approval holds the part now. When not, only what was used still counts.</param>
/// <param name="Approved">The quantity the customer approved.</param>
/// <param name="Reserved">The quantity reserved and not yet used.</param>
/// <param name="Used">The quantity used, less what came back.</param>
/// <param name="Waived">The quantity the owner waived.</param>
/// <param name="Shortfall">What is approved but is none of these. The repair cannot start while it is above zero.</param>
public sealed record WorkOrderPartResponse(
    Guid PartId, string Sku, string Name, bool Archived, bool Open, int Approved, int Reserved, int Used, int Waived, int Shortfall);

/// <summary>One use of a part, with what came back of it. A return names it.</summary>
/// <param name="Id">The use.</param>
/// <param name="PartId">The part.</param>
/// <param name="Sku">Its SKU.</param>
/// <param name="Name">Its name.</param>
/// <param name="Quantity">The units used.</param>
/// <param name="Returned">The units that came back.</param>
/// <param name="Outstanding">The units that can still come back.</param>
/// <param name="UsedByEmail">Who recorded it.</param>
/// <param name="UsedAt">When.</param>
public sealed record PartUseResponse(
    Guid Id, Guid PartId, string Sku, string Name, int Quantity, int Returned, int Outstanding, string? UsedByEmail, DateTimeOffset UsedAt);

/// <summary>A work order's parts, at the version the next change must name. Staff and owners see the same, and neither sees a cost.</summary>
public sealed record WorkOrderPartsResponse(
    Guid WorkOrderId, long Version, IReadOnlyList<WorkOrderPartResponse> Parts, IReadOnlyList<PartUseResponse> Uses);
