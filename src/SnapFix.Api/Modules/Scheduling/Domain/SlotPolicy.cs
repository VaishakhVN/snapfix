using NodaTime;

namespace SnapFix.Api.Modules.Scheduling.Domain;

/// <summary>Rules for which starts are offered.</summary>
/// <param name="StartSpacingMinutes">Starts fall on multiples of this after local midnight; must divide an hour.</param>
/// <param name="MinimumNotice">Elapsed time between now and the earliest start, inclusive.</param>
/// <param name="HorizonDates">Bookable shop-local dates, counting today as the first.</param>
public sealed record SlotPolicy(int StartSpacingMinutes, Duration MinimumNotice, int HorizonDates)
{
    /// <summary>The fixed application-wide values (ADR 0004, unchanged by ADR 0006).</summary>
    public static SlotPolicy Default { get; } = new(15, Duration.FromHours(2), 30);

    /// <summary>The first and last bookable dates on the shop's own calendar.</summary>
    public (LocalDate First, LocalDate Last) BookableDates(Instant now, DateTimeZone zone)
    {
        var today = now.InZone(zone).Date;
        return (today, today.PlusDays(HorizonDates - 1));
    }
}
