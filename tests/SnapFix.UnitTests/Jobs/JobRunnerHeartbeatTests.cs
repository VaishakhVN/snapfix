using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Jobs;

namespace SnapFix.UnitTests.Jobs;

/// <summary>A lane is reported stuck only when a loop stays on one job far past its timeout (ADR 0020).</summary>
public sealed class JobRunnerHeartbeatTests
{
    private readonly ManualTime _time = new();
    private readonly JobRunnerHeartbeat _heartbeat;

    public JobRunnerHeartbeatTests() => _heartbeat = new JobRunnerHeartbeat(_time, Options.Create(new JobOptions()));

    // Delivery: twice its 30 s timeout, plus 30 s.
    private static readonly TimeSpan DeliveryLimit = TimeSpan.FromSeconds(90);

    [Fact]
    public void An_idle_or_newly_busy_lane_is_not_stuck()
    {
        _heartbeat.Idle(JobLane.Delivery, 0);
        _heartbeat.Busy(JobLane.Assistant, 0);

        var lanes = _heartbeat.Lanes();

        Assert.Equal([JobLane.Delivery, JobLane.Assistant], lanes.Select(l => l.Lane));
        Assert.All(lanes, l => Assert.False(l.IsStuck));
        Assert.Null(lanes[0].BusySince);
        Assert.Equal(_time.Now, lanes[1].BusySince);
    }

    [Fact]
    public void A_loop_on_one_job_past_the_limit_is_stuck_and_recovers_when_it_finishes()
    {
        _heartbeat.Busy(JobLane.Delivery, 0);
        _time.Advance(DeliveryLimit);
        Assert.False(_heartbeat.Lanes().Single().IsStuck);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_heartbeat.Lanes().Single().IsStuck);

        _heartbeat.Idle(JobLane.Delivery, 0);
        Assert.False(_heartbeat.Lanes().Single().IsStuck);
    }

    [Fact]
    public void The_assistant_lane_has_its_own_limit_and_reports_its_oldest_slot()
    {
        var started = _time.Now;
        _heartbeat.Busy(JobLane.Assistant, 0);
        _time.Advance(TimeSpan.FromSeconds(100));
        _heartbeat.Busy(JobLane.Assistant, 1);

        // 2 × 75 s + 30 s = 180 s, from the older slot.
        _time.Advance(TimeSpan.FromSeconds(80));
        var lane = _heartbeat.Lanes().Single();
        Assert.False(lane.IsStuck);
        Assert.Equal(started, lane.BusySince);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_heartbeat.Lanes().Single().IsStuck);
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan by) => Now += by;
    }
}
