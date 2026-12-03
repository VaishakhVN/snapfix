namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>What a valid closure is. Shared with Scheduling, like <see cref="WeeklyHoursRules"/>.</summary>
public static class ClosureRules
{
    public const int MaxDates = 366;
    public const int ReasonMaxLength = 200;

    /// <summary>
    /// Both dates are included. The calendar's two extreme dates are refused because PostgreSQL would
    /// store them as infinity.
    /// </summary>
    public static bool IsValidDateRange(DateOnly first, DateOnly last) =>
        first > DateOnly.MinValue
        && last < DateOnly.MaxValue
        && last >= first
        && last.DayNumber - first.DayNumber < MaxDates;

    /// <summary>The problems with each field, or an empty dictionary.</summary>
    public static Dictionary<string, string[]> Validate(
        DateOnly firstDate, DateOnly lastDate, int? startMinute, int? endMinute, string? reason)
    {
        var errors = new Dictionary<string, string[]>();
        if (!IsValidDateRange(firstDate, lastDate))
        {
            errors["lastDate"] = [$"A closure must cover 1-{MaxDates} dates, in order."];
        }

        if (startMinute is null != endMinute is null)
        {
            errors["endMinute"] = ["Give both a start and an end time, or neither for an all-day closure."];
        }
        else if (startMinute is { } start && endMinute is { } end)
        {
            if (!WeeklyHoursRules.IsValidRange(start, end))
            {
                errors["endMinute"] = ["A partial closure must start before it ends, within one day. "
                                       + "24:00 is valid only as the end."];
            }

            if (firstDate != lastDate)
            {
                errors["lastDate"] = ["A partial closure must be on one date."];
            }
        }

        if (NormalizeReason(reason) is { } text && (text.Length > ReasonMaxLength || text.Any(char.IsControl)))
        {
            errors["reason"] = [$"The reason must be at most {ReasonMaxLength} characters on one line."];
        }

        return errors;
    }

    /// <summary>Trimmed, or null when blank.</summary>
    public static string? NormalizeReason(string? reason) => string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
}
