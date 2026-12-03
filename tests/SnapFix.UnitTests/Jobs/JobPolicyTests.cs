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
    [InlineData(1, 30, 30)] // a handler could outlive its lease
    [InlineData(1, 0, 30)]
    [InlineData(0, 30, 60)]
    public void Unsafe_timing_is_invalid(int poll, int timeout, int lease) =>
        Assert.False(new JobOptions
        {
            PollInterval = TimeSpan.FromSeconds(poll),
            HandlerTimeout = TimeSpan.FromSeconds(timeout),
            Lease = TimeSpan.FromSeconds(lease),
        }.IsValid);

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
