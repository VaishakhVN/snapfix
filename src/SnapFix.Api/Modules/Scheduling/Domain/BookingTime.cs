namespace SnapFix.Api.Modules.Scheduling.Domain;

/// <summary>
/// An exact interval, <c>[start, end)</c>, and the shop's clock for it at one moment. The instants decide; the zone and
/// offsets keep the local times that were seen, even if the zone or its rules change later.
/// </summary>
public sealed record BookingTime
{
    // For EF Core.
    private BookingTime()
    {
    }

    public BookingTime(Slot slot, string timeZone)
    {
        StartsAt = slot.Start.ToInstant().ToDateTimeOffset();
        EndsAt = slot.End.ToInstant().ToDateTimeOffset();
        TimeZone = timeZone;
        StartOffsetSeconds = slot.Start.Offset.Seconds;
        EndOffsetSeconds = slot.End.Offset.Seconds;
    }

    public DateTimeOffset StartsAt { get; private init; }

    public DateTimeOffset EndsAt { get; private init; }

    public string TimeZone { get; private init; } = string.Empty;

    public int StartOffsetSeconds { get; private init; }

    public int EndOffsetSeconds { get; private init; }
}
