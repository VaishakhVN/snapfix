namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>Timing from ADR 0005, section 6. Configurable so that crash tests need not wait a minute.</summary>
public sealed class JobOptions
{
    public const string SectionName = "Jobs";

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan HandlerTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A handler must be stopped and its job released well before the lease can be taken over, polling must not
    /// flood the database, and no value may be too long for a timer or for recovering from a crash.
    /// </summary>
    public bool IsValid =>
        IsBetween(PollInterval, TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(1))
        && IsBetween(HandlerTimeout, TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(5))
        && IsBetween(Lease, 2 * HandlerTimeout, TimeSpan.FromMinutes(15));

    private static bool IsBetween(TimeSpan value, TimeSpan min, TimeSpan max) => value >= min && value <= max;
}
