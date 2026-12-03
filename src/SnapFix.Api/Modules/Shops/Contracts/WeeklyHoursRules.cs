using System.Globalization;

namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>
/// What a valid week is. Shops applies this when saving; Scheduling applies the same rules to its
/// input, so there is one definition and the dependency stays Scheduling -> Shops.Contracts.
/// </summary>
public static class WeeklyHoursRules
{
    public const int MinutesPerDay = 1440;
    public const int MaxPeriodsPerDay = 4;

    /// <summary>Every problem with the week, or an empty list.</summary>
    public static IReadOnlyList<string> Problems(IReadOnlyCollection<WeeklyPeriod?> periods)
    {
        var problems = new List<string>();
        var valid = new List<WeeklyPeriod>();
        foreach (var period in periods)
        {
            if (period is null || period.Weekday is < 1 or > 7)
            {
                problems.Add("Each period needs a weekday from 1 (Monday) to 7 (Sunday).");
            }
            else if (!IsValidRange(period.OpensMinute, period.ClosesMinute))
            {
                problems.Add($"{DayName(period.Weekday)}: a period must open before it closes, within one day. "
                             + "24:00 is valid only as the closing time.");
            }
            else
            {
                valid.Add(period);
            }
        }

        foreach (var day in valid.GroupBy(p => p.Weekday).OrderBy(d => d.Key))
        {
            if (day.Count() > MaxPeriodsPerDay)
            {
                problems.Add($"{DayName(day.Key)}: at most {MaxPeriodsPerDay} periods are allowed.");
            }

            var sorted = day.OrderBy(p => p.OpensMinute).ThenBy(p => p.ClosesMinute).ToList();
            foreach (var (earlier, later) in sorted.Zip(sorted.Skip(1)))
            {
                if (later.OpensMinute < earlier.ClosesMinute)
                {
                    problems.Add($"{DayName(day.Key)}: periods are overlapping.");
                }
                else if (later.OpensMinute == earlier.ClosesMinute)
                {
                    problems.Add($"{DayName(day.Key)}: periods are touching; combine them into one.");
                }
            }
        }

        return [.. problems.Distinct()];
    }

    /// <summary>A half-open range of minutes within one local date. 1440 is valid only as an end.</summary>
    public static bool IsValidRange(int start, int end) =>
        start is >= 0 and < MinutesPerDay && end is >= 1 and <= MinutesPerDay && start < end;

    private static string DayName(int isoWeekday) =>
        CultureInfo.InvariantCulture.DateTimeFormat.GetDayName((DayOfWeek)(isoWeekday % 7));
}
