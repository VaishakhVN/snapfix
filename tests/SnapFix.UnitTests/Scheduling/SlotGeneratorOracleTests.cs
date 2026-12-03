using NodaTime;
using SnapFix.Api.Modules.Scheduling.Domain;
using static SnapFix.UnitTests.Scheduling.Scenario;

namespace SnapFix.UnitTests.Scheduling;

/// <summary>
/// Compares the generator with a deliberately slow second implementation that checks every minute of
/// every repair directly against the written rules and shares none of the generator's interval logic.
/// </summary>
public sealed class SlotGeneratorOracleTests
{
    private static readonly (string Zone, string Date)[] Places =
    [
        ("UTC", "2026-06-01"),
        ("America/Chicago", "2026-03-08"),
        ("America/Chicago", "2026-11-01"),
        ("Europe/London", "2026-10-25"),
        ("America/Santiago", "2026-04-04"),
        ("America/Santiago", "2026-09-05"),
        ("Australia/Lord_Howe", "2026-04-05"),
    ];

    [Fact]
    public void Generator_agrees_with_a_minute_by_minute_check()
    {
        // A fixed seed: any failure is reproducible.
        var random = new Random(20261202);
        var nonEmpty = 0;

        for (var run = 0; run < 210; run++)
        {
            var (zone, date) = Places[run % Places.Length];
            var request = RandomRequest(random, zone, date);

            var expected = SlowSlots(request);
            var actual = SlotGenerator.Generate(request).Select(s => s.Start.ToInstant()).ToList();

            Assert.True(expected.SequenceEqual(actual), $"Run {run}, {zone} {date}: "
                + $"expected [{string.Join(", ", expected)}] but got [{string.Join(", ", actual)}].");
            nonEmpty += expected.Count > 0 ? 1 : 0;
        }

        // Guards against a comparison of empty results.
        Assert.InRange(nonEmpty, 100, 210);
    }

    private static SlotRequest RandomRequest(Random random, string zone, string isoDate)
    {
        var date = Date(isoDate);
        var dayStart = date.AtStartOfDayInZone(Zone(zone)).ToInstant();
        var opens = random.Next(0, 300);
        var closes = random.Next(opens + 120, 1000);
        var reopens = closes + random.Next(1, 200);

        return Request(isoDate, random.Next(1, 120), WeeklyHours.Create(
            Enum.GetValues<IsoDayOfWeek>().Where(d => d != IsoDayOfWeek.None).SelectMany(d => new[]
            {
                new OpeningPeriod(d, opens, closes), new OpeningPeriod(d, reopens, 1440),
            })), zone) with
        {
            To = date.PlusDays(1),
            Capacity = random.Next(1, 4),
            Now = dayStart + Duration.FromMinutes(random.Next(-300, 300)),
            Policy = SlotPolicy.Milestone2,
            Closures = [.. Enumerable.Range(0, random.Next(0, 4)).Select(_ =>
            {
                var start = random.Next(0, 1400);
                return Closure.Partial(date, start, random.Next(start + 1, 1441));
            })],
            Occupied = [.. Enumerable.Range(0, random.Next(0, 25)).Select(_ =>
            {
                var start = dayStart + Duration.FromMinutes(random.Next(-60, 2900));
                return new Interval(start, start + Duration.FromMinutes(random.Next(1, 240)));
            })],
        };
    }

    private static List<Instant> SlowSlots(SlotRequest r)
    {
        var today = r.Now.InZone(r.Zone).Date;
        var result = new List<Instant>();
        var begin = r.From.PlusDays(-2).AtMidnight().InUtc().ToInstant();

        for (var minute = 0; minute < 6 * 1440; minute++)
        {
            var start = begin + Duration.FromMinutes(minute);
            var local = start.InZone(r.Zone).LocalDateTime;
            if (local.Minute % 15 == 0
                && local.Date >= r.From && local.Date <= r.To
                && local.Date >= today && local.Date < today.PlusDays(30)
                && start >= r.Now + Duration.FromHours(2)
                && Enumerable.Range(0, r.ServiceMinutes).All(i => Usable(r, start + Duration.FromMinutes(i), local.Date)))
            {
                result.Add(start);
            }
        }

        return result;
    }

    private static bool Usable(SlotRequest r, Instant at, LocalDate date)
    {
        var local = at.InZone(r.Zone).LocalDateTime;
        var minute = (local.Hour * 60) + local.Minute;
        return local.Date == date
               && r.Hours.On(date.DayOfWeek).Any(p => p.Start <= minute && minute < p.End)
               && !r.Closures.Any(c => c.Covers(date) && c.Minutes.Start <= minute && minute < c.Minutes.End)
               && r.Occupied.Count(b => b.Contains(at)) < r.Capacity;
    }
}
