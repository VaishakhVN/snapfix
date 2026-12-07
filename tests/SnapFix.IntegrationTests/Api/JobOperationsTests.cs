using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Operations;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// The owner's job operations (ADR 0020): only the owner, only the shop's own jobs, metadata only, a retry that runs a photo
/// clean-up exactly once however often it is asked, deliveries that are only ever marked handled, and logs only after a
/// change has committed.
/// </summary>
public sealed class JobOperationsTests(IntegrationFixture fixture)
{
    private const string Cleanup = "delete-unreferenced-photo";
    private const string Delivery = "deliver-reply";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiClient> OwnerAsync(TestShop shop)
    {
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return client;
    }

    private async Task<Guid> InsertDeadAsync(Guid tenantId, string kind, Guid? subjectId = null, int failedMinutesAgo = 1)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO jobs (id, tenant_id, kind, subject_id, status, attempts, created_at, available_at, finished_at)
            VALUES (@id, @tenant, @kind, @subject, 'Dead', 5, clock_timestamp() - interval '1 day',
                    clock_timestamp() - @ago, clock_timestamp() - @ago)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("subject", subjectId ?? Guid.NewGuid());
        command.Parameters.AddWithValue("ago", TimeSpan.FromMinutes(failedMinutesAgo));
        await command.ExecuteNonQueryAsync(Ct);
        return id;
    }

    private Task<string> RowAsync(Guid id) => fixture.ReadAcrossShopsAsync(
        """
        SELECT concat_ws('|', status, attempts::text, coalesce(resolution, '-'), coalesce(resolved_by::text, '-'),
          (finished_at IS NOT NULL)::text)
        FROM jobs WHERE id = @p::uuid
        """, id.ToString(), Ct);

    private Task<string> OwnerIdAsync(TestShop shop) =>
        fixture.ReadAcrossShopsAsync("SELECT id::text FROM users WHERE email = @p", shop.OwnerEmail, Ct);

    private static Task<HttpResponseMessage> ActAsync(ApiClient client, Guid id, string action) =>
        client.Http.PostAsync($"/api/jobs/{id}/{action}", null, Ct);

    private static async Task<JobStatusResponse> StatusAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<JobStatusResponse>("/api/jobs/status", Ct))!;

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail("It never happened.");
    }

    [Fact]
    public async Task Only_the_owner_sees_and_acts_on_jobs()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var job = await InsertDeadAsync(shop.TenantId, Cleanup);
        var before = await RowAsync(job);
        using var staff = fixture.Api.CreateApiClient();
        await staff.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);
        using var device = fixture.Api.CreateApiClient();
        await device.SignInAsync(await shop.AddCounterDeviceAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);
        using var anonymous = fixture.Api.CreateApiClient();

        foreach (var client in new[] { staff, device })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.Http.GetAsync("/api/jobs/status", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await ActAsync(client, job, "retry")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await ActAsync(client, job, "handled")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.Http.GetAsync("/api/jobs/status", Ct)).StatusCode);
        Assert.Equal(before, await RowAsync(job));
    }

    [Fact]
    public async Task A_shop_never_sees_or_changes_another_shops_jobs()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var other = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var cleanup = await InsertDeadAsync(other.TenantId, Cleanup);
        var delivery = await InsertDeadAsync(other.TenantId, Delivery);
        var before = (await RowAsync(cleanup), await RowAsync(delivery));
        using var owner = await OwnerAsync(shop);

        var status = await StatusAsync(owner);
        using var retry = await ActAsync(owner, cleanup, "retry");
        using var handled = await ActAsync(owner, delivery, "handled");

        Assert.Empty(status.DeadJobs);
        Assert.False(status.NeedsAttention);
        Assert.Equal(HttpStatusCode.NotFound, retry.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, handled.StatusCode);
        Assert.Equal(before, (await RowAsync(cleanup), await RowAsync(delivery)));
    }

    [Fact]
    public async Task The_status_is_metadata_only()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var subject = Guid.NewGuid();
        var job = await InsertDeadAsync(shop.TenantId, Delivery, subject);
        using var owner = await OwnerAsync(shop);

        var json = await owner.Http.GetStringAsync("/api/jobs/status", Ct);

        using var document = JsonDocument.Parse(json);
        Assert.Equal(
            ["deadJobs", "hasMoreDeadJobs", "isBehind", "lanes", "needsAttention", "oldestDueSince", "oldestUnfinishedSince"],
            document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var dead = Assert.Single(document.RootElement.GetProperty("deadJobs").EnumerateArray());
        Assert.Equal(
            ["action", "attempts", "createdAt", "failedAt", "id", "kind", "label", "wasRetried"],
            dead.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(job, dead.GetProperty("id").GetGuid());
        Assert.Equal("Reply delivery", dead.GetProperty("label").GetString());
        Assert.Equal("MarkHandled", dead.GetProperty("action").GetString());
        Assert.DoesNotContain(subject.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(shop.TenantId.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.True(document.RootElement.GetProperty("needsAttention").GetBoolean());
    }

    [Fact]
    public async Task At_most_fifty_dead_jobs_are_listed_newest_first()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var ids = new List<Guid>();
        for (var minutes = 51; minutes >= 1; minutes--)
        {
            ids.Add(await InsertDeadAsync(shop.TenantId, Delivery, failedMinutesAgo: minutes));
        }

        using var owner = await OwnerAsync(shop);
        var status = await StatusAsync(owner);

        Assert.True(status.HasMoreDeadJobs);
        Assert.Equal(Enumerable.Reverse(ids).Take(50), status.DeadJobs.Select(j => j.Id));
    }

    [Fact]
    public async Task A_retried_photo_cleanup_runs_once_and_deletes_its_file()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var photo = Guid.NewGuid();
        var blobs = fixture.Api.Services.GetRequiredService<BlobStore>();
        await blobs.UploadAsync(MessagePhoto.BlobName(shop.TenantId, photo), [1], "image/png", Ct);
        var job = await InsertDeadAsync(shop.TenantId, Cleanup, photo);
        using var owner = await OwnerAsync(shop);
        var ownerId = await OwnerIdAsync(shop);
        Assert.Equal("Retry", Assert.Single((await StatusAsync(owner)).DeadJobs).Action);

        using var retry = await ActAsync(owner, job, "retry");
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);

        // The API's own runner claims it like any other job.
        await WaitForAsync(async () => (await RowAsync(job)).StartsWith("Succeeded", StringComparison.Ordinal));
        Assert.Equal($"Succeeded|1|Retried|{ownerId}|true", await RowAsync(job));
        Assert.Null(await blobs.DownloadAsync(MessagePhoto.BlobName(shop.TenantId, photo), 16, Ct));
        Assert.Empty((await StatusAsync(owner)).DeadJobs);

        using var again = await ActAsync(owner, job, "retry");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal($"Succeeded|1|Retried|{ownerId}|true", await RowAsync(job));
    }

    [Fact]
    public async Task Simultaneous_retries_change_the_job_once_and_log_once()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var logs = new PasswordTests.RecordingLogs();
        await using var api = new SnapFixApiFactory(fixture.AppConnectionString());
        await using var logged = api.WithWebHostBuilder(b => b.ConfigureLogging(l =>
            l.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddFilter<PasswordTests.RecordingLogs>(null, LogLevel.Trace).AddProvider(logs)));
        using var first = new ApiClient(logged.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));
        using var second = new ApiClient(logged.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));
        await first.SignInAsync(shop, Ct);
        await second.SignInAsync(shop, Ct);
        var job = await InsertDeadAsync(shop.TenantId, Cleanup);

        // Both requests wait on the row, so neither can see the other's result before it decides.
        await using var blocker = new NpgsqlConnection(fixture.AppConnectionString());
        await blocker.OpenAsync(Ct);
        await blocker.ExecuteAsync("BEGIN", Ct);
        await blocker.ExecuteAsync($"SELECT 1 FROM jobs WHERE id = '{job}' FOR UPDATE", Ct);
        var requests = new[] { ActAsync(first, job, "retry"), ActAsync(second, job, "retry") };
        await WaitUntilBothWaitAsync();
        await blocker.ExecuteAsync("COMMIT", Ct);
        var responses = await Task.WhenAll(requests);

        Assert.Equal(
            [HttpStatusCode.NoContent, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        var events = logs.Lines.Where(l => l.Category == JobOperationsEndpoints.LogCategory).Select(l => l.Text).ToList();
        var line = Assert.Single(events);
        Assert.Contains(JobOperationsEndpoints.Retried, line, StringComparison.Ordinal);
        Assert.Contains(job.ToString(), line, StringComparison.Ordinal);
        Assert.DoesNotContain(shop.OwnerEmail, line, StringComparison.OrdinalIgnoreCase);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task A_delivery_is_never_resent_by_hand_and_is_marked_handled_once()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var job = await InsertDeadAsync(shop.TenantId, Delivery);
        var cleanup = await InsertDeadAsync(shop.TenantId, Cleanup);
        using var owner = await OwnerAsync(shop);
        var ownerId = await OwnerIdAsync(shop);

        using var retry = await ActAsync(owner, job, "retry");
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal("Dead|5|-|-|true", await RowAsync(job));

        // A clean-up is retried, never just put aside.
        using var cleanupHandled = await ActAsync(owner, cleanup, "handled");
        Assert.Equal(HttpStatusCode.Conflict, cleanupHandled.StatusCode);
        Assert.Equal("Dead|5|-|-|true", await RowAsync(cleanup));

        using var handled = await ActAsync(owner, job, "handled");
        using var again = await ActAsync(owner, job, "handled");
        Assert.Equal(HttpStatusCode.NoContent, handled.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal($"Dead|5|Handled|{ownerId}|true", await RowAsync(job));
        Assert.Equal([cleanup], (await StatusAsync(owner)).DeadJobs.Select(j => j.Id));
    }

    [Fact]
    public async Task A_dead_job_of_an_unknown_kind_can_only_be_marked_handled()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var job = await InsertDeadAsync(shop.TenantId, $"retired-{Guid.NewGuid():N}");
        using var owner = await OwnerAsync(shop);

        Assert.Equal("MarkHandled", Assert.Single((await StatusAsync(owner)).DeadJobs).Action);
        Assert.Equal(HttpStatusCode.Conflict, (await ActAsync(owner, job, "retry")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ActAsync(owner, job, "handled")).StatusCode);
    }

    [Fact]
    public async Task A_retried_job_that_dies_again_needs_attention_again()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var job = await InsertDeadAsync(shop.TenantId, Cleanup);
        using var owner = await OwnerAsync(shop);
        Assert.Equal(HttpStatusCode.NoContent, (await ActAsync(owner, job, "retry")).StatusCode);

        // As if every attempt failed again, after the retry. Whether the runner got to it first does not matter.
        await using (var connection = new NpgsqlConnection(fixture.AppConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await WaitForAsync(async () =>
            {
                await using var command = new NpgsqlCommand(
                    """
                    UPDATE jobs SET status = 'Dead', attempts = 5, lease_token = NULL, lease_expires_at = NULL,
                      finished_at = clock_timestamp() + interval '1 second'
                    WHERE id = @id AND status <> 'Running'
                    """, connection);
                command.Parameters.AddWithValue("id", job);
                return await command.ExecuteNonQueryAsync(Ct) == 1;
            });
        }

        var dead = Assert.Single((await StatusAsync(owner)).DeadJobs);
        Assert.True(dead.WasRetried);
        Assert.Equal(HttpStatusCode.NoContent, (await ActAsync(owner, job, "retry")).StatusCode);
    }

    [Fact]
    public async Task A_shop_whose_due_jobs_wait_too_long_is_behind()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var owner = await OwnerAsync(shop);
        await InsertPendingAsync(shop.TenantId, dueMinutesAgo: -60);

        var waiting = await StatusAsync(owner);
        Assert.False(waiting.IsBehind);
        Assert.NotNull(waiting.OldestUnfinishedSince);
        Assert.Null(waiting.OldestDueSince);

        await InsertPendingAsync(shop.TenantId, dueMinutesAgo: 20);
        var behind = await StatusAsync(owner);
        Assert.True(behind.IsBehind);
        Assert.True(behind.NeedsAttention);
        Assert.NotNull(behind.OldestDueSince);
    }

    private async Task InsertPendingAsync(Guid tenantId, int dueMinutesAgo)
    {
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);

        // A kind with no handler here, so that no runner takes it.
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO jobs (id, tenant_id, kind, subject_id, status, attempts, created_at, available_at)
            VALUES (gen_random_uuid(), @tenant, 'unhandled-probe', gen_random_uuid(), 'Pending', 0,
                    clock_timestamp() - interval '2 hours', clock_timestamp() - @ago)
            """, connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("ago", TimeSpan.FromMinutes(dueMinutesAgo));
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>
    /// Both retries wait for the row: the first on the blocker, the second behind the first, so pg_blocking_pids names
    /// different sessions. Count the retry statements waiting on a lock instead.
    /// </summary>
    private async Task WaitUntilBothWaitAsync()
    {
        await using var observer = new NpgsqlConnection(fixture.AppConnectionString());
        await observer.OpenAsync(Ct);
        await WaitForAsync(async () =>
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT count(*) FROM pg_stat_activity
                WHERE wait_event_type = 'Lock' AND query LIKE '%resolution = ''Retried''%' AND pid <> pg_backend_pid()
                """, observer);
            return (long)(await command.ExecuteScalarAsync(Ct))! == 2;
        });
    }
}
