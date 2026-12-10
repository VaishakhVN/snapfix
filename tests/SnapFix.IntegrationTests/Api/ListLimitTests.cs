using System.Net;
using System.Net.Http.Json;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// The limits on lists that grow by hand (ADR 0021): each is enforced, also against two additions at once, and counts only
/// what it should.
/// </summary>
public sealed class ListLimitTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<ApiClient> OwnerAsync(TestShop shop)
    {
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return client;
    }

    private async Task SqlAsync(Guid shop, string sql)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(shop, Ct);
        await connection.ExecuteAsync(sql, Ct);
        await connection.ExecuteAsync("COMMIT", Ct);
    }

    private static Task<HttpResponseMessage> CreateServiceAsync(ApiClient owner, string name) =>
        owner.Http.PostAsJsonAsync("/api/shop/services", new CreateServiceRequest(name, 30, null, null), Ct);

    private static Task<HttpResponseMessage> CreateClosureAsync(ApiClient owner, DateOnly first, DateOnly last) =>
        owner.Http.PostAsJsonAsync("/api/shop/closures", new CreateClosureRequest(first, last, null, null), Ct);

    private Task AddClosuresAsync(Guid shop, int count, int lastDaysFromToday) => SqlAsync(shop, $"""
        INSERT INTO closures (id, tenant_id, first_date, last_date, version)
        SELECT gen_random_uuid(), '{shop}', '{Today.AddDays(lastDaysFromToday):yyyy-MM-dd}', '{Today.AddDays(lastDaysFromToday):yyyy-MM-dd}', 1
        FROM generate_series(1, {count})
        """);

    [Fact]
    public async Task Simultaneous_services_at_the_limit_add_only_one()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await SqlAsync(shop.TenantId, $"""
            INSERT INTO services (id, tenant_id, name, duration_minutes, version)
            SELECT gen_random_uuid(), '{shop.TenantId}', 'Service ' || n, 30, 1 FROM generate_series(1, {ListLimits.ActiveServices - 1}) n;
            INSERT INTO services (id, tenant_id, name, duration_minutes, version, archived_at)
            VALUES (gen_random_uuid(), '{shop.TenantId}', 'Archived', 30, 1, now());
            """);
        using var first = await OwnerAsync(shop);
        using var second = await OwnerAsync(shop);

        // Both wait at the limit's lock, so that neither has counted before the other decides.
        await using var holder = new NpgsqlConnection(fixture.AppConnectionString());
        await holder.OpenAsync(Ct);
        await holder.ExecuteAsync("BEGIN", Ct);
        await holder.ExecuteAsync($"SELECT pg_advisory_xact_lock(hashtextextended('{shop.TenantId}:services', 0))", Ct);
        var requests = new[] { CreateServiceAsync(first, "One"), CreateServiceAsync(second, "Two") };
        await WaitForAdvisoryWaitersAsync(2);
        await holder.ExecuteAsync("COMMIT", Ct);
        var responses = await Task.WhenAll(requests);

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        Assert.Equal($"{ListLimits.ActiveServices}", await fixture.ReadAsTenantAsync(
            shop.TenantId, "SELECT count(*)::text FROM services WHERE archived_at IS NULL", Ct));
    }

    [Fact]
    public async Task Upcoming_closures_are_limited_and_past_ones_do_not_count()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await AddClosuresAsync(shop.TenantId, ListLimits.UpcomingClosures - 1, 10);
        await AddClosuresAsync(shop.TenantId, 5, -10);
        using var owner = await OwnerAsync(shop);

        Assert.Equal(HttpStatusCode.Created, (await CreateClosureAsync(owner, Today.AddDays(20), Today.AddDays(20))).StatusCode);
        var full = await CreateClosureAsync(owner, Today.AddDays(21), Today.AddDays(21));
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);

        // Moving a past closure into the future would be one too many as well.
        var past = await fixture.ReadAsTenantAsync(shop.TenantId, $"SELECT id::text FROM closures WHERE last_date < '{Today:yyyy-MM-dd}' LIMIT 1", Ct);
        using var moved = await owner.Http.PutAsJsonAsync(
            $"/api/shop/closures/{past}", new UpdateClosureRequest(1, Today.AddDays(30), Today.AddDays(30), null, null), Ct);
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);
    }

    [Fact]
    public async Task The_closure_list_reaches_back_ninety_days()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await AddClosuresAsync(shop.TenantId, 1, -(ListLimits.PastClosureDays + 5));
        await AddClosuresAsync(shop.TenantId, 1, -(ListLimits.PastClosureDays - 5));
        await AddClosuresAsync(shop.TenantId, 1, 3);
        using var owner = await OwnerAsync(shop);

        var closures = (await owner.Http.GetFromJsonAsync<List<ClosureResponse>>("/api/shop/closures", Ct))!;

        Assert.Equal(
            [Today.AddDays(-(ListLimits.PastClosureDays - 5)), Today.AddDays(3)],
            closures.Select(c => c.LastDate));
    }

    [Fact]
    public async Task Staff_and_device_accounts_are_limited()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        for (var i = 1; i < ListLimits.StaffAndDevices; i++)
        {
            await shop.AddStaffAsync(fixture.Api.Services);
        }

        using var owner = await OwnerAsync(shop);
        const string password = "Temporary-Passw0rd-Staff!";
        using var last = await owner.Http.PostAsJsonAsync(
            "/api/accounts", new CreateAccountRequest($"last-{Guid.NewGuid():N}@limits.test", "Counter", password), Ct);
        using var tooMany = await owner.Http.PostAsJsonAsync(
            "/api/accounts", new CreateAccountRequest($"more-{Guid.NewGuid():N}@limits.test", "Staff", password), Ct);

        Assert.Equal(HttpStatusCode.Created, last.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);
    }

    private async Task WaitForAdvisoryWaitersAsync(int count)
    {
        await using var observer = new NpgsqlConnection(fixture.AppConnectionString());
        await observer.OpenAsync(Ct);
        for (var attempt = 0; attempt < 300; attempt++)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND wait_event = 'advisory'", observer);
            if ((long)(await command.ExecuteScalarAsync(Ct))! >= count)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The requests never waited for the limit's lock.");
    }
}
