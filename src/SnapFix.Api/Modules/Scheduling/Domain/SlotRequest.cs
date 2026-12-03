using NodaTime;

namespace SnapFix.Api.Modules.Scheduling.Domain;

/// <summary>Everything the slot generator needs. It reads no clock, database or configuration of its own.</summary>
public sealed record SlotRequest
{
    public required DateTimeZone Zone { get; init; }

    public required WeeklyHours Hours { get; init; }

    public required IReadOnlyCollection<Closure> Closures { get; init; }

    /// <summary>How long one bench is occupied, in elapsed time.</summary>
    public required int ServiceMinutes { get; init; }

    /// <summary>How many benches can be occupied at once.</summary>
    public required int Capacity { get; init; }

    /// <summary>When benches are already occupied. Empty in production until Milestone 4.</summary>
    public required IReadOnlyCollection<Interval> Occupied { get; init; }

    public required Instant Now { get; init; }

    /// <summary>First shop-local date wanted, inclusive.</summary>
    public required LocalDate From { get; init; }

    /// <summary>Last shop-local date wanted, inclusive.</summary>
    public required LocalDate To { get; init; }

    public required SlotPolicy Policy { get; init; }
}

/// <summary>One possible repair, <c>[Start, End)</c>, with the shop's UTC offset at each end.</summary>
public readonly record struct Slot(OffsetDateTime Start, OffsetDateTime End);
