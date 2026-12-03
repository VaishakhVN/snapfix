using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>Time the shop is closed, exactly as entered. Closures may overlap and are independent records.</summary>
public sealed record ClosureResponse(
    Guid Id,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Version,
    [property: Description("First closed local date.")] DateOnly FirstDate,
    [property: Description("Last closed local date, inclusive. Equal to firstDate for a partial closure.")] DateOnly LastDate,
    [property: Description("Minutes after local midnight, 0-1439, or null for an all-day closure.")]
    [property: JsonNumberHandling(JsonNumberHandling.Strict)]
    int? StartMinute,
    [property: Description("Minutes after local midnight, 1-1440, or null for an all-day closure. The shop is open again from this minute; 1440 is 24:00.")]
    [property: JsonNumberHandling(JsonNumberHandling.Strict)]
    int? EndMinute,
    [property: Description("Internal note. Never shown to customers.")] string? Reason);

/// <summary>
/// A new closure. Dates and minutes must be present: both minutes null means all day, so leaving them
/// out by mistake must not close the shop for longer than intended. The reason may be left out.
/// </summary>
public sealed record CreateClosureRequest(
    [property: Description("First closed local date.")]
    [property: JsonRequired]
    DateOnly FirstDate,
    [property: Description("Last closed local date, inclusive, at most 366 dates in all. Equal to firstDate for a partial closure.")]
    [property: JsonRequired]
    DateOnly LastDate,
    [property: Description("Minutes after local midnight, 0-1439, or null for an all-day closure.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int? StartMinute,
    [property: Description("Minutes after local midnight, 1-1440, or null for an all-day closure. 1440 is 24:00.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int? EndMinute,
    [property: Description("Optional internal note, one line of at most 200 characters. Omitted or null means no reason, also when replacing a closure that had one. Do not enter health or personal details.")]
    string? Reason = null);

/// <summary>
/// A complete replacement: leaving out the reason removes it. Version is the one the edit was based on;
/// a stale one is refused.
/// </summary>
public sealed record UpdateClosureRequest(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Version,
    [property: Description("First closed local date.")]
    [property: JsonRequired]
    DateOnly FirstDate,
    [property: Description("Last closed local date, inclusive, at most 366 dates in all. Equal to firstDate for a partial closure.")]
    [property: JsonRequired]
    DateOnly LastDate,
    [property: Description("Minutes after local midnight, 0-1439, or null for an all-day closure.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int? StartMinute,
    [property: Description("Minutes after local midnight, 1-1440, or null for an all-day closure. 1440 is 24:00.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int? EndMinute,
    [property: Description("Optional internal note, one line of at most 200 characters. Omitted or null means no reason, also when replacing a closure that had one. Do not enter health or personal details.")]
    string? Reason = null);
