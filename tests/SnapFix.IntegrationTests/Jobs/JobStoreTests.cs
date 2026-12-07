using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Jobs;

/// <summary>Claiming, leases and order, against real PostgreSQL.</summary>
public sealed class JobStoreTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Simultaneous_claims_of_one_job_give_it_to_one_runner()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        for (var round = 0; round < 10; round++)
        {
            var id = await jobs.EnqueueAsync();

            var claims = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => jobs.ClaimAsync(), Ct)));

            Assert.Equal(id, Assert.Single(claims, c => c is not null)!.Id);
            Assert.Equal(1, (await jobs.ReadAsync(id)).Attempts);
        }
    }

    [Fact]
    public async Task Several_runners_drain_the_queue_without_sharing_a_job()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var expected = new List<Guid>();
        for (var i = 0; i < 40; i++)
        {
            expected.Add(await jobs.EnqueueAsync());
        }

        var claimed = new ConcurrentBag<Guid>();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            // A claim that loses a race can come back empty while jobs remain, so it asks again. The number of
            // claims is limited, so that a job handed out twice fails the test instead of looping forever.
            for (var attempt = 0; attempt < 90; attempt++)
            {
                if (await jobs.ClaimAsync() is { } job)
                {
                    claimed.Add(job.Id);
                }
            }
        }, Ct)));

        Assert.Equal(expected.Order(), claimed.Order());
    }

    [Fact]
    public async Task A_job_locked_by_another_runner_is_passed_over_without_waiting()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var locked = await jobs.EnqueueAsync();
        var free = await jobs.EnqueueAsync();
        await using var other = await jobs.OpenAsync();
        await other.ExecuteAsync("BEGIN", Ct);
        await other.ExecuteAsync($"SELECT 1 FROM jobs WHERE id = '{locked}' FOR UPDATE", Ct);

        var claimed = await jobs.ClaimAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(free, claimed!.Id);
    }

    [Fact]
    public async Task A_live_lease_protects_a_job_and_an_expired_one_does_not()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        var first = await jobs.ClaimAsync();
        Assert.Null(await jobs.ClaimAsync());

        await jobs.ExpireLeaseAsync(id);
        var second = await jobs.ClaimAsync();

        Assert.Equal(id, second!.Id);
        Assert.NotEqual(first!.LeaseToken, second.LeaseToken);
        Assert.Equal(2, second.Attempts); // the crash counted
        Assert.Null(await jobs.ClaimAsync());
    }

    [Fact]
    public async Task A_claim_lasts_the_agreed_lease()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        await jobs.ClaimAsync();

        await using var connection = await jobs.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT extract(epoch FROM lease_expires_at - clock_timestamp())::float8 FROM jobs WHERE id = '{id}'", connection);

        Assert.InRange((double)(await command.ExecuteScalarAsync(Ct))!, 40, 60);
    }

    [Fact]
    public async Task A_stale_token_changes_nothing()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        var stale = (await jobs.ClaimAsync())!;
        await jobs.ExpireLeaseAsync(id);
        var current = (await jobs.ClaimAsync())!;

        Assert.False(await jobs.FinishAsync(stale));
        Assert.False(await jobs.ReleaseAsync(stale, TimeSpan.Zero));
        Assert.Equal("Running", (await jobs.ReadAsync(id)).Status);

        Assert.True(await jobs.FinishAsync(current));
        Assert.False(await jobs.FinishAsync(current));
        Assert.False(await jobs.ReleaseAsync(current, TimeSpan.Zero));
        Assert.Equal("Succeeded", (await jobs.ReadAsync(id)).Status);
    }

    [Fact]
    public async Task A_job_is_not_claimed_before_it_is_due()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync(delay: TimeSpan.FromHours(1));
        Assert.Null(await jobs.ClaimAsync());
        Assert.InRange((await jobs.ReadAsync(id)).DueInSeconds, 3500, 3600);

        await jobs.MakeDueAsync(id);

        Assert.Equal(id, (await jobs.ClaimAsync())!.Id);
    }

    [Fact]
    public async Task A_kind_this_process_cannot_handle_is_left_in_the_queue()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();

        Assert.Null(await jobs.ClaimAsync(kind: "another-kind"));

        var row = await jobs.ReadAsync(id);
        Assert.Equal(("Pending", 0), (row.Status, row.Attempts));
    }

    [Fact]
    public async Task A_job_whose_last_attempt_crashed_can_only_be_dead_lettered()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        for (var attempt = 1; attempt <= JobPolicy.MaxAttempts; attempt++)
        {
            var job = (await jobs.ClaimAsync())!;
            Assert.Equal((attempt, false), (job.Attempts, job.IsExhausted));
            await jobs.ExpireLeaseAsync(id);
        }

        var exhausted = (await jobs.ClaimAsync())!;

        Assert.Equal((JobPolicy.MaxAttempts, true), (exhausted.Attempts, exhausted.IsExhausted));
        Assert.True(await jobs.FinishAsync(exhausted));
        Assert.Equal("Dead", (await jobs.ReadAsync(id)).Status);
    }

    [Fact]
    public async Task Jobs_with_one_ordering_key_run_one_after_another()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var key = Guid.NewGuid();
        var first = await jobs.EnqueueAsync(key);
        var second = await jobs.EnqueueAsync(key);

        // Running, crashed, and waiting for a retry: the earlier job is unfinished in each.
        var job = (await jobs.ClaimAsync())!;
        Assert.Equal(first, job.Id);
        Assert.Null(await jobs.ClaimAsync());
        await jobs.ExpireLeaseAsync(first);
        job = (await jobs.ClaimAsync())!;
        Assert.Equal(first, job.Id);
        Assert.True(await jobs.ReleaseAsync(job, TimeSpan.FromHours(1)));
        Assert.Null(await jobs.ClaimAsync());

        await jobs.MakeDueAsync(first);
        Assert.True(await jobs.FinishAsync((await jobs.ClaimAsync())!));
        Assert.Equal(second, (await jobs.ClaimAsync())!.Id);
    }

    [Fact]
    public async Task A_dead_lettered_job_lets_the_next_one_run()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var key = Guid.NewGuid();
        var first = await jobs.EnqueueAsync(key);
        var second = await jobs.EnqueueAsync(key);
        for (var attempt = 1; attempt <= JobPolicy.MaxAttempts; attempt++)
        {
            await jobs.ClaimAsync();
            await jobs.ExpireLeaseAsync(first);
        }

        Assert.True(await jobs.FinishAsync((await jobs.ClaimAsync())!));

        Assert.Equal(second, (await jobs.ClaimAsync())!.Id);
    }

    [Fact]
    public async Task Other_keys_unordered_jobs_and_other_shops_are_not_held_back()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var otherShop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var key = Guid.NewGuid();
        await jobs.EnqueueAsync(key);
        var held = await jobs.EnqueueAsync(key);
        var expected = new HashSet<Guid>
        {
            await jobs.EnqueueAsync(Guid.NewGuid()),
            await jobs.EnqueueAsync(),
            await jobs.EnqueueAsync(),
            await jobs.EnqueueAsync(key, tenantId: otherShop.TenantId),
        };

        await jobs.ClaimAsync();
        var claimed = new List<Guid>();
        for (var i = 0; i < expected.Count; i++)
        {
            claimed.Add((await jobs.ClaimAsync())!.Id);
        }

        Assert.Equal(expected.Order(), claimed.Order());
        Assert.DoesNotContain(held, claimed);
        Assert.Null(await jobs.ClaimAsync());
    }

    [Fact]
    public async Task Simultaneous_claims_of_one_ordering_key_run_only_its_first_job()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var key = Guid.NewGuid();
        var first = await jobs.EnqueueAsync(key);
        for (var i = 0; i < 5; i++)
        {
            await jobs.EnqueueAsync(key);
        }

        var claims = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => jobs.ClaimAsync(), Ct)));

        Assert.Equal(first, Assert.Single(claims, c => c is not null)!.Id);
    }

    [Fact]
    public async Task A_job_exists_only_if_the_work_that_needs_it_is_committed()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);

        var id = await jobs.InTenantAsync(jobs.TenantId, async services =>
        {
            await using var transaction = await services.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);
            var added = await services.GetRequiredService<JobEnqueuer>()
                .EnqueueAsync(jobs.Kind, Guid.NewGuid(), null, TimeSpan.Zero, Ct);
            await transaction.RollbackAsync(Ct);
            return added;
        });

        Assert.NotEqual(Guid.Empty, id);
        Assert.Null(await jobs.ClaimAsync());
    }

    [Fact]
    public async Task Adding_or_finishing_a_job_outside_a_transaction_is_refused()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        await jobs.EnqueueAsync();
        var job = (await jobs.ClaimAsync())!;

        await Assert.ThrowsAsync<InvalidOperationException>(() => jobs.InTenantAsync(jobs.TenantId, s =>
            s.GetRequiredService<JobEnqueuer>().EnqueueAsync(jobs.Kind, Guid.NewGuid(), null, TimeSpan.Zero, Ct)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => jobs.InTenantAsync(jobs.TenantId, s =>
            s.GetRequiredService<JobStore>().TryFinishAsync(job, Ct)));
    }

    /// <summary>
    /// jobs has no row-level security, so a new column here is a security decision. The resolution columns (ADR 0020) hold
    /// a fixed value, a time and the owner's ID: no customer data.
    /// </summary>
    [Fact]
    public async Task The_table_holds_only_ids_status_and_timing()
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        await using var connection = await jobs.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_name = 'jobs'",
            connection);

        Assert.Equal(
            "attempts,available_at,created_at,finished_at,id,kind,lease_expires_at,lease_token,ordering_key,resolution,resolved_at,"
            + "resolved_by,sequence,status,subject_id,tenant_id",
            await command.ExecuteScalarAsync(Ct));
    }

    [Theory]
    [InlineData("status = 'Unknown'", "ck_jobs_status")]
    [InlineData("attempts = 6", "ck_jobs_attempts")]
    [InlineData("attempts = -1", "ck_jobs_attempts")]
    [InlineData("status = 'Running'", "ck_jobs_lease")]
    [InlineData("lease_token = gen_random_uuid()", "ck_jobs_lease")]
    [InlineData("lease_expires_at = now()", "ck_jobs_lease")]
    [InlineData("status = 'Succeeded'", "ck_jobs_finished")]
    [InlineData("finished_at = now()", "ck_jobs_finished")]
    [InlineData("tenant_id = gen_random_uuid()", "fk_jobs_tenants_tenant_id")]
    public async Task The_database_rejects_invalid_rows(string change, string constraint)
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();
        await using var connection = await jobs.OpenAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => connection.ExecuteAsync($"UPDATE jobs SET {change} WHERE id = '{id}'", Ct));

        Assert.Equal(constraint, error.ConstraintName);
    }
}
