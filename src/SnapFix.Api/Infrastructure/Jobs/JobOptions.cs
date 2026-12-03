namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>Timing from ADR 0005, section 6. Configurable so that crash tests need not wait a minute.</summary>
public sealed class JobOptions
{
    public const string SectionName = "Jobs";

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan HandlerTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A handler must be stopped before its lease can be taken over.</summary>
    public bool IsValid => PollInterval > TimeSpan.Zero && HandlerTimeout > TimeSpan.Zero && Lease > HandlerTimeout;
}
