namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>
/// Which runner loops may claim a kind of job (ADR 0007). Lanes do not wait for each other, so a slow model cannot hold
/// back a delivery.
/// </summary>
public enum JobLane
{
    /// <summary>Deliveries and housekeeping: short calls with their own timeouts. One loop per process.</summary>
    Delivery,

    /// <summary>Assistant turns, which may wait for a model. Their own loops, timeout and lease.</summary>
    Assistant,
}

/// <summary>The timing of one lane.</summary>
public sealed class LaneOptions
{
    public TimeSpan HandlerTimeout { get; set; }

    public TimeSpan Lease { get; set; }

    /// <summary>Loops per process, each running one job at a time.</summary>
    public int Slots { get; set; } = 1;
}

/// <summary>Timing from ADR 0005, section 6, and ADR 0007. Configurable so that crash tests need not wait a minute.</summary>
public sealed class JobOptions
{
    public const string SectionName = "Jobs";

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How often finished jobs past their retention are deleted (ADR 0020).</summary>
    public TimeSpan RetentionInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Of the delivery lane.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Of the delivery lane.</summary>
    public TimeSpan HandlerTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public LaneOptions Assistant { get; set; } = new()
    {
        HandlerTimeout = TimeSpan.FromSeconds(75),
        Lease = TimeSpan.FromSeconds(180),
        Slots = 2,
    };

    /// <summary>
    /// A handler must be stopped and its job released well before the lease can be taken over, polling must not
    /// flood the database, and no value may be too long for a timer or for recovering from a crash.
    /// </summary>
    public bool IsValid =>
        IsBetween(PollInterval, TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(1))
        && IsBetween(RetentionInterval, TimeSpan.FromMinutes(1), TimeSpan.FromDays(1))
        && IsValidTiming(HandlerTimeout, Lease)
        && IsValidTiming(Assistant.HandlerTimeout, Assistant.Lease)
        && Assistant.Slots is >= 1 and <= 8;

    public LaneOptions For(JobLane lane) => lane switch
    {
        JobLane.Delivery => new LaneOptions { HandlerTimeout = HandlerTimeout, Lease = Lease, Slots = 1 },
        JobLane.Assistant => Assistant,
        _ => throw new ArgumentOutOfRangeException(nameof(lane)),
    };

    private static bool IsValidTiming(TimeSpan timeout, TimeSpan lease) =>
        IsBetween(timeout, TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(5))
        && IsBetween(lease, 2 * timeout, TimeSpan.FromMinutes(15));

    private static bool IsBetween(TimeSpan value, TimeSpan min, TimeSpan max) => value >= min && value <= max;
}
