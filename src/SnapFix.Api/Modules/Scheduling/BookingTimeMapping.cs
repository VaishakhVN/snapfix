using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.Api.Modules.Scheduling;

internal static class BookingTimeMapping
{
    /// <summary>With the offsets that were recorded.</summary>
    public static BookingInterval ToInterval(this BookingTime time) => new(
        time.StartsAt.ToOffset(TimeSpan.FromSeconds(time.StartOffsetSeconds)),
        time.EndsAt.ToOffset(TimeSpan.FromSeconds(time.EndOffsetSeconds)),
        time.TimeZone);
}
