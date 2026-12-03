using System.ComponentModel;

namespace SnapFix.Api.Modules.Scheduling.Contracts;

/// <summary>
/// Possible starts for one service. They reflect opening hours, closures and the service's duration, and
/// do not account for bookings. Each slot is an alternative, not part of a set to book together.
/// </summary>
public sealed record AvailabilityResponse(
    Guid ServiceId,
    [property: Description("The shop's IANA time zone. Every date and time here is in it.")] string TimeZone,
    [property: Description("First shop-local date asked for, inclusive.")] DateOnly From,
    [property: Description("Last shop-local date asked for, inclusive.")] DateOnly To,
    [property: Description("First bookable shop-local date: today. Earlier dates have no slots.")] DateOnly BookableFrom,
    [property: Description("Last bookable shop-local date, inclusive. Later dates have no slots.")] DateOnly BookableTo,
    [property: Description("In time order.")] IReadOnlyList<AvailableSlot> Slots);

public sealed record AvailableSlot(
    [property: Description("Shop-local start with its UTC offset. Show this local time as it is.")] DateTimeOffset Start,
    [property: Description("Shop-local end with its UTC offset. Show this local time as it is.")] DateTimeOffset End,
    [property: Description("The start's local time happens twice, so show its offset. True even if only one occurrence is offered.")] bool StartIsAmbiguous,
    [property: Description("The end's local time happens twice, so show its offset. Independent of the start.")] bool EndIsAmbiguous);
