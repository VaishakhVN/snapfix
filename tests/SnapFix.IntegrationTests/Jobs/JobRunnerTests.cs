using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Jobs;

/// <summary>What happens around a handler: success, failure, timeout, shutdown and losing the lease.</summary>
public sealed class JobRunnerTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_successful_job_and_its_final_writes_are_saved_once()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();

        Assert.True(await jobs.Runner.RunNextAsync(Ct));
        Assert.False(await jobs.Runner.RunNextAsync(Ct));

        Assert.Equal(new JobRow("Succeeded", 1, false, true, 0), await jobs.ReadAsync(id) with { DueInSeconds = 0 });
        Assert.Equal(2, await jobs.CapacityAsync());
        Assert.Equal((1, 0), (jobs.Probe.Handled, jobs.Probe.DeadLettered));
    }

    [Fact]
    public async Task The_final_writes_see_only_the_jobs_own_shop()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var other = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await jobs.EnqueueAsync(tenantId: other.TenantId);
        var seen = new List<Guid>();
        jobs.Probe.OnComplete = async (job, db, ct) =>
        {
            Assert.Equal(other.TenantId, job.TenantId);
            // Past the EF filter, so only row-level security is left.
            seen.AddRange(await db.Database.SqlQuery<Guid>($"SELECT tenant_id AS \"Value\" FROM shop_profiles").ToListAsync(ct));
        };

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        Assert.Equal([other.TenantId], seen);
        Assert.Equal(1, await jobs.CapacityAsync()); // this harness's own shop is untouched
    }

    [Fact]
    public async Task A_failing_job_is_retried_with_each_delay_then_dead_lettered()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        jobs.Probe.OnHandle = (_, _, _) => throw new InvalidOperationException("deliberate");

        foreach (var (attempt, delay) in new[] { (1, 10), (2, 30), (3, 120), (4, 600), (5, 0) })
        {
            Assert.True(await jobs.Runner.RunNextAsync(Ct));
            var row = await jobs.ReadAsync(id);
            Assert.Equal(("Pending", attempt, false), (row.Status, row.Attempts, row.HasLease));
            Assert.InRange(row.DueInSeconds, delay - 9, delay);
            if (delay > 0)
            {
                Assert.False(await jobs.Runner.RunNextAsync(Ct)); // not early
            }

            await jobs.MakeDueAsync(id);
        }

        Assert.Equal(0, jobs.Probe.DeadLettered);
        Assert.True(await jobs.Runner.RunNextAsync(Ct));
        Assert.False(await jobs.Runner.RunNextAsync(Ct));

        Assert.Equal(new JobRow("Dead", 5, false, true, 0), await jobs.ReadAsync(id) with { DueInSeconds = 0 });
        Assert.Equal((5, 1), (jobs.Probe.Handled, jobs.Probe.DeadLettered));
        Assert.Equal(11, await jobs.CapacityAsync()); // only the dead-letter writes
    }

    [Fact]
    public async Task A_retry_can_succeed()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        jobs.Probe.OnHandle = (job, _, _) =>
            job.Attempt < 3 ? throw new InvalidOperationException("deliberate") : Task.CompletedTask;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.True(await jobs.Runner.RunNextAsync(Ct));
            await jobs.MakeDueAsync(id);
        }

        Assert.Equal("Succeeded", (await jobs.ReadAsync(id)).Status);
        Assert.Equal(2, await jobs.CapacityAsync());
    }

    [Fact]
    public async Task Final_writes_that_fail_are_rolled_back_with_the_status()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        jobs.Probe.OnComplete = (_, _, _) => throw new InvalidOperationException("deliberate");

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        var row = await jobs.ReadAsync(id);
        Assert.Equal(("Pending", 1), (row.Status, row.Attempts));
        Assert.Equal(1, await jobs.CapacityAsync());
    }

    [Fact]
    public async Task A_job_that_crashed_every_time_is_dead_lettered_without_another_attempt()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        await CrashEveryAttemptAsync(jobs, id);

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        Assert.Equal("Dead", (await jobs.ReadAsync(id)).Status);
        Assert.Equal((0, 1), (jobs.Probe.Handled, jobs.Probe.DeadLettered));
        Assert.Equal(11, await jobs.CapacityAsync());
    }

    [Fact]
    public async Task A_dead_letter_that_fails_is_tried_again_until_the_outcome_is_recorded()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        await CrashEveryAttemptAsync(jobs, id);

        jobs.Probe.OnDeadLetter = (_, _, _) => throw new InvalidOperationException("deliberate");
        Assert.True(await jobs.Runner.RunNextAsync(Ct));
        var row = await jobs.ReadAsync(id);
        Assert.Equal(("Pending", 5), (row.Status, row.Attempts));
        Assert.InRange(row.DueInSeconds, 50, 60);
        Assert.Single(jobs.Logs.Errors, e => e.Contains("is being dead-lettered", StringComparison.Ordinal));
        Assert.Single(jobs.Logs.Errors, e =>
            e.Contains("could not be dead-lettered", StringComparison.Ordinal) && e.Contains($"{id}", StringComparison.Ordinal));

        // Hours later it is tried less often.
        await jobs.AgeAsync(id, minutes: 600);
        await jobs.MakeDueAsync(id);
        Assert.True(await jobs.Runner.RunNextAsync(Ct));
        Assert.InRange((await jobs.ReadAsync(id)).DueInSeconds, 590, 600);

        jobs.Probe.OnDeadLetter = (_, _, _) => Task.CompletedTask;
        await jobs.MakeDueAsync(id);
        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        Assert.Equal("Dead", (await jobs.ReadAsync(id)).Status);
        Assert.Equal((0, 3), (jobs.Probe.Handled, jobs.Probe.DeadLettered));
        Assert.Equal(11, await jobs.CapacityAsync());
    }

    [Fact]
    public async Task A_runner_that_lost_its_lease_writes_nothing()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        ClaimedJob? takeover = null;
        jobs.Probe.OnHandle = async (_, _, _) =>
        {
            await jobs.ExpireLeaseAsync(id);
            takeover = await jobs.ClaimAsync();
        };

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        Assert.Equal(1, await jobs.CapacityAsync());
        var row = await jobs.ReadAsync(id);
        Assert.Equal(("Running", 2), (row.Status, row.Attempts));
        Assert.True(await jobs.FinishAsync(takeover!));
    }

    [Fact]
    public async Task A_runner_that_fails_after_losing_its_lease_does_not_release_the_job()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        ClaimedJob? takeover = null;
        jobs.Probe.OnHandle = async (_, _, _) =>
        {
            await jobs.ExpireLeaseAsync(id);
            takeover = await jobs.ClaimAsync();
            throw new InvalidOperationException("deliberate");
        };

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        Assert.Equal("Running", (await jobs.ReadAsync(id)).Status);
        Assert.True(await jobs.FinishAsync(takeover!));
    }

    [Fact]
    public async Task A_job_cannot_be_taken_over_while_its_final_writes_run()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        jobs.Probe.OnHandle = (_, _, _) => jobs.ExpireLeaseAsync(id);
        var taken = false;
        jobs.Probe.OnComplete = async (_, _, _) =>
            taken = await jobs.ClaimAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct) is not null;

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        Assert.False(taken);
        Assert.Equal("Succeeded", (await jobs.ReadAsync(id)).Status);
        Assert.Equal(2, await jobs.CapacityAsync());
    }

    [Fact]
    public async Task A_handler_that_takes_too_long_is_stopped_and_retried()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture, o => o.HandlerTimeout = TimeSpan.FromMilliseconds(200));
        var id = await jobs.EnqueueAsync();
        jobs.Probe.OnHandle = (_, _, ct) => Task.Delay(TimeSpan.FromMinutes(1), ct);

        Assert.True(await jobs.Runner.RunNextAsync(Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct));

        var row = await jobs.ReadAsync(id);
        Assert.Equal(("Pending", 1, false), (row.Status, row.Attempts, row.HasLease));
        Assert.InRange(row.DueInSeconds, 1, 10);
    }

    [Fact]
    public async Task A_dead_letter_that_keeps_failing_holds_back_only_its_own_ordering_key()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var key = Guid.NewGuid();
        var stuck = await jobs.EnqueueAsync(key);
        var held = await jobs.EnqueueAsync(key);
        await CrashEveryAttemptAsync(jobs, stuck);
        jobs.Probe.OnDeadLetter = (_, _, _) => throw new InvalidOperationException("deliberate");
        Assert.True(await jobs.Runner.RunNextAsync(Ct));
        var other = await jobs.EnqueueAsync(Guid.NewGuid());

        Assert.True(await jobs.Runner.RunNextAsync(Ct));
        Assert.False(await jobs.Runner.RunNextAsync(Ct));
        Assert.Equal("Succeeded", (await jobs.ReadAsync(other)).Status);
        Assert.Equal(("Pending", 0), ((await jobs.ReadAsync(held)).Status, (await jobs.ReadAsync(held)).Attempts));

        // Once the cause is gone it recovers by itself, and the order is kept.
        jobs.Probe.OnDeadLetter = (_, _, _) => Task.CompletedTask;
        await jobs.MakeDueAsync(stuck);
        Assert.True(await jobs.Runner.RunNextAsync(Ct));
        Assert.Equal("Dead", (await jobs.ReadAsync(stuck)).Status);
        Assert.True(await jobs.Runner.RunNextAsync(Ct));
        Assert.Equal("Succeeded", (await jobs.ReadAsync(held)).Status);
    }

    [Fact]
    public async Task A_handler_that_ignores_its_timeout_is_reported_and_writes_nothing()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture, o => o.HandlerTimeout = TimeSpan.FromMilliseconds(200));
        var id = await jobs.EnqueueAsync();
        jobs.Probe.OnHandle = (_, _, _) => Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        var row = await jobs.ReadAsync(id);
        Assert.Equal(("Pending", 1), (row.Status, row.Attempts));
        Assert.Equal(1, await jobs.CapacityAsync());
        Assert.Contains(jobs.Logs.Errors, e => e.Contains("ignores its cancellation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_handler_that_ignores_its_timeout_until_another_runner_took_over_changes_nothing()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture, o => o.HandlerTimeout = TimeSpan.FromMilliseconds(200));
        var id = await jobs.EnqueueAsync();
        ClaimedJob? takeover = null;
        jobs.Probe.OnHandle = async (_, _, _) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(400), CancellationToken.None);
            await jobs.ExpireLeaseAsync(id);
            takeover = await jobs.ClaimAsync();
        };

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        Assert.Equal("Running", (await jobs.ReadAsync(id)).Status);
        Assert.Equal(1, await jobs.CapacityAsync());
        Assert.True(await jobs.FinishAsync(takeover!));
    }

    [Fact]
    public async Task Each_lane_claims_only_its_own_kinds_with_its_own_timing()
    {
        await using var jobs = await JobHarness.CreateAsync(
            fixture,
            o => o.Assistant = new LaneOptions { HandlerTimeout = TimeSpan.FromMilliseconds(200), Lease = TimeSpan.FromSeconds(7), Slots = 1 },
            (services, kind) => services
                .AddJobHandler<ProbeHandler>(kind, JobLane.Assistant)
                .AddJobHandler<ProbeHandler>($"{kind}-delivery"));
        var id = await jobs.EnqueueAsync();
        var leaseSeconds = 0.0;
        jobs.Probe.OnHandle = async (_, db, ct) =>
        {
            leaseSeconds = await db.Database.SqlQuery<double>(
                $"SELECT extract(epoch FROM lease_expires_at - clock_timestamp())::float8 AS \"Value\" FROM jobs WHERE id = {id}")
                .SingleAsync(ct);
            await Task.Delay(Timeout.Infinite, ct);
        };

        Assert.False(await jobs.Runner.RunNextAsync(JobLane.Delivery, Ct));
        Assert.Equal(("Pending", 0), ((await jobs.ReadAsync(id)).Status, (await jobs.ReadAsync(id)).Attempts));

        Assert.True(await jobs.Runner.RunNextAsync(JobLane.Assistant, Ct));
        Assert.InRange(leaseSeconds, 5, 7); // the lane's lease, not the delivery lane's 60 s
        var row = await jobs.ReadAsync(id);
        Assert.Equal(("Pending", 1), (row.Status, row.Attempts)); // stopped after the lane's 200 ms, not 30 s
    }

    [Fact]
    public async Task A_handler_that_respects_its_timeout_is_not_reported()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        await jobs.EnqueueAsync();

        Assert.True(await jobs.Runner.RunNextAsync(Ct));

        Assert.Empty(jobs.Logs.Errors);
    }

    [Fact]
    public async Task Repeated_shutdowns_hand_the_job_over_at_once_without_using_attempts()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();

        for (var shutdown = 1; shutdown <= JobPolicy.MaxAttempts + 2; shutdown++)
        {
            await RunUntilShutdownAsync(jobs, ct => Task.Delay(TimeSpan.FromMinutes(1), ct));
            var row = await jobs.ReadAsync(id);
            Assert.Equal(("Pending", 0, false), (row.Status, row.Attempts, row.HasLease));
        }

        jobs.Probe.OnHandle = (_, _, _) => Task.CompletedTask;
        Assert.True(await jobs.Runner.RunNextAsync(Ct)); // due at once
        Assert.Equal(("Succeeded", 1), ((await jobs.ReadAsync(id)).Status, (await jobs.ReadAsync(id)).Attempts));
        Assert.Equal(0, jobs.Probe.DeadLettered);
    }

    [Fact]
    public async Task An_error_during_a_shutdown_still_uses_an_attempt()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();

        await RunUntilShutdownAsync(jobs, _ => throw new InvalidOperationException("deliberate"));

        var row = await jobs.ReadAsync(id);
        Assert.Equal(("Pending", 1), (row.Status, row.Attempts));
        Assert.InRange(row.DueInSeconds, 1, 10);
    }

    [Fact]
    public async Task A_timeout_followed_by_a_shutdown_still_uses_an_attempt()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture, o => o.HandlerTimeout = TimeSpan.FromMilliseconds(200));
        var id = await jobs.EnqueueAsync();
        using var stopping = new CancellationTokenSource();
        jobs.Probe.OnHandle = async (_, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await stopping.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };

        Assert.True(await jobs.Runner.RunNextAsync(stopping.Token));

        Assert.Equal(("Pending", 1), ((await jobs.ReadAsync(id)).Status, (await jobs.ReadAsync(id)).Attempts));
    }

    [Fact]
    public async Task A_shutdown_while_dead_lettering_does_not_return_an_attempt()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        await CrashEveryAttemptAsync(jobs, id);
        using var stopping = new CancellationTokenSource();
        jobs.Probe.OnDeadLetter = async (_, _, ct) =>
        {
            await stopping.CancelAsync();
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        };

        Assert.True(await jobs.Runner.RunNextAsync(stopping.Token).WaitAsync(TimeSpan.FromSeconds(20), Ct));

        Assert.Equal(("Pending", 5), ((await jobs.ReadAsync(id)).Status, (await jobs.ReadAsync(id)).Attempts));
        Assert.True((await jobs.ClaimAsync())!.IsExhausted);
    }

    [Theory]
    [InlineData("Jobs:Lease", "00:00:59")]
    [InlineData("Jobs:HandlerTimeout", "60.00:00:00")]
    [InlineData("Jobs:PollInterval", "00:00:00.0000001")]
    public void The_api_refuses_to_start_with_unsafe_timing(string setting, string value)
    {
        using var api = new SnapFixApiFactory(
            fixture.AppConnectionString(), new Dictionary<string, string> { [setting] = value });

        Assert.Throws<OptionsValidationException>(() => api.Services);
    }

    [Fact]
    public async Task Runners_working_side_by_side_run_every_job_exactly_once()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        for (var i = 0; i < 30; i++)
        {
            await jobs.EnqueueAsync();
        }

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            // Limited, so that a job run twice fails the test instead of looping forever.
            for (var attempt = 0; attempt < 60; attempt++)
            {
                await jobs.Runner.RunNextAsync(Ct);
            }
        }, Ct)));

        Assert.Equal(30, jobs.Probe.Handled);
        Assert.Equal(31, await jobs.CapacityAsync());
    }

    [Fact]
    public async Task The_background_loop_survives_a_failing_database()
    {
        var scopes = new ThrowingScopeFactory();
        using var service = CreateService(scopes, [new JobHandlerRegistration("any", typeof(ProbeHandler))]);

        await service.StartAsync(Ct);
        await scopes.SeveralAttempts.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.False(service.ExecuteTask!.IsCompleted);
        await service.StopAsync(Ct);
        Assert.True(service.ExecuteTask.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task The_background_loop_does_not_poll_without_handlers()
    {
        var scopes = new ThrowingScopeFactory();
        using var service = CreateService(scopes, []);

        await service.StartAsync(Ct);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(0, scopes.Attempts);
        await service.StopAsync(Ct);
    }

    private static async Task CrashEveryAttemptAsync(JobHarness jobs, Guid id)
    {
        for (var attempt = 1; attempt <= JobPolicy.MaxAttempts; attempt++)
        {
            await jobs.ClaimAsync(); // a runner that never comes back
            await jobs.ExpireLeaseAsync(id);
        }
    }

    private static async Task RunUntilShutdownAsync(JobHarness jobs, Func<CancellationToken, Task> afterShutdown)
    {
        using var stopping = new CancellationTokenSource();
        jobs.Probe.OnHandle = async (_, _, ct) =>
        {
            await stopping.CancelAsync();
            await afterShutdown(ct);
        };
        Assert.True(await jobs.Runner.RunNextAsync(stopping.Token).WaitAsync(TimeSpan.FromSeconds(20), Ct));
    }

    private static JobRunnerService CreateService(
        IServiceScopeFactory scopes, IReadOnlyList<JobHandlerRegistration> registrations)
    {
        var registry = new JobHandlerRegistry(registrations);
        var options = Options.Create(new JobOptions { PollInterval = TimeSpan.FromMilliseconds(20) });
        return new JobRunnerService(
            new JobRunner(scopes, registry, options, NullLogger<JobRunner>.Instance),
            registry,
            options,
            new JobRunnerHeartbeat(TimeProvider.System, options),
            NullLogger<JobRunnerService>.Instance);
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        private readonly TaskCompletionSource _several = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _attempts;

        public int Attempts => _attempts;

        public Task SeveralAttempts => _several.Task;

        public IServiceScope CreateScope()
        {
            if (Interlocked.Increment(ref _attempts) == 3)
            {
                _several.SetResult();
            }

            throw new InvalidOperationException("The database is unavailable.");
        }
    }
}
