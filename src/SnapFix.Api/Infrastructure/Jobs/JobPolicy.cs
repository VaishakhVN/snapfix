namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>The retry rules of ADR 0005, section 6.</summary>
public static class JobPolicy
{
    public const int MaxAttempts = 5;

    private static readonly TimeSpan MinDeadLetterDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxDeadLetterDelay = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan[] Delays =
        [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10)];

    /// <summary>How long to wait after a failed attempt. After the last one there is nothing to wait for.</summary>
    public static TimeSpan DelayAfter(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(attempt, MaxAttempts);
        return attempt == MaxAttempts ? TimeSpan.Zero : Delays[attempt - 1];
    }

    /// <summary>
    /// How long to wait after dead-lettering itself failed: longer for an older job, from 1 to 10 minutes. It
    /// never gives up, because later jobs with the same key must not run before this one's outcome is recorded.
    /// </summary>
    public static TimeSpan DelayAfterFailedDeadLetter(TimeSpan jobAge)
    {
        var delay = jobAge / 15;
        return delay < MinDeadLetterDelay ? MinDeadLetterDelay : delay > MaxDeadLetterDelay ? MaxDeadLetterDelay : delay;
    }
}
