using NodaTime;

namespace SnapFix.Api.Modules.Scheduling.Domain;

/// <summary>Time the shop is closed, in local dates and times. Closures only remove availability.</summary>
public sealed class Closure
{
    public const int MaxDates = 366;

    private readonly LocalDate _first;
    private readonly LocalDate _last;
    private readonly MinuteRange _minutes;

    private Closure(LocalDate first, LocalDate last, MinuteRange minutes)
    {
        _first = first;
        _last = last;
        _minutes = minutes;
    }

    /// <summary>Closed on every date from <paramref name="first"/> to <paramref name="last"/>, both included.</summary>
    public static Closure AllDay(LocalDate first, LocalDate last)
    {
        if (last < first || Period.DaysBetween(first, last) >= MaxDates)
        {
            throw new ArgumentException($"A closure must cover 1-{MaxDates} dates in order.", nameof(last));
        }

        return new Closure(first, last, new MinuteRange(0, WeeklyHours.MinutesPerDay));
    }

    /// <summary>Closed for part of one date.</summary>
    public static Closure Partial(LocalDate date, int startMinute, int endMinute)
    {
        MinuteRange.Validate(startMinute, endMinute, nameof(endMinute));
        return new Closure(date, date, new MinuteRange(startMinute, endMinute));
    }

    internal bool Covers(LocalDate date) => _first <= date && date <= _last;

    internal MinuteRange Minutes => _minutes;
}
