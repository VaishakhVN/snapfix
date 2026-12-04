using NodaTime;
using NodaTime.TimeZones;

namespace SnapFix.Api.Modules.Scheduling.Domain;

/// <summary>
/// Calculates when a service could be performed (ADR 0004). A pure function: the same request always
/// gives the same slots. Slots are alternatives, each judged on its own, not a set to book together.
/// </summary>
/// <remarks>
/// A stretch with no free bench is as unusable as a closure, so it is removed from the open time once,
/// and a candidate fits exactly when it lies inside one remaining window.
/// </remarks>
public static class SlotGenerator
{
    public static IReadOnlyList<Slot> Generate(SlotRequest request)
    {
        Validate(request);

        var (firstBookable, lastBookable) = request.Policy.BookableDates(request.Now, request.Zone);
        var first = LocalDate.Max(request.From, firstBookable);
        var last = LocalDate.Min(request.To, lastBookable);
        var earliestStart = request.Now + request.Policy.MinimumNotice;
        var length = Duration.FromMinutes(request.ServiceMinutes);
        var full = FullStretches(request.Occupied, request.Capacity);

        var slots = new List<Slot>();
        for (var date = first; date <= last; date = date.PlusDays(1))
        {
            var offsets = OffsetsOn(date, request.Zone);

            // Hours and closures are local-clock rules, so they are combined before becoming instants.
            var openMinutes = Subtract(request.Hours.On(date.DayOfWeek), request.Closures, date);
            var open = ToWindows(openMinutes, date, offsets);
            var free = Subtract(open, full);

            // Windows and candidates are both in time order, so one cursor is enough.
            var window = 0;
            foreach (var start in CandidateStarts(date, offsets, request.Policy.StartSpacingMinutes))
            {
                while (window < free.Count && free[window].End <= start)
                {
                    window++;
                }

                if (window == free.Count)
                {
                    break;
                }

                if (start >= earliestStart && free[window].Start <= start && start + length <= free[window].End)
                {
                    slots.Add(new Slot(
                        start.InZone(request.Zone).ToOffsetDateTime(),
                        (start + length).InZone(request.Zone).ToOffsetDateTime()));
                }
            }
        }

        // A clock change across midnight can interleave two dates, so the order is made explicit.
        return [.. slots.OrderBy(s => s.Start.ToInstant())];
    }

    /// <summary>What an appointment now conflicts with. Judged by the same rules as slots.</summary>
    internal static (bool IsOutsideHours, bool IsClosed, bool IsOverCapacity) Conflicts(
        Interval appointment, DateTimeZone zone, WeeklyHours hours, IReadOnlyCollection<Closure> closures, int capacity,
        IReadOnlyCollection<Interval> occupied)
    {
        var first = appointment.Start.InZone(zone).Date;
        var opening = ToWindows(hours.On(first.DayOfWeek), first, OffsetsOn(first, zone));
        var isClosed = false;
        for (var date = first; date <= appointment.End.InZone(zone).Date; date = date.PlusDays(1))
        {
            var closed = ToWindows(closures.Where(c => c.Covers(date)).Select(c => c.Minutes), date, OffsetsOn(date, zone));
            isClosed |= closed.Any(w => w.Overlaps(appointment));
        }

        return (
            !opening.Any(w => w.Start <= appointment.Start && appointment.End <= w.End),
            isClosed,
            FullStretches(occupied, capacity + 1).Any(w => w.Overlaps(appointment)));
    }

    /// <summary>
    /// Sweeps the bookings once and returns the stretches in which no bench is free, in time order.
    /// </summary>
    private static List<Window> FullStretches(IReadOnlyCollection<Interval> occupied, int capacity)
    {
        var events = new List<(Instant Time, int Change)>(occupied.Count * 2);
        foreach (var booking in occupied)
        {
            events.Add((booking.Start, +1));
            events.Add((booking.End, -1));
        }

        // Ends (-1) sort before starts (+1) at the same instant, because intervals are half-open.
        events.Sort();

        var full = new List<Window>();
        var inUse = 0;
        var fullSince = default(Instant);
        foreach (var (time, change) in events)
        {
            var wasFull = inUse >= capacity;
            inUse += change;
            var isFull = inUse >= capacity;

            if (!wasFull && isFull)
            {
                fullSince = time;
            }
            else if (wasFull && !isFull)
            {
                full.Add(new Window(fullSince, time));
            }
        }

        return full;
    }

    /// <summary>The weekday's local minutes with the union of the date's closures removed.</summary>
    private static IEnumerable<MinuteRange> Subtract(
        IEnumerable<MinuteRange> periods, IReadOnlyCollection<Closure> closures, LocalDate date)
    {
        var closed = closures.Where(c => c.Covers(date)).Select(c => c.Minutes).OrderBy(c => c.Start).ToList();
        foreach (var period in periods)
        {
            var start = period.Start;
            foreach (var closure in closed)
            {
                if (closure.Start > start)
                {
                    var end = Math.Min(closure.Start, period.End);
                    if (start < end)
                    {
                        yield return new MinuteRange(start, end);
                    }
                }

                start = Math.Max(start, closure.End);
            }

            if (start < period.End)
            {
                yield return new MinuteRange(start, period.End);
            }
        }
    }

    /// <summary>
    /// Applies the local-clock rule literally: each constant-offset part of the day contributes the
    /// instants whose local time is in a range. Skipped times give nothing and repeated times give two.
    /// </summary>
    private static List<Window> ToWindows(IEnumerable<MinuteRange> ranges, LocalDate date, List<ZoneInterval> offsets)
    {
        var all = ranges.ToList();
        var pieces = new List<Window>();
        foreach (var part in offsets)
        {
            foreach (var range in all)
            {
                var start = Instant.Max(ToInstant(date, range.Start, part), StartOf(part));
                var end = Instant.Min(ToInstant(date, range.End, part), EndOf(part));
                if (start < end)
                {
                    pieces.Add(new Window(start, end));
                }
            }
        }

        // A clock change inside open time cuts it into touching pieces; no closed instant lies between
        // them, so they are one window.
        var windows = new List<Window>();
        foreach (var piece in pieces)
        {
            if (windows.Count > 0 && windows[^1].End == piece.Start)
            {
                windows[^1] = new Window(windows[^1].Start, piece.End);
            }
            else
            {
                windows.Add(piece);
            }
        }

        return windows;
    }

    /// <summary>Open windows minus full stretches. Both are in time order.</summary>
    private static List<Window> Subtract(List<Window> open, List<Window> full)
    {
        var free = new List<Window>();
        var next = 0;
        foreach (var window in open)
        {
            while (next < full.Count && full[next].End <= window.Start)
            {
                next++;
            }

            var start = window.Start;
            for (var i = next; i < full.Count && full[i].Start < window.End; i++)
            {
                if (start < full[i].Start)
                {
                    free.Add(new Window(start, full[i].Start));
                }

                start = full[i].End;
            }

            if (start < window.End)
            {
                free.Add(new Window(start, window.End));
            }
        }

        return free;
    }

    private static IEnumerable<Instant> CandidateStarts(LocalDate date, List<ZoneInterval> offsets, int spacing)
    {
        foreach (var part in offsets)
        {
            for (var minute = 0; minute < WeeklyHours.MinutesPerDay; minute += spacing)
            {
                var start = ToInstant(date, minute, part);
                if (part.Contains(start))
                {
                    yield return start;
                }
            }
        }
    }

    /// <summary>The constant-offset parts of the zone's history that could contain this local date.</summary>
    private static List<ZoneInterval> OffsetsOn(LocalDate date, DateTimeZone zone)
    {
        var from = date.AtMidnight().WithOffset(Offset.MaxValue).ToInstant();
        var to = date.PlusDays(1).AtMidnight().WithOffset(Offset.MinValue).ToInstant();
        return [.. zone.GetZoneIntervals(from, to)];
    }

    private static Instant ToInstant(LocalDate date, int minute, ZoneInterval part) =>
        date.AtMidnight().PlusMinutes(minute).WithOffset(part.WallOffset).ToInstant();

    private static Instant StartOf(ZoneInterval part) => part.HasStart ? part.Start : Instant.MinValue;

    private static Instant EndOf(ZoneInterval part) => part.HasEnd ? part.End : Instant.MaxValue;

    private static void Validate(SlotRequest request)
    {
        if (request.ServiceMinutes <= 0)
        {
            throw new ArgumentException("Service duration must be a positive number of minutes.", nameof(request));
        }

        if (request.Capacity <= 0)
        {
            throw new ArgumentException("Capacity must be a positive whole number.", nameof(request));
        }

        if (request.Policy.StartSpacingMinutes is <= 0 or > 60 || 60 % request.Policy.StartSpacingMinutes != 0)
        {
            throw new ArgumentException("Start spacing must divide an hour.", nameof(request));
        }

        if (request.Policy.MinimumNotice < Duration.Zero || request.Policy.HorizonDates <= 0)
        {
            throw new ArgumentException("Notice must not be negative and the horizon must be positive.", nameof(request));
        }

        if (request.To < request.From)
        {
            throw new ArgumentException("The last date must not be before the first.", nameof(request));
        }

        if (request.Occupied.Any(i => !i.HasStart || !i.HasEnd || i.Duration <= Duration.Zero))
        {
            throw new ArgumentException("Occupied intervals must have a start before their end.", nameof(request));
        }
    }

    private readonly record struct Window(Instant Start, Instant End)
    {
        public bool Overlaps(Interval interval) => Start < interval.End && interval.Start < End;
    }
}
