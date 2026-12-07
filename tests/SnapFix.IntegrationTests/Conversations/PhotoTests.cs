using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using SkiaSharp;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Conversations.Photos;
using SnapFix.Api.Modules.Shops;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Jobs;

namespace SnapFix.IntegrationTests.Conversations;

/// <summary>Photos from ingestion to link and cleanup, against real PostgreSQL and Azurite.</summary>
public sealed class PhotoTests(IntegrationFixture fixture)
{
    private const string Sender = "+15550100";
    private static readonly byte[] Png = CreatePng();
    private static readonly HttpClient Http = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StorageOptions Storage => new ConfigurationBuilder()
        .AddInMemoryCollection(IntegrationFixture.StorageSettings).Build().GetSection("Storage").Get<StorageOptions>()!;

    private BlobStore Blobs => fixture.Api.Services.GetRequiredService<BlobStore>();

    [Fact]
    public async Task Photos_are_stored_with_their_message_in_order_and_kept_by_the_cleanup()
    {
        var shop = await NewShopAsync();

        var result = await IngestAsync(shop, "1", "", [Png, Png, Png]);

        Assert.Equal(IngestOutcome.Stored, result.Outcome);
        Assert.Equal("null", await ReadAsync(shop, "SELECT COALESCE(text, 'null') FROM messages"));
        Assert.Equal("0,1,2", await ReadAsync(shop, "SELECT string_agg(position::text, ',' ORDER BY position) FROM message_photos"));
        var photos = await PhotoIdsAsync(shop);
        Assert.Equal(photos.Order(), (await CleanupSubjectsAsync(shop)).Order());
        Assert.Equal("60", await ReadAsync(shop, $"""
            SELECT round(min(extract(epoch FROM available_at - created_at)) / 60)::text FROM jobs WHERE tenant_id = '{shop}'
            """));

        await RunCleanupsAsync(shop);

        foreach (var photo in photos)
        {
            using var response = await OpenAsync(shop, photo);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task One_bad_photo_rejects_the_whole_message_and_uploads_nothing()
    {
        var shop = await NewShopAsync();

        var result = await IngestAsync(shop, "1", "text", [Png, Png[..40]]);

        Assert.Equal(IngestOutcome.Invalid, result.Outcome);
        Assert.Equal(["photos[1]"], result.Errors!.Keys);
        Assert.Equal(IngestOutcome.Invalid, (await IngestAsync(shop, "2", "text", [Png, Png, Png, Png])).Outcome);
        Assert.Equal("0/0", await CountsAsync(shop));
        Assert.Empty(await CleanupSubjectsAsync(shop));
    }

    [Fact]
    public async Task An_unknown_endpoint_processes_nothing()
    {
        var shop = await NewShopAsync();

        Assert.Equal(IngestOutcome.UnknownEndpoint, (await IngestAsync(shop, "1", "", [Png], to: "sim-unknown")).Outcome);
        Assert.Empty(await CleanupSubjectsAsync(shop));
    }

    [Fact]
    public async Task STOP_beside_a_photo_opts_out()
    {
        var shop = await NewShopAsync();

        await IngestAsync(shop, "1", " stop ", [Png]);

        Assert.Equal("OptedOut", await ReadAsync(shop, "SELECT string_agg(change, ',') FROM consent_events"));
    }

    [Fact]
    public async Task A_repeated_message_uploads_nothing()
    {
        var shop = await NewShopAsync();
        var first = await IngestAsync(shop, "1", "", [Png]);

        Assert.Equal(new IngestResult(IngestOutcome.Duplicate, first.MessageId), await IngestAsync(shop, "1", "", [Png, Png]));

        Assert.Single(await CleanupSubjectsAsync(shop));
    }

    /// <summary>Every attempt has files of its own, so the losers' cleanup cannot reach the winner's.</summary>
    [Fact]
    public async Task Simultaneous_duplicates_keep_the_winners_photos_and_clean_up_the_rest()
    {
        var shop = await NewShopAsync();
        await IngestAsync(shop, "0", "hi", []);
        await using var holder = await fixture.OpenTenantTransactionAsync(shop, Ct);
        await holder.ExecuteAsync("SELECT 1 FROM customer_contacts FOR UPDATE", Ct);

        // Both upload, then wait for the contact.
        var racing = Enumerable.Range(0, 2).Select(_ => IngestAsync(shop, "same", "", [Png, Png])).ToArray();
        await WaitForAsync(async () => await ReadAsync(
            shop, $"SELECT count(*)::text FROM pg_stat_activity WHERE {holder.ProcessID} = ANY (pg_blocking_pids(pid))") == "1"
            && (await CleanupSubjectsAsync(shop)).Count == 4);
        await Task.Delay(300, Ct);
        await holder.ExecuteAsync("ROLLBACK", Ct);
        var results = await Task.WhenAll(racing);

        Assert.Equal([IngestOutcome.Stored, IngestOutcome.Duplicate], results.Select(r => r.Outcome).Order());
        var kept = await PhotoIdsAsync(shop);
        var all = await CleanupSubjectsAsync(shop);
        Assert.Equal((2, 4, 4), (kept.Count, all.Count, all.Distinct().Count()));
        foreach (var photo in all)
        {
            using var response = await OpenAsync(shop, photo);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); // the loser deleted nothing itself
        }

        await RunCleanupsAsync(shop);

        foreach (var photo in all)
        {
            using var response = await OpenAsync(shop, photo);
            Assert.Equal(kept.Contains(photo) ? HttpStatusCode.OK : HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task A_file_is_never_overwritten()
    {
        var name = $"{Guid.NewGuid()}/{Guid.NewGuid()}";
        await Blobs.UploadAsync(name, [1], "image/png", Ct);

        await Assert.ThrowsAsync<StorageException>(() => Blobs.UploadAsync(name, [2], "image/png", Ct));

        Assert.Equal([1], await Http.GetByteArrayAsync(Blobs.CreateReadLink(name, DateTimeOffset.UtcNow.AddMinutes(1)), Ct));
    }

    [Fact]
    public async Task A_failed_upload_stores_no_message_and_leaves_its_cleanup()
    {
        var shop = await NewShopAsync();
        await using var services = NewServices(MissingContainer(), new RecordingLogs());

        Assert.Equal(IngestOutcome.StorageUnavailable, (await IngestAsync(shop, "1", "text", [Png], services: services)).Outcome);

        Assert.Equal("0/0", await CountsAsync(shop));
        Assert.Single(await CleanupSubjectsAsync(shop));
        Assert.Equal(IngestOutcome.Stored, (await IngestAsync(shop, "1", "text", [], services: services)).Outcome); // text works
    }

    [Fact]
    public async Task A_failed_save_leaves_a_file_that_the_cleanup_removes()
    {
        var shop = await NewShopAsync();
        await ExecuteAsync(shop, "DELETE FROM shop_profiles"); // recording the opt-out then fails

        await Assert.ThrowsAsync<InvalidOperationException>(() => IngestAsync(shop, "1", "STOP", [Png]));

        Assert.Equal("0/0", await CountsAsync(shop));
        var photo = Assert.Single(await CleanupSubjectsAsync(shop));
        using (var before = await OpenAsync(shop, photo))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        await RunCleanupsAsync(shop);

        using var after = await OpenAsync(shop, photo);
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    /// <summary>The message waits for its contact, after uploading, while its cleanup becomes due and runs.</summary>
    [Fact]
    public async Task A_message_is_not_stored_if_its_cleanup_ran_first()
    {
        var shop = await NewShopAsync();
        await IngestAsync(shop, "0", "hi", []);
        await using var holder = await fixture.OpenTenantTransactionAsync(shop, Ct);
        await holder.ExecuteAsync("SELECT 1 FROM customer_contacts FOR UPDATE", Ct);

        var ingesting = IngestAsync(shop, "1", "text", [Png]);
        await fixture.WaitUntilBlockedByAsync(holder, ingesting, Ct);
        await RunCleanupsAsync(shop);
        await holder.ExecuteAsync("ROLLBACK", Ct);

        Assert.Equal(IngestOutcome.StorageUnavailable, (await ingesting).Outcome);
        Assert.Equal("1/0", await CountsAsync(shop)); // only the earlier message
    }

    /// <summary>
    /// The real ingestion holds its cleanup back, then waits before committing. The cleanup becomes due meanwhile, and
    /// the API's own runner must leave it alone until the photo is referenced.
    /// </summary>
    [Fact]
    public async Task The_cleanup_cannot_run_while_a_message_is_being_stored()
    {
        var shop = await NewShopAsync();
        await IngestAsync(shop, "0", "hi", []);
        await using var blocker = await fixture.OpenTenantTransactionAsync(shop, Ct);
        await blocker.ExecuteAsync("LOCK TABLE message_photos IN SHARE MODE", Ct); // inserts wait; reads do not

        var ingesting = IngestAsync(shop, "1", "text", [Png]);
        await fixture.WaitUntilBlockedByAsync(blocker, ingesting, Ct);
        var photo = Assert.Single(await CleanupSubjectsAsync(shop));
        await using var claimer = new NpgsqlConnection(fixture.AppConnectionString());
        await claimer.OpenAsync(Ct);
        await using var claim = new NpgsqlCommand(
            $"SELECT count(*) FROM (SELECT 1 FROM jobs WHERE subject_id = '{photo}' FOR UPDATE SKIP LOCKED) j", claimer);
        Assert.Equal(0L, await claim.ExecuteScalarAsync(Ct)); // no claim can take it
        using (var during = await OpenAsync(shop, photo))
        {
            Assert.Equal(HttpStatusCode.OK, during.StatusCode);
        }

        await blocker.ExecuteAsync("ROLLBACK", Ct);

        Assert.Equal(IngestOutcome.Stored, (await ingesting).Outcome);
        await RunCleanupsAsync(shop);
        using var after = await OpenAsync(shop, photo);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task A_job_that_becomes_due_while_held_back_is_not_claimed_until_the_transaction_ends()
    {
        await using var harness = await JobHarness.CreateAsync(fixture);
        var id = await harness.EnqueueAsync(delay: TimeSpan.FromSeconds(2));

        await harness.InTenantAsync(harness.TenantId, async services =>
        {
            await using var transaction = await services.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);
            Assert.True(await services.GetRequiredService<JobEnqueuer>().TryHoldBackAsync([id], Ct));
            await Task.Delay(2500, Ct);
            Assert.True((await harness.ReadAsync(id)).DueInSeconds < 0);
            Assert.Null(await harness.ClaimAsync());
            await transaction.CommitAsync(Ct);
            return 0;
        });

        Assert.NotNull(await harness.ClaimAsync());
    }

    [Theory]
    [InlineData("due")]
    [InlineData("claimed")]
    [InlineData("handed over")]
    [InlineData("released")]
    [InlineData("finished")]
    public async Task A_cleanup_that_may_have_run_cannot_be_held_back(string state)
    {
        await using var harness = await JobHarness.CreateAsync(fixture);
        var id = await harness.EnqueueAsync();
        if (state != "due")
        {
            var job = Assert.IsType<ClaimedJob>(await harness.ClaimAsync());
            _ = state switch
            {
                "handed over" => await harness.InTenantAsync(
                    harness.TenantId, s => s.GetRequiredService<JobStore>().TryHandOverAsync(job, Ct)),
                "released" => await harness.ReleaseAsync(job, TimeSpan.FromMinutes(5)),
                "finished" => await harness.FinishAsync(job),
                _ => true,
            };
        }

        Assert.False(await TryHoldBackAsync(harness, harness.TenantId, id));
    }

    [Fact]
    public async Task Another_shops_job_cannot_be_held_back()
    {
        await using var harness = await JobHarness.CreateAsync(fixture);
        var id = await harness.EnqueueAsync(delay: TimeSpan.FromHours(1));

        Assert.False(await TryHoldBackAsync(harness, await NewShopAsync(), id));
        Assert.True(await TryHoldBackAsync(harness, harness.TenantId, id));
    }

    [Fact]
    public async Task Deleting_is_safe_to_repeat()
    {
        var shop = await NewShopAsync();
        var photo = Guid.NewGuid();
        await Blobs.UploadAsync(MessagePhoto.BlobName(shop, photo), [1], "image/png", Ct);
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(shop);
        var handler = scope.ServiceProvider.GetRequiredService<DeleteUnreferencedPhoto>();

        await handler.HandleAsync(new JobContext(Guid.NewGuid(), shop, photo, 1), Ct);
        await handler.HandleAsync(new JobContext(Guid.NewGuid(), shop, photo, 2), Ct);

        using var response = await OpenAsync(shop, photo);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Owner_and_staff_get_a_link_that_opens_the_photo_and_is_not_cached()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await IngestAsync(shop.TenantId, "1", "", [Png]);
        var path = await LinkPathAsync(shop.TenantId);

        foreach (var email in new[] { shop.OwnerEmail, await shop.AddStaffAsync(fixture.Api.Services) })
        {
            using var client = fixture.Api.CreateApiClient();
            await client.SignInAsync(email, shop.OwnerPassword, Ct);
            using var response = await client.Http.GetAsync(path, Ct);
            var link = (await response.Content.ReadFromJsonAsync<PhotoLinkResponse>(Ct))!;

            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.InRange(link.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(4.5), TimeSpan.FromMinutes(5));
            Assert.NotEmpty(await Http.GetByteArrayAsync(new Uri(link.Url), Ct));
            Assert.DoesNotContain("sig=", link.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Links_need_a_sign_in_and_the_right_shop_conversation_and_photo()
    {
        var a = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var b = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await IngestAsync(a.TenantId, "1", "", [Png]);
        var path = await LinkPathAsync(a.TenantId);
        var photo = (await PhotoIdsAsync(a.TenantId)).Single();
        using var anonymous = fixture.Api.CreateApiClient();
        using var other = fixture.Api.CreateApiClient();
        using var owner = fixture.Api.CreateApiClient();
        await other.SignInAsync(b, Ct);
        await owner.SignInAsync(a, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync(anonymous, path));
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync(other, path));
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync(owner, $"/api/conversations/{Guid.NewGuid()}/photos/{photo}/link"));
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync(owner, path.Replace($"{photo}", $"{Guid.NewGuid()}", StringComparison.Ordinal)));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(owner, path));

        static async Task<HttpStatusCode> GetAsync(ApiClient client, string path)
        {
            using var response = await client.Http.GetAsync(path, Ct);
            return response.StatusCode;
        }
    }

    /// <summary>Tried against the storage itself, not only read from the link's parameters.</summary>
    [Fact]
    public async Task A_link_can_only_read_its_own_blob()
    {
        var name = $"{Guid.NewGuid()}/{Guid.NewGuid()}";
        var other = $"{Guid.NewGuid()}/{Guid.NewGuid()}";
        await Blobs.UploadAsync(name, [1], "image/png", Ct);
        await Blobs.UploadAsync(other, [2], "image/png", Ct);
        var link = Blobs.CreateReadLink(name, DateTimeOffset.UtcNow.AddMinutes(5));
        var container = $"{Storage.PublicEndpoint}/{Storage.Container}";

        Assert.Equal(HttpStatusCode.OK, await SendAsync(HttpMethod.Get, link));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(HttpMethod.Get, new Uri($"{container}/{other}{link.Query}")));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(HttpMethod.Delete, link));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(HttpMethod.Put, link));
        Assert.NotEqual(HttpStatusCode.OK, await SendAsync(HttpMethod.Get, new Uri($"{container}{link.Query}&restype=container&comp=list")));
        Assert.NotEqual(HttpStatusCode.OK, await SendAsync(HttpMethod.Get, new Uri($"{container}/{name}"))); // unsigned
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(HttpMethod.Get, Blobs.CreateReadLink(name, DateTimeOffset.UtcNow.AddMinutes(-1))));
        Assert.Contains("sr=b", link.Query.TrimStart('?').Split('&'));
        Assert.Contains("sp=r", link.Query.TrimStart('?').Split('&'));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(HttpMethod.Get, link)); // and it is still there

        static async Task<HttpStatusCode> SendAsync(HttpMethod method, Uri uri)
        {
            using var request = new HttpRequestMessage(method, uri);
            if (method == HttpMethod.Put)
            {
                request.Headers.Add("x-ms-blob-type", "BlockBlob");
                request.Content = new ByteArrayContent([9]);
            }

            using var response = await Http.SendAsync(request, Ct);
            return response.StatusCode;
        }
    }

    [Theory]
    [InlineData("https://photos.example.test/a", false, true, "spr=https")]
    [InlineData("http://127.0.0.1:10000/a", true, true, "spr=https,http")]
    [InlineData("http://127.0.0.1:10000/a", false, false, "")]
    [InlineData("https://photos.example.test/a?x=1", false, false, "")]
    [InlineData("https://photos.example.test; script-src *", false, false, "")]
    [InlineData("", false, false, "")]
    public void Links_are_https_unless_explicitly_allowed(string endpoint, bool allowHttp, bool isValid, string protocol)
    {
        var options = Storage;
        options.PublicEndpoint = endpoint;
        options.AllowHttpLinks = allowHttp;

        Assert.Equal(isValid, options.IsValid);
        if (isValid)
        {
            var link = new BlobStore(Options.Create(options)).CreateReadLink("x", DateTimeOffset.UtcNow.AddMinutes(1));
            Assert.Contains(protocol, Uri.UnescapeDataString(link.Query).TrimStart('?').Split('&'));
        }
    }

    [Fact]
    public async Task The_API_does_not_start_without_storage_settings()
    {
        await using var api = new SnapFixApiFactory(
            fixture.AppConnectionString(), new Dictionary<string, string> { ["Storage:AccountKey"] = "" });

        Assert.Throws<OptionsValidationException>(() => api.Services);
    }

    [Fact]
    public async Task The_content_security_policy_allows_images_from_storage_and_nothing_else()
    {
        using var client = fixture.Api.CreateClient();
        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        var origin = new Uri(Storage.PublicEndpoint).GetLeftPart(UriPartial.Authority);
        Assert.Equal(
            $"default-src 'self'; img-src 'self' {origin}; frame-ancestors 'none'; object-src 'none'; base-uri 'self'; form-action 'self'",
            response.Headers.GetValues("Content-Security-Policy").Single());
    }

    /// <summary>At the most detailed level, through success and failure.</summary>
    [Fact]
    public async Task Links_and_credentials_are_never_logged()
    {
        var logs = new RecordingLogs();
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await IngestAsync(shop.TenantId, "1", "", [Png]);
        await using var api = new SnapFixApiFactory(fixture.AppConnectionString());
        await using var logged = api.WithWebHostBuilder(b => b.ConfigureLogging(l =>
            l.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddFilter<RecordingLogs>(null, LogLevel.Trace).AddProvider(logs)));
        using var client = new ApiClient(logged.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));
        await client.SignInAsync(shop, Ct);
        var link = (await client.Http.GetFromJsonAsync<PhotoLinkResponse>(await LinkPathAsync(shop.TenantId), Ct))!;

        await using var services = NewServices(MissingContainer(), logs);
        await IngestAsync(shop.TenantId, "2", "", [Png], services: services);

        var signature = new Uri(link.Url).Query.Split("sig=")[1];
        Assert.Contains(logs.Lines, l => l.Contains("could not be stored", StringComparison.Ordinal));
        Assert.Contains(logs.Lines, l => l.Contains("/photos/", StringComparison.Ordinal)); // the request was recorded
        foreach (var secret in new[] { signature, Uri.UnescapeDataString(signature), "sig=", Storage.AccountKey })
        {
            Assert.DoesNotContain(logs.Lines, l => l.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Photos_are_isolated_by_row_level_security_and_keys()
    {
        var a = await NewShopAsync();
        var b = await NewShopAsync();
        await IngestAsync(a, "1", "", [Png]);
        var message = await ReadAsync(a, "SELECT id::text FROM messages");

        Assert.Equal("0", await ReadAsync(b, "SELECT count(*)::text FROM message_photos"));
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(b, $"""
            INSERT INTO message_photos (id, tenant_id, message_id, position, content_type, width, height)
            VALUES (gen_random_uuid(), '{b}', '{message}', 0, 'image/png', 1, 1)
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    private static Dictionary<string, string?> MissingContainer() =>
        new(IntegrationFixture.StorageSettings) { ["Storage:Container"] = "missing" };

    private static Task<bool> TryHoldBackAsync(JobHarness harness, Guid tenant, Guid job) =>
        harness.InTenantAsync(tenant, async services =>
        {
            await using var transaction = await services.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);
            return await services.GetRequiredService<JobEnqueuer>().TryHoldBackAsync([job], Ct);
        });

    private static byte[] CreatePng()
    {
        using var bitmap = new SKBitmap(40, 30);
        bitmap.Erase(SKColors.Teal);
        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return data!.ToArray();
    }

    private ServiceProvider NewServices(Dictionary<string, string?> settings, RecordingLogs logs)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddDbContext<AppDbContext>(o => AppDbContext.Configure(o, fixture.AppConnectionString()));
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<TenantUnitOfWork>();
        services.AddScoped<IShopLocaleReader, ShopLocaleReader>();
        services.AddJobs(configuration);
        services.AddBlobStorage(configuration);
        services.AddScoped<IShopStatus, ShopStatus>();
        services.AddConversationsModule();
        return services.BuildServiceProvider(validateScopes: true);
    }

    private async Task<Guid> NewShopAsync() => (await TestShop.CreateAsync(fixture.Api.Services, Ct)).TenantId;

    private async Task<IngestResult> IngestAsync(
        Guid tenant, string id, string text, byte[][] photos, string? to = null, IServiceProvider? services = null)
    {
        await using var scope = (services ?? fixture.Api.Services).CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenant);
        return await scope.ServiceProvider.GetRequiredService<IngestInboundMessage>().HandleAsync(
            new InboundMessage(ChannelType.Simulated, id, Sender, to ?? $"sim-{tenant}", text, DateTimeOffset.UtcNow, photos), Ct);
    }

    /// <summary>Makes the shop's cleanups due and waits until the API's own runner has finished them.</summary>
    private async Task RunCleanupsAsync(Guid shop)
    {
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await connection.ExecuteAsync($"UPDATE jobs SET available_at = clock_timestamp() WHERE tenant_id = '{shop}'", Ct);
        await WaitForAsync(async () =>
            await ReadAsync(shop, $"SELECT count(*)::text FROM jobs WHERE tenant_id = '{shop}' AND status <> 'Succeeded'") == "0");
    }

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

    private Task<HttpResponseMessage> OpenAsync(Guid shop, Guid photo) =>
        Http.GetAsync(Blobs.CreateReadLink(MessagePhoto.BlobName(shop, photo), DateTimeOffset.UtcNow.AddMinutes(1)), Ct);

    private Task<string> LinkPathAsync(Guid shop) => ReadAsync(shop, """
        SELECT '/api/conversations/' || m.conversation_id || '/photos/' || p.id || '/link'
        FROM message_photos p JOIN messages m ON m.id = p.message_id
        """);

    private async Task<List<Guid>> PhotoIdsAsync(Guid shop) =>
        Guids(await ReadAsync(shop, "SELECT COALESCE(string_agg(id::text, ','), '') FROM message_photos"));

    private async Task<List<Guid>> CleanupSubjectsAsync(Guid shop) => Guids(await ReadAsync(
        shop, $"SELECT COALESCE(string_agg(subject_id::text, ','), '') FROM jobs WHERE tenant_id = '{shop}'"));

    private static List<Guid> Guids(string list) =>
        [.. list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)];

    private Task<string> CountsAsync(Guid shop) =>
        ReadAsync(shop, "SELECT (SELECT count(*) FROM messages) || '/' || (SELECT count(*) FROM message_photos)");

    private Task<string> ReadAsync(Guid shop, string sql) => fixture.ReadAsTenantAsync(shop, sql, Ct);

    private async Task ExecuteAsync(Guid shop, string sql)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(shop, Ct);
        await connection.ExecuteAsync(sql, Ct);
        await connection.ExecuteAsync("COMMIT", Ct);
    }

    private sealed class RecordingLogs : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
