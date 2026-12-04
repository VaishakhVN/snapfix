using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Jobs;

namespace SnapFix.UnitTests.Jobs;

public sealed class JobPolicyTests
{
    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 30)]
    [InlineData(3, 120)]
    [InlineData(4, 600)]
    [InlineData(5, 0)] // nothing to wait for: the job is dead-lettered next
    public void Each_failed_attempt_has_its_delay(int attempt, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), JobPolicy.DelayAfter(attempt));

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void There_is_no_delay_for_an_attempt_that_cannot_happen(int attempt) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => JobPolicy.DelayAfter(attempt));

    [Fact]
    public void The_default_timing_is_the_agreed_one()
    {
        var options = new JobOptions();

        Assert.Equal(TimeSpan.FromSeconds(1), options.PollInterval);
        Assert.Equal(TimeSpan.FromSeconds(60), options.Lease);
        Assert.Equal(TimeSpan.FromSeconds(30), options.HandlerTimeout);
        Assert.True(options.IsValid);
    }

    [Theory]
    [InlineData(1, 60)]
    [InlineData(15, 60)]
    [InlineData(30, 120)]
    [InlineData(150, 600)]
    [InlineData(100_000, 600)]
    public void A_failed_dead_letter_waits_longer_for_an_older_job(int ageMinutes, int seconds) =>
        Assert.Equal(
            TimeSpan.FromSeconds(seconds), JobPolicy.DelayAfterFailedDeadLetter(TimeSpan.FromMinutes(ageMinutes)));

    [Theory]
    [InlineData(1_000, 30_000, 59_999, false)] // a handler could still be releasing when its lease ends
    [InlineData(1_000, 30_000, 60_000, true)]
    [InlineData(1_000, 30_000, 900_000, true)]
    [InlineData(1_000, 30_000, 900_001, false)] // slow to recover from a crash
    [InlineData(1_000, 99, 60_000, false)]
    [InlineData(1_000, 100, 60_000, true)]
    [InlineData(1_000, 300_000, 600_000, true)]
    [InlineData(1_000, 300_001, 900_000, false)]
    [InlineData(99, 30_000, 60_000, false)] // would flood the database
    [InlineData(100, 30_000, 60_000, true)]
    [InlineData(60_000, 30_000, 60_000, true)]
    [InlineData(60_001, 30_000, 60_000, false)]
    [InlineData(1_000, -1, 60_000, false)]
    public void Only_safe_timing_is_valid(int poll, int timeout, int lease, bool valid) =>
        Assert.Equal(valid, new JobOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(poll),
            HandlerTimeout = TimeSpan.FromMilliseconds(timeout),
            Lease = TimeSpan.FromMilliseconds(lease),
        }.IsValid);

    [Fact]
    public void The_assistant_lane_has_its_own_agreed_timing()
    {
        var options = new JobOptions();

        Assert.Equal(TimeSpan.FromSeconds(75), options.For(JobLane.Assistant).HandlerTimeout);
        Assert.Equal(TimeSpan.FromSeconds(180), options.For(JobLane.Assistant).Lease);
        Assert.Equal(2, options.For(JobLane.Assistant).Slots);
        Assert.Equal(options.HandlerTimeout, options.For(JobLane.Delivery).HandlerTimeout);
        Assert.Equal(options.Lease, options.For(JobLane.Delivery).Lease);
        Assert.Equal(1, options.For(JobLane.Delivery).Slots);
    }

    [Theory]
    [InlineData(75_000, 150_000, 1, true)]
    [InlineData(75_000, 149_999, 2, false)] // a handler could still be releasing when its lease ends
    [InlineData(300_001, 900_000, 2, false)]
    [InlineData(75_000, 900_001, 2, false)]
    [InlineData(75_000, 180_000, 0, false)] // turns would never run
    [InlineData(75_000, 180_000, 8, true)]
    [InlineData(75_000, 180_000, 9, false)] // more connections than the pool is sized for
    public void Only_safe_assistant_timing_is_valid(int timeout, int lease, int slots, bool valid) =>
        Assert.Equal(valid, new JobOptions
        {
            Assistant = new LaneOptions
            {
                HandlerTimeout = TimeSpan.FromMilliseconds(timeout),
                Lease = TimeSpan.FromMilliseconds(lease),
                Slots = slots,
            },
        }.IsValid);

    [Fact]
    public void A_kind_runs_in_the_lane_it_was_registered_for()
    {
        using var services = new ServiceCollection()
            .AddJobHandler<Handler>("delivery")
            .AddJobHandler<Handler>("turn", JobLane.Assistant)
            .AddSingleton<JobHandlerRegistry>()
            .BuildServiceProvider();

        var registry = services.GetRequiredService<JobHandlerRegistry>();

        Assert.Equal(["delivery"], registry.KindsIn(JobLane.Delivery));
        Assert.Equal(["turn"], registry.KindsIn(JobLane.Assistant));
        Assert.Equal(JobLane.Assistant, registry.LaneOf("turn"));
        Assert.Equal(JobLane.Delivery, registry.LaneOf("delivery"));
    }

    [Fact]
    public void Two_handlers_for_one_kind_are_refused() =>
        Assert.Throws<ArgumentException>(() => new JobHandlerRegistry(
            [new JobHandlerRegistration("same", typeof(object)), new JobHandlerRegistration("same", typeof(string))]));

    [Fact]
    public void A_registered_handler_is_found_by_its_kind()
    {
        using var services = new ServiceCollection()
            .AddJobHandler<Handler>("probe")
            .AddSingleton<JobHandlerRegistry>()
            .BuildServiceProvider();

        var registry = services.GetRequiredService<JobHandlerRegistry>();

        Assert.Equal(["probe"], registry.Kinds);
        Assert.Equal(typeof(Handler), registry.HandlerType("probe"));
    }

    private sealed class Handler : IJobHandler
    {
        public Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken) =>
            Task.FromResult<JobCompletion>(_ => Task.CompletedTask);

        public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
            HandleAsync(job, cancellationToken);
    }
}
