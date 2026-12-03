using NodaTime;

namespace SnapFix.Api.Modules.Scheduling.Domain;

/// <summary>
/// One opening period on a weekday, in minutes after local midnight. Half-open: the shop is open from
/// <see cref="OpensMinute"/> up to, but not including, <see cref="ClosesMinute"/>. 1440 means 24:00.
/// </summary>
public sealed record OpeningPeriod(IsoDayOfWeek Day, int OpensMinute, int ClosesMinute);

/// <summary>A valid week of opening periods. A weekday without periods is closed.</summary>
public sealed class WeeklyHours
{
    public const int MinutesPerDay = 1440;
    public const int MaxPeriodsPerDay = 4;

    private readonly ILookup<IsoDayOfWeek, MinuteRange> _byDay;

    private WeeklyHours(ILookup<IsoDayOfWeek, MinuteRange> byDay) => _byDay = byDay;

    public static WeeklyHours Create(IEnumerable<OpeningPeriod> periods)
    {
        var sorted = periods.OrderBy(p => p.Day).ThenBy(p => p.OpensMinute).ToList();

        foreach (var period in sorted)
        {
            if (period.Day is < IsoDayOfWeek.Monday or > IsoDayOfWeek.Sunday)
            {
                throw new ArgumentException($"'{period.Day}' is not a weekday.", nameof(periods));
            }

            MinuteRange.Validate(period.OpensMinute, period.ClosesMinute, nameof(periods));
        }

        foreach (var day in sorted.GroupBy(p => p.Day))
        {
            if (day.Count() > MaxPeriodsPerDay)
            {
                throw new ArgumentException($"{day.Key} has more than {MaxPeriodsPerDay} periods.", nameof(periods));
            }

            foreach (var (earlier, later) in day.Zip(day.Skip(1)))
            {
                if (later.OpensMinute < earlier.ClosesMinute)
                {
                    throw new ArgumentException($"{day.Key} has overlapping periods.", nameof(periods));
                }

                if (later.OpensMinute == earlier.ClosesMinute)
                {
                    throw new ArgumentException(
                        $"{day.Key} has touching periods; combine them into one.", nameof(periods));
                }
            }
        }

        return new WeeklyHours(sorted.ToLookup(p => p.Day, p => new MinuteRange(p.OpensMinute, p.ClosesMinute)));
    }

    /// <summary>The weekday's periods, earliest first.</summary>
    internal IEnumerable<MinuteRange> On(IsoDayOfWeek day) => _byDay[day];
}

/// <summary>A half-open range of local minutes within one date.</summary>
internal readonly record struct MinuteRange(int Start, int End)
{
    /// <summary>24:00 (1440) is valid only as an end.</summary>
    public static void Validate(int start, int end, string parameter)
    {
        if (start is < 0 or >= WeeklyHours.MinutesPerDay || end is < 1 or > WeeklyHours.MinutesPerDay || start >= end)
        {
            throw new ArgumentException($"Minutes {start}-{end} are not a valid range within one day.", parameter);
        }
    }
}
