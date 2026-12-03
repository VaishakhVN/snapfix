namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>The retry rules of ADR 0005, section 6.</summary>
public static class JobPolicy
{
    public const int MaxAttempts = 5;

    private static readonly TimeSpan[] Delays =
        [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10)];

    /// <summary>How long to wait after a failed attempt. After the last one there is nothing to wait for.</summary>
    public static TimeSpan DelayAfter(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(attempt, MaxAttempts);
        return attempt == MaxAttempts ? TimeSpan.Zero : Delays[attempt - 1];
    }
}
