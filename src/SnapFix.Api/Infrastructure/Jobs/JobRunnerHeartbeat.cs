using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>One lane of this process, as the owner's status shows it (ADR 0020).</summary>
/// <param name="Lane">The lane.</param>
/// <param name="IsStuck">A loop has been on one job well past its timeout: its handler ignores cancellation.</param>
/// <param name="BusySince">When the lane's longest-running job began, if a loop is running one.</param>
public sealed record LaneState(JobLane Lane, bool IsStuck, DateTimeOffset? BusySince);

/// <summary>
/// What each runner loop of this process is doing, kept in memory. A loop that stays on one job far past its timeout is
/// stuck: its handler ignores cancellation (ADR 0005), and the runner already logs an error while it is overdue. This only
/// reports it, on the owner's status. It never fails the readiness check: that would affect Docker's health and the
/// upgrade script, and restarting would abandon a handler whose effects might then run twice.
/// </summary>
public sealed class JobRunnerHeartbeat(TimeProvider time, IOptions<JobOptions> options)
{
    /// <summary>On top of twice the handler's timeout: the claim and the final writes.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<(JobLane Lane, int Slot), DateTimeOffset?> _busySince = new();

    /// <summary>The loop is about to claim and run a job.</summary>
    public void Busy(JobLane lane, int slot) => _busySince[(lane, slot)] = time.GetUtcNow();

    /// <summary>The loop finished its job, or found none.</summary>
    public void Idle(JobLane lane, int slot) => _busySince[(lane, slot)] = null;

    /// <summary>The lanes that have loops in this process.</summary>
    public IReadOnlyList<LaneState> Lanes()
    {
        var now = time.GetUtcNow();
        return
        [
            .. _busySince.GroupBy(entry => entry.Key.Lane).OrderBy(lane => lane.Key).Select(lane =>
            {
                var oldest = lane.Min(entry => entry.Value);
                var limit = 2 * options.Value.For(lane.Key).HandlerTimeout + Margin;
                return new LaneState(lane.Key, oldest is { } since && now - since > limit, oldest);
            }),
        ];
    }
}
