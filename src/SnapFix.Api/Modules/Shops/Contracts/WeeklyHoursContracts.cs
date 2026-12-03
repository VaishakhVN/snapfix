using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>One opening period within one local date. The shop is closed from closesMinute on.</summary>
public sealed record WeeklyPeriod(
    [property: Description("ISO weekday, 1-7: 1 is Monday and 7 is Sunday.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int Weekday,
    [property: Description("Minutes after local midnight, 0-1439. For example, 540 is 09:00.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int OpensMinute,
    [property: Description("Minutes after local midnight, 1-1440. 1440 is 24:00 and is valid only here, as a closing boundary.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int ClosesMinute);

/// <summary>The complete week. A weekday without periods is closed.</summary>
public sealed record WeeklyHoursResponse(
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Version, IReadOnlyList<WeeklyPeriod> Periods);

/// <summary>A complete replacement week. Version is the one the edit was based on; a stale one is refused.</summary>
public sealed record UpdateWeeklyHoursRequest(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Version,
    [property: JsonRequired] IReadOnlyList<WeeklyPeriod> Periods);
