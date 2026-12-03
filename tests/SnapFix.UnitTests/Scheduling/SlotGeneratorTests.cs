using NodaTime;
using SnapFix.Api.Modules.Scheduling.Domain;
using static SnapFix.UnitTests.Scheduling.Scenario;

namespace SnapFix.UnitTests.Scheduling;

public sealed class SlotGeneratorTests
{
    private const string Monday = "2026-06-01";
    private const string Friday = "2026-06-05";

    /// <summary>The worked example: one test to step through. See SlotGenerator.Generate.</summary>
    [Fact]
    public void Worked_example_with_two_benches_three_bookings_and_a_closure()
    {
        var request = Request(Monday, 45, EveryDay("09:00-12:00")) with
        {
            Capacity = 2,
            Occupied = [Booked(Monday, "09:00-10:00"), Booked(Monday, "09:30-10:30"), Booked(Monday, "10:30-11:00")],
        };

        Assert.Equal(["10:00", "10:15", "10:30", "10:45", "11:00", "11:15"], Starts(request));
        Assert.Equal(["10:00", "11:15"], Starts(request with { Closures = [Closed(Monday, "10:50-11:10")] }));
    }

    // --- Fit ---

    [Fact]
    public void Starts_stay_on_quarter_hours_while_hours_and_duration_keep_their_minutes()
    {
        var slots = SlotGenerator.Generate(Request(Monday, 20, EveryDay("09:10-10:05")));

        Assert.Equal(new LocalTime(9, 15), slots[0].Start.TimeOfDay);
        Assert.Equal(new LocalTime(9, 45), slots[^1].Start.TimeOfDay);
        Assert.Equal(new LocalTime(10, 5), slots[^1].End.TimeOfDay);
    }

    [Theory]
    [InlineData(60, 1)]
    [InlineData(61, 0)]
    public void A_repair_may_end_exactly_at_closing_but_not_a_minute_later(int minutes, int expected) =>
        Assert.Equal(expected, Starts(Request(Monday, minutes, EveryDay("09:00-10:00"))).Length);

    [Fact]
    public void A_repair_cannot_span_a_break()
    {
        var request = Request(Monday, 90, EveryDay("09:00-12:00", "13:00-17:00"));

        var starts = Starts(request);

        Assert.Contains("10:30", starts);
        Assert.DoesNotContain("10:45", starts);
        Assert.Empty(Starts(request with { ServiceMinutes = 300 }));
    }

    [Fact]
    public void A_repair_cannot_cross_midnight_even_when_the_next_day_opens_at_midnight()
    {
        var hours = WeeklyHours.Create(
            [Opening(IsoDayOfWeek.Friday, "23:00-24:00"), Opening(IsoDayOfWeek.Saturday, "00:00-02:00")]);

        var request = Request(Friday, 30, hours) with { To = Date(Friday).PlusDays(1) };

        Assert.Equal(
            ["23:00", "23:15", "23:30", "00:00", "00:15", "00:30", "00:45", "01:00", "01:15", "01:30"], Starts(request));
    }

    [Fact]
    public void A_weekday_without_periods_is_closed() =>
        Assert.Empty(Starts(Request(Monday, 30, WeeklyHours.Create([Opening(IsoDayOfWeek.Tuesday, "09:00-17:00")]))));

    // --- Closures ---

    [Fact]
    public void A_closure_keeps_its_exact_boundaries_and_starts_return_to_the_grid()
    {
        var starts = Starts(Request(Monday, 30, EveryDay("09:00-17:00")) with { Closures = [Closed(Monday, "12:10-13:05")] });

        Assert.Equal("11:30", starts.Last(s => string.CompareOrdinal(s, "12:10") < 0));
        Assert.Equal("13:15", starts.First(s => string.CompareOrdinal(s, "12:10") > 0));
        Assert.Equal("16:30", starts[^1]);
    }

    [Theory]
    [InlineData("10:00-10:30", "09:00 09:30 10:30")] // splits
    [InlineData("08:00-10:00", "10:00 10:30")]       // trims the start
    [InlineData("10:30-24:00", "09:00 09:30 10:00")] // trims the end
    [InlineData("08:00-12:00", "")]                  // covers
    [InlineData("11:00-12:00", "09:00 09:30 10:00 10:30")] // misses, touching
    public void A_partial_closure_removes_only_its_own_time(string closure, string expected)
    {
        var request = Request(Monday, 30, EveryDay("09:00-11:00")) with
        {
            Closures = [Closed(Monday, closure)],
            Policy = Unlimited with { StartSpacingMinutes = 30 },
        };

        Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries), Starts(request));
    }

    [Fact]
    public void Overlapping_closures_act_as_a_union_and_deleting_one_leaves_the_others()
    {
        var wide = Closed(Monday, "09:00-10:30");
        var nested = Closed(Monday, "09:30-10:00");
        var later = Closed(Monday, "10:15-11:00");
        var request = Request(Monday, 15, EveryDay("09:00-12:00")) with { Closures = [later, nested, wide] };

        Assert.Equal(["11:00", "11:15", "11:30", "11:45"], Starts(request));
        Assert.Equal(["09:00", "09:15", "10:00", "11:00", "11:15", "11:30", "11:45"], Starts(request with { Closures = [later, nested] }));
    }

    [Fact]
    public void An_all_day_closure_includes_its_first_and_last_dates_only()
    {
        var first = Date(Monday).PlusDays(1);
        var request = Request(Monday, 60, EveryDay("09:00-10:00")) with
        {
            To = Date(Monday).PlusDays(3),
            Closures = [Closure.AllDay(first, first.PlusDays(1))],
        };

        Assert.Equal(
            [Date(Monday), Date(Monday).PlusDays(3)], SlotGenerator.Generate(request).Select(s => s.Start.Date));
    }

    // --- Notice, horizon and dates ---

    [Theory]
    [InlineData(-1, "12:00")]
    [InlineData(0, "12:00")]
    [InlineData(1, "12:15")]
    public void Minimum_notice_is_inclusive(int secondsAfterTen, string firstStart)
    {
        var request = Request(Monday, 30, EveryDay("09:00-17:00")) with
        {
            Now = Instant.FromUtc(2026, 6, 1, 10, 0) + Duration.FromSeconds(secondsAfterTen),
            Policy = SlotPolicy.Milestone2,
        };

        Assert.Equal(firstStart, Starts(request)[0]);
    }

    [Fact]
    public void Notice_is_elapsed_time_across_a_clock_change()
    {
        // 01:00 CST plus two elapsed hours is 04:00 CDT, because 02:00-03:00 does not exist.
        var request = Request("2026-03-08", 30, EveryDay("00:00-06:00"), "America/Chicago") with
        {
            Now = Instant.FromUtc(2026, 3, 8, 7, 0),
            Policy = SlotPolicy.Milestone2,
        };

        Assert.Equal("04:00", Starts(request)[0]);
    }

    [Fact]
    public void The_horizon_is_thirty_shop_local_dates_including_today()
    {
        var request = Request(Monday, 60, EveryDay("09:00-10:00")) with
        {
            Now = Instant.FromUtc(2026, 6, 1, 0, 0),
            From = Date("2026-05-01"),
            To = Date("2026-12-31"),
            Policy = SlotPolicy.Milestone2,
        };

        var dates = SlotGenerator.Generate(request).Select(s => s.Start.Date).ToList();

        Assert.Equal(30, dates.Count);
        Assert.Equal(Date("2026-06-01"), dates[0]);
        Assert.Equal(Date("2026-06-30"), dates[^1]);
    }

    [Fact]
    public void Today_follows_the_shop_not_utc()
    {
        var now = Instant.FromUtc(2026, 12, 3, 2, 42);

        Assert.Equal(Date("2026-12-02"), SlotPolicy.Milestone2.BookableDates(now, Zone("America/Chicago")).First);
        Assert.Equal(Date("2026-12-03"), SlotPolicy.Milestone2.BookableDates(now, Zone("Europe/London")).First);
    }

    [Fact]
    public void A_range_outside_the_horizon_gives_no_slots() =>
        Assert.Empty(Starts(Request(Monday, 30, EveryDay("09:00-17:00")) with
        {
            From = Date("2030-01-01"),
            To = Date("2030-01-07"),
            Policy = SlotPolicy.Milestone2,
        }));

    // --- Capacity ---

    [Fact]
    public void Capacity_counts_the_peak_not_the_number_of_overlapping_bookings()
    {
        var request = Request(Monday, 60, EveryDay("09:30-10:30")) with
        {
            Capacity = 2,
            Occupied = [Booked(Monday, "10:00-11:00"), Booked(Monday, "09:00-10:00")],
        };

        Assert.Equal(["09:30"], Starts(request));
    }

    [Fact]
    public void A_booking_that_touches_a_slot_does_not_block_it()
    {
        var request = Request(Monday, 60, EveryDay("09:00-12:00")) with { Occupied = [Booked(Monday, "10:00-11:00")] };

        Assert.Equal(["09:00", "11:00"], Starts(request));
    }

    [Fact]
    public void Full_stretches_that_touch_leave_no_gap_between_them()
    {
        var request = Request(Monday, 15, EveryDay("09:00-11:00")) with
        {
            Occupied = [Booked(Monday, "09:30-10:00"), Booked(Monday, "10:00-10:45")],
        };

        Assert.Equal(["09:00", "09:15", "10:45"], Starts(request));
    }

    [Fact]
    public void More_bookings_than_capacity_block_only_the_overloaded_time()
    {
        var d = Booked(Monday, "09:00-10:00");
        var request = Request(Monday, 30, EveryDay("09:00-11:30")) with
        {
            Capacity = 2,
            Occupied = [d, d, d, Booked(Monday, "10:30-11:30")],
        };

        Assert.Equal(["10:00", "10:15", "10:30", "10:45", "11:00"], Starts(request));
    }

    [Fact]
    public void A_booking_from_the_previous_day_still_occupies_its_bench()
    {
        var overnight = new Interval(Instant.FromUtc(2026, 5, 31, 22, 0), Instant.FromUtc(2026, 6, 1, 9, 30));

        Assert.Equal(["09:30"], Starts(Request(Monday, 30, EveryDay("09:00-10:00")) with { Occupied = [overnight] }));
    }

    // --- Invalid requests ---

    [Fact]
    public void Invalid_requests_are_rejected()
    {
        var valid = Request(Monday, 30, EveryDay("09:00-17:00"));
        var instant = Instant.FromUtc(2026, 6, 1, 9, 0);

        SlotRequest[] invalid =
        [
            valid with { ServiceMinutes = 0 },
            valid with { Capacity = 0 },
            valid with { Capacity = -1 },
            valid with { To = valid.From.PlusDays(-1) },
            valid with { Occupied = [new Interval(instant, instant)] },
            valid with { Occupied = [new Interval(null, instant)] },
            valid with { Occupied = [new Interval(instant, null)] },
            valid with { Policy = Unlimited with { StartSpacingMinutes = 0 } },
            valid with { Policy = Unlimited with { StartSpacingMinutes = 7 } },
            valid with { Policy = Unlimited with { MinimumNotice = Duration.FromHours(-1) } },
            valid with { Policy = Unlimited with { HorizonDates = 0 } },
        ];

        Assert.All(invalid, r => Assert.Throws<ArgumentException>(() => SlotGenerator.Generate(r)));
    }
}
