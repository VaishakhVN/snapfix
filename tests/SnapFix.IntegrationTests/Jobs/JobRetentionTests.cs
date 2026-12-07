using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Jobs;

/// <summary>
/// Retention (ADR 0020): succeeded jobs go after 30 days and dead jobs the owner has dealt with after 90. Nothing unfinished
/// or leased is ever deleted, and nor is a dead job still waiting for the owner.
/// </summary>
public sealed class JobRetentionTests(IntegrationFixture fixture)
{
    // No handler has this kind, so that no runner takes the pending and running rows.
    private const string Kind = "retention-probe";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<int> DeleteBatchAsync()
    {
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JobRetention>().DeleteBatchAsync(Ct);
    }

    private async Task DeleteAllDueAsync()
    {
        while (await DeleteBatchAsync() > 0)
        {
        }
    }

    /// <summary>
    /// A job created long ago. <paramref name="finishedDaysAgo"/> is null for an unfinished one; a resolution is recorded
    /// <paramref name="resolvedAfterFinish"/> relative to the finish.
    /// </summary>
    private async Task<Guid> InsertAsync(
        Guid tenantId,
        string status,
        double? finishedDaysAgo = null,
        TimeSpan? resolvedAfterFinish = null,
        bool leaseExpired = false)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO jobs (id, tenant_id, kind, subject_id, status, attempts, created_at, available_at, finished_at,
                              lease_token, lease_expires_at, resolution, resolved_at, resolved_by)
            SELECT @id, @tenant, @kind, gen_random_uuid(), @status, 1, clock_timestamp() - interval '200 days',
                   clock_timestamp() - interval '200 days', f.finished_at,
                   CASE WHEN @status = 'Running' THEN gen_random_uuid() END,
                   CASE WHEN @status = 'Running' THEN clock_timestamp() + CASE WHEN @expired THEN interval '-100 days'
                     ELSE interval '1 minute' END END,
                   CASE WHEN @resolved THEN 'Handled' END,
                   CASE WHEN @resolved THEN f.finished_at + @after END,
                   CASE WHEN @resolved THEN gen_random_uuid() END
            FROM (SELECT clock_timestamp() - @finished AS finished_at) f
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("kind", Kind);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("expired", leaseExpired);
        command.Parameters.AddWithValue("resolved", resolvedAfterFinish is not null);
        command.Parameters.AddWithValue("after", resolvedAfterFinish ?? TimeSpan.Zero);
        command.Parameters.Add(new NpgsqlParameter("finished", NpgsqlTypes.NpgsqlDbType.Interval)
        {
            Value = finishedDaysAgo is { } days ? TimeSpan.FromDays(days) : DBNull.Value,
        });
        await command.ExecuteNonQueryAsync(Ct);
        return id;
    }

    private async Task<bool> ExistsAsync(Guid id) =>
        await fixture.ReadAcrossShopsAsync("SELECT count(*)::text FROM jobs WHERE id = @p::uuid", id.ToString(), Ct) == "1";

    [Fact]
    public async Task Only_old_succeeded_jobs_and_old_dead_jobs_the_owner_dealt_with_are_deleted()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var t = shop.TenantId;
        var deleted = new[]
        {
            await InsertAsync(t, "Succeeded", finishedDaysAgo: 31),
            await InsertAsync(t, "Dead", finishedDaysAgo: 91, resolvedAfterFinish: TimeSpan.FromHours(1)),
        };
        var kept = new Dictionary<string, Guid>
        {
            ["pending"] = await InsertAsync(t, "Pending"),
            ["running"] = await InsertAsync(t, "Running"),
            ["running, lease expired"] = await InsertAsync(t, "Running", leaseExpired: true),
            ["succeeded 29 days ago"] = await InsertAsync(t, "Succeeded", finishedDaysAgo: 29),
            ["dead 89 days ago, handled"] = await InsertAsync(
                t, "Dead", finishedDaysAgo: 89, resolvedAfterFinish: TimeSpan.FromHours(1)),
            ["dead 91 days ago, never dealt with"] = await InsertAsync(t, "Dead", finishedDaysAgo: 91),
            ["dead 91 days ago, again after a retry"] = await InsertAsync(
                t, "Dead", finishedDaysAgo: 91, resolvedAfterFinish: TimeSpan.FromHours(-1)),
        };

        await DeleteAllDueAsync();

        foreach (var id in deleted)
        {
            Assert.False(await ExistsAsync(id));
        }

        foreach (var (name, id) in kept)
        {
            Assert.True(await ExistsAsync(id), $"Retention deleted the {name} job.");
        }
    }

    [Fact]
    public async Task A_row_another_transaction_holds_is_skipped_not_waited_for()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var held = await InsertAsync(shop.TenantId, "Succeeded", finishedDaysAgo: 31);
        await using var blocker = new NpgsqlConnection(fixture.AppConnectionString());
        await blocker.OpenAsync(Ct);
        await blocker.ExecuteAsync("BEGIN", Ct);
        await blocker.ExecuteAsync($"SELECT 1 FROM jobs WHERE id = '{held}' FOR UPDATE", Ct);

        await DeleteAllDueAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.True(await ExistsAsync(held));

        await blocker.ExecuteAsync("COMMIT", Ct);
        await DeleteAllDueAsync();
        Assert.False(await ExistsAsync(held));
    }

    [Fact]
    public async Task It_deletes_in_batches()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await DeleteAllDueAsync();
        await using (var connection = new NpgsqlConnection(fixture.AppConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await connection.ExecuteAsync(
                $"""
                INSERT INTO jobs (id, tenant_id, kind, subject_id, status, attempts, created_at, available_at, finished_at)
                SELECT gen_random_uuid(), '{shop.TenantId}', '{Kind}', gen_random_uuid(), 'Succeeded', 1,
                       clock_timestamp() - interval '40 days', clock_timestamp() - interval '40 days',
                       clock_timestamp() - interval '31 days'
                FROM generate_series(1, {JobRetention.BatchSize + 1})
                """,
                Ct);
        }

        Assert.Equal(JobRetention.BatchSize, await DeleteBatchAsync());
        Assert.Equal(1, await DeleteBatchAsync());
        Assert.Equal(0, await DeleteBatchAsync());
    }
}
