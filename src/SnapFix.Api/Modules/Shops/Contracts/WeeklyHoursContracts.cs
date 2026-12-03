using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>
/// One opening period in minutes after local midnight. Weekday is ISO: 1 is Monday and 7 is Sunday.
/// Half-open, so the shop is closed from ClosesMinute on; 1440 means 24:00.
/// </summary>
public sealed record WeeklyPeriod(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Weekday,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int OpensMinute,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int ClosesMinute);

/// <summary>The complete week. A weekday without periods is closed.</summary>
public sealed record WeeklyHoursResponse(
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Version, IReadOnlyList<WeeklyPeriod> Periods);

/// <summary>A complete replacement week. Version is the one the edit was based on; a stale one is refused.</summary>
public sealed record UpdateWeeklyHoursRequest(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Version,
    [property: JsonRequired] IReadOnlyList<WeeklyPeriod> Periods);
