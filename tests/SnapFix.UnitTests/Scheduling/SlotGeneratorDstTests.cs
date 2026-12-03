using NodaTime;
using SnapFix.Api.Modules.Scheduling.Domain;
using static SnapFix.UnitTests.Scheduling.Scenario;

namespace SnapFix.UnitTests.Scheduling;

/// <summary>Clock changes. The dates are in 2026, whose rules are settled history (ADR 0004).</summary>
public sealed class SlotGeneratorDstTests
{
    private const string Chicago = "America/Chicago";
    private const string London = "Europe/London";
    private const string Santiago = "America/Santiago";
    private const string LordHowe = "Australia/Lord_Howe";
    private const string ChicagoRollback = "2026-11-01";

    [Theory]
    [InlineData(Chicago, "2026-03-08", "01:00-04:00", "01:00-06 01:15-06 01:30-06 01:45-06 03:00-05 03:15-05 03:30-05")]
    [InlineData(Chicago, ChicagoRollback, "01:00-03:00",
        "01:00-05 01:15-05 01:30-05 01:45-05 01:00-06 01:15-06 01:30-06 01:45-06 02:00-06 02:15-06 02:30-06")]
    [InlineData(Chicago, ChicagoRollback, "01:30-03:00", "01:30-05 01:30-06 01:45-06 02:00-06 02:15-06 02:30-06")]
    [InlineData(Chicago, ChicagoRollback, "00:00-01:30", "00:00-05 00:15-05 00:30-05 00:45-05 01:00-05 01:00-06")]
    [InlineData(Chicago, ChicagoRollback, "01:15-01:45", "01:15-05 01:15-06")]
    [InlineData(London, "2026-03-29", "01:30-04:00", "02:00+01 02:15+01 02:30+01 02:45+01 03:00+01 03:15+01 03:30+01")]
    [InlineData(London, "2026-10-25", "00:00-03:00",
        "00:00+01 00:15+01 00:30+01 00:45+01 01:00+01 01:15+01 01:30+01 01:45+01 " +
        "01:00+00 01:15+00 01:30+00 01:45+00 02:00+00 02:15+00 02:30+00")]
    [InlineData(Santiago, "2026-09-06", "00:00-03:00", "01:00-03 01:15-03 01:30-03 01:45-03 02:00-03 02:15-03 02:30-03")]
    [InlineData(Santiago, "2026-04-04", "22:00-24:00",
        "22:00-03 22:15-03 22:30-03 22:45-03 23:00-03 23:15-03 23:30-03 23:45-03 23:00-04 23:15-04 23:30-04")]
    [InlineData(LordHowe, "2026-10-04", "01:00-04:00",
        "01:00+10:30 01:15+10:30 01:30+10:30 01:45+10:30 02:30+11 02:45+11 03:00+11 03:15+11 03:30+11")]
    [InlineData(LordHowe, "2026-04-05", "01:00-03:00",
        "01:00+11 01:15+11 01:30+11 01:45+11 01:30+10:30 01:45+10:30 02:00+10:30 02:15+10:30 02:30+10:30")]
    [InlineData(Chicago, "2026-03-08", "02:15-02:45", "")] // wholly inside the gap
    public void Hours_follow_the_local_clock_literally(string zone, string date, string hours, string expected) =>
        Assert.Equal(
            expected.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            StartsWithOffset(Request(date, 30, EveryDay(hours), zone)));

    [Fact]
    public void A_closure_applies_to_both_occurrences_of_a_repeated_time()
    {
        var request = Request("2026-10-25", 30, EveryDay("00:00-03:00"), London) with
        {
            Closures = [Closed("2026-10-25", "01:00-01:30")],
        };

        Assert.Equal(
            ["00:00+01", "00:15+01", "00:30+01", "01:30+01", "01:30+00", "01:45+00", "02:00+00", "02:15+00", "02:30+00"],
            StartsWithOffset(request));
    }

    [Fact]
    public void A_closure_wholly_inside_a_gap_removes_nothing()
    {
        var request = Request("2026-03-08", 30, EveryDay("01:00-04:00"), Chicago);

        Assert.Equal(Starts(request), Starts(request with { Closures = [Closed("2026-03-08", "02:00-03:00")] }));
    }

    [Theory]
    // 02:00-03:00 does not exist on this date, so no closed instant separates the two periods.
    [InlineData("2026-03-08", "01:00-06 01:15-06 01:30-06 01:45-06 03:00-05 03:15-05 03:30-05")]
    // An ordinary Sunday: the break is real, so a repair cannot span it.
    [InlineData("2026-03-15", "01:00-05 01:15-05 01:30-05 03:00-05 03:15-05 03:30-05")]
    public void Periods_join_only_when_the_clock_skips_the_whole_break(string date, string expected) =>
        Assert.Equal(
            expected.Split(' '),
            StartsWithOffset(Request(date, 30, EveryDay("01:00-02:00", "03:00-04:00"), Chicago)));

    [Fact]
    public void Periods_on_different_dates_do_not_join_when_midnight_is_skipped()
    {
        // Santiago goes from 24:00 on the 5th straight to 01:00 on the 6th.
        var request = Request("2026-09-05", 60, EveryDay("01:00-02:00", "23:00-24:00"), Santiago) with
        {
            From = Date("2026-09-05"),
            To = Date("2026-09-06"),
        };

        Assert.Equal(["01:00-04", "23:00-04", "01:00-03", "23:00-03"], StartsWithOffset(request));
    }

    [Fact]
    public void Separated_rollback_windows_give_exact_instants_in_order()
    {
        // 00:00-01:30 becomes 05:00-06:30 UTC and, when 01:00 repeats, 07:00-07:30 UTC. Candidates out
        // of instant order would move the window cursor past the first window and lose its last start.
        var slots = SlotGenerator.Generate(Request(ChicagoRollback, 15, EveryDay("00:00-01:30"), Chicago));

        Instant At(int hour, int minute) => Instant.FromUtc(2026, 11, 1, hour, minute);
        Assert.Equal(
            [At(5, 0), At(5, 15), At(5, 30), At(5, 45), At(6, 0), At(6, 15), At(7, 0), At(7, 15)],
            slots.Select(s => s.Start.ToInstant()));
    }

    [Theory]
    [InlineData("2026-03-08", "01:45", "03:15")]
    [InlineData(ChicagoRollback, "01:45", "01:15")]
    public void A_repair_across_a_clock_change_lasts_its_elapsed_minutes(string date, string start, string end)
    {
        var slot = SlotGenerator.Generate(Request(date, 30, EveryDay("01:00-04:00"), Chicago))
            .First(s => s.Start.TimeOfDay.ToString("HH:mm", null) == start);

        Assert.Equal(end, slot.End.TimeOfDay.ToString("HH:mm", null));
        Assert.Equal(Duration.FromMinutes(30), slot.End.ToInstant() - slot.Start.ToInstant());
    }

    [Fact]
    public void A_booking_on_the_first_occurrence_does_not_block_the_second()
    {
        // 01:00-02:00 CDT is 06:00-07:00 UTC.
        var request = Request(ChicagoRollback, 30, EveryDay("01:00-02:00"), Chicago) with
        {
            Occupied = [Booked(ChicagoRollback, "06:00-07:00")],
        };

        Assert.Equal(["01:00-06", "01:15-06", "01:30-06"], StartsWithOffset(request));
    }

    [Theory]
    [InlineData("2026-03-08", 92)]  // 23 hours
    [InlineData("2026-06-01", 96)]  // 24 hours
    [InlineData(ChicagoRollback, 100)] // 25 hours
    public void Midnight_to_midnight_covers_the_whole_local_date(string date, int quarterHours)
    {
        var slots = SlotGenerator.Generate(Request(date, 15, EveryDay("00:00-24:00"), Chicago));

        Assert.Equal(quarterHours, slots.Count);
        Assert.All(slots, s => Assert.Equal(Date(date), s.Start.Date));
        Assert.Equal(Date(date).PlusDays(1).AtMidnight(), slots[^1].End.LocalDateTime);
        Assert.Equal(slots.Select(s => s.Start.ToInstant()).Order(), slots.Select(s => s.Start.ToInstant()));
    }

    [Fact]
    public void Closing_at_midnight_ends_where_a_skipped_midnight_begins()
    {
        // Santiago has no 00:00 on 6 September: 24:00 on the 5th is 01:00 on the 6th.
        var slots = SlotGenerator.Generate(Request("2026-09-05", 30, EveryDay("23:00-24:00"), Santiago));

        Assert.Equal(3, slots.Count);
        Assert.Equal(Date("2026-09-06").At(new LocalTime(1, 0)), slots[^1].End.LocalDateTime);
    }

    [Fact]
    public void A_date_the_zone_skipped_entirely_has_no_slots() =>
        Assert.Empty(Starts(Request("2011-12-30", 30, EveryDay("00:00-24:00"), "Pacific/Apia")));
}
