using NodaTime;
using NodaTime.Text;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.UnitTests.Scheduling;

/// <summary>Builds generator requests from readable text: "09:00-17:00", with 24:00 as the end of a day.</summary>
internal static class Scenario
{
    // No limits by default, so a test sees only the rule it is about.
    public static readonly SlotPolicy Unlimited = new(15, Duration.Zero, 10_000);

    public static DateTimeZone Zone(string id) => DateTimeZoneProviders.Tzdb[id];

    public static LocalDate Date(string iso) => LocalDatePattern.Iso.Parse(iso).GetValueOrThrow();

    public static WeeklyHours EveryDay(params string[] periods) => WeeklyHours.Create(
        Enum.GetValues<IsoDayOfWeek>().Where(d => d != IsoDayOfWeek.None)
            .SelectMany(d => periods.Select(p => Opening(d, p))));

    public static OpeningPeriod Opening(IsoDayOfWeek day, string text) => new(day, Minutes(text).Start, Minutes(text).End);

    public static Closure Closed(string date, string text) =>
        Closure.Partial(Date(date), Minutes(text).Start, Minutes(text).End);

    /// <summary>A booking in UTC.</summary>
    public static Interval Booked(string date, string text) => new(
        Date(date).AtMidnight().PlusMinutes(Minutes(text).Start).InUtc().ToInstant(),
        Date(date).AtMidnight().PlusMinutes(Minutes(text).End).InUtc().ToInstant());

    public static SlotRequest Request(string date, int serviceMinutes, WeeklyHours hours, string zone = "UTC") => new()
    {
        Zone = Zone(zone),
        Hours = hours,
        Closures = [],
        ServiceMinutes = serviceMinutes,
        Capacity = 1,
        Occupied = [],
        Now = Date(date).PlusDays(-5).AtMidnight().InUtc().ToInstant(),
        From = Date(date),
        To = Date(date),
        Policy = Unlimited,
    };

    public static string[] Starts(SlotRequest request) =>
        [.. SlotGenerator.Generate(request).Select(s => s.Start.TimeOfDay.ToString("HH:mm", null))];

    /// <summary>Starts with the UTC offset, to tell repeated local times apart.</summary>
    public static string[] StartsWithOffset(SlotRequest request) =>
        [.. SlotGenerator.Generate(request).Select(s => $"{s.Start.TimeOfDay.ToString("HH:mm", null)}{s.Start.Offset}")];

    private static (int Start, int End) Minutes(string text)
    {
        var parts = text.Split('-');
        return (Minute(parts[0]), Minute(parts[1]));
    }

    private static int Minute(string text) => (int.Parse(text[..2], null) * 60) + int.Parse(text[3..], null);
}
