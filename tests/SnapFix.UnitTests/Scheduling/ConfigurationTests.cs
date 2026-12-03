using NodaTime;
using SnapFix.Api.Modules.Scheduling.Domain;
using static SnapFix.UnitTests.Scheduling.Scenario;

namespace SnapFix.UnitTests.Scheduling;

public sealed class ConfigurationTests
{
    [Fact]
    public void Four_separate_periods_per_weekday_are_accepted_and_an_empty_week_is_valid()
    {
        EveryDay("08:00-09:00", "10:00-11:00", "12:00-13:00", "14:00-24:00");
        WeeklyHours.Create([]);
    }

    [Fact]
    public void Five_periods_in_a_weekday_are_rejected() =>
        Assert.Throws<ArgumentException>(() =>
            EveryDay("01:00-02:00", "03:00-04:00", "05:00-06:00", "07:00-08:00", "09:00-10:00"));

    [Theory]
    [InlineData("09:00-12:00", "11:59-17:00", "overlapping")]
    [InlineData("09:00-17:00", "10:00-11:00", "overlapping")]
    [InlineData("12:00-17:00", "09:00-12:00", "combine")]
    public void Overlapping_and_touching_periods_are_rejected(string first, string second, string reason) =>
        Assert.Contains(
            reason, Assert.Throws<ArgumentException>(() => EveryDay(first, second)).Message, StringComparison.Ordinal);

    [Fact]
    public void Periods_on_neighbouring_days_may_meet_at_midnight() =>
        WeeklyHours.Create([Opening(IsoDayOfWeek.Friday, "18:00-24:00"), Opening(IsoDayOfWeek.Saturday, "00:00-02:00")]);

    [Theory]
    [InlineData(1440, 1441)]
    [InlineData(1440, 1440)]
    [InlineData(-1, 60)]
    [InlineData(60, 60)]
    [InlineData(120, 60)]
    [InlineData(0, 1441)]
    public void Invalid_minute_ranges_are_rejected_for_periods_and_closures(int start, int end)
    {
        Assert.Throws<ArgumentException>(() => WeeklyHours.Create([new OpeningPeriod(IsoDayOfWeek.Monday, start, end)]));
        Assert.Throws<ArgumentException>(() => Closure.Partial(Date("2026-06-01"), start, end));
    }

    [Theory]
    [InlineData(IsoDayOfWeek.None)]
    [InlineData((IsoDayOfWeek)8)]
    public void Invalid_weekdays_are_rejected(IsoDayOfWeek day) =>
        Assert.Throws<ArgumentException>(() => WeeklyHours.Create([new OpeningPeriod(day, 0, 60)]));

    [Fact]
    public void All_day_closures_cover_up_to_366_dates()
    {
        var first = Date("2026-06-01");

        Closure.AllDay(first, first);
        Closure.AllDay(first, first.PlusDays(365));
        Assert.Throws<ArgumentException>(() => Closure.AllDay(first, first.PlusDays(366)));
        Assert.Throws<ArgumentException>(() => Closure.AllDay(first, first.PlusDays(-1)));
    }
}
