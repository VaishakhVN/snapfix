using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using SnapFix.Api.Development;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

public sealed class WeeklyHoursTests(IntegrationFixture fixture)
{
    private const string StaleEdit = "urn:snapfix:problem:stale-edit";
    private const string ShopConfiguration = "urn:snapfix:problem:shop-configuration";

    // Monday with a lunch break, and a late Friday that meets Saturday at midnight.
    private static readonly WeeklyPeriod[] Week =
        [new(1, 540, 720), new(1, 780, 1020), new(5, 1080, 1440), new(6, 0, 120)];

    private static readonly WeeklyPeriod[] OtherWeek = [new(2, 600, 660), new(7, 0, 1440)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Saving and reading ---

    [Fact]
    public async Task A_new_shop_has_an_empty_week_at_version_one()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;

        var hours = await GetAsync(client);

        Assert.Equal(1, hours.Version);
        Assert.Empty(hours.Periods);
    }

    [Fact]
    public async Task Owner_can_save_a_week_and_read_it_back_in_order()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;

        using var response = await PutAsync(client, 1, [.. Week.Reverse()]);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = (await response.Content.ReadFromJsonAsync<WeeklyHoursResponse>(Ct))!;
        Assert.Equal(2, saved.Version);
        Assert.Equal(Week, saved.Periods);
        var read = await GetAsync(client);
        Assert.Equal(2, read.Version);
        Assert.Equal(Week, read.Periods);
    }

    [Fact]
    public async Task Saving_replaces_the_whole_week_and_can_empty_it()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;

        (await PutAsync(client, 1, Week)).EnsureSuccessStatusCode();
        (await PutAsync(client, 2, OtherWeek)).EnsureSuccessStatusCode();
        Assert.Equal(OtherWeek, (await GetAsync(client)).Periods);

        (await PutAsync(client, 3, [])).EnsureSuccessStatusCode();
        var empty = await GetAsync(client);
        Assert.Equal(4, empty.Version);
        Assert.Empty(empty.Periods);
    }

    [Fact]
    public async Task Hours_and_profile_have_separate_versions()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;

        (await PutAsync(client, 1, Week)).EnsureSuccessStatusCode();
        using var profile = await client.Http.PutAsJsonAsync(
            "/api/shop", new UpdateShopRequest("Shop", "UTC", "EUR", "en", 2, Version: 1), Ct);

        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.Equal(2, (await GetAsync(client)).Version);
        Assert.Equal(Week, (await GetAsync(client)).Periods);
    }

    // --- Who may write, and whose data ---

    [Fact]
    public async Task Staff_can_read_but_get_403_on_saving_and_nothing_changes()
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        (await PutAsync(owner, 1, Week)).EnsureSuccessStatusCode();
        using var staff = fixture.Api.CreateApiClient();
        await staff.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);
        var before = await StoredAsync(shop);

        // The client holds a valid antiforgery token, so only authorization can refuse this.
        using var response = await PutAsync(staff, 2, OtherWeek);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, await StoredAsync(shop));
        Assert.Equal(Week, (await GetAsync(staff)).Periods);
    }

    [Fact]
    public async Task Anonymous_requests_get_401_and_nothing_changes()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var anonymous = fixture.Api.CreateApiClient();
        await anonymous.RefreshAntiforgeryTokenAsync(Ct);
        var before = await StoredAsync(shop);

        using var put = await PutAsync(anonymous, 1, Week);
        using var get = await anonymous.Http.GetAsync("/api/shop/hours", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, put.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        Assert.Equal(before, await StoredAsync(shop));
    }

    [Fact]
    public async Task An_owner_without_an_antiforgery_token_is_refused_and_nothing_changes()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        client.RemoveAntiforgeryToken();
        var before = await StoredAsync(shop);

        using var response = await PutAsync(client, 1, Week);

        Assert.Equal("urn:snapfix:problem:antiforgery", await ProblemTypeAsync(response, HttpStatusCode.BadRequest));
        Assert.Equal(before, await StoredAsync(shop));
    }

    [Fact]
    public async Task An_owner_replaces_only_their_own_week_even_when_naming_another_shop()
    {
        var (shopA, clientA) = await SignedInOwnerAsync();
        var (shopB, clientB) = await SignedInOwnerAsync();
        using var disposeA = clientA;
        using var disposeB = clientB;
        (await PutAsync(clientB, 1, OtherWeek)).EnsureSuccessStatusCode();
        var before = await StoredAsync(shopB);

        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/shop/hours?tenantId={shopB.TenantId}");
        request.Headers.Add("X-Tenant-Id", shopB.TenantId.ToString());
        request.Content = JsonContent.Create(new { tenantId = shopB.TenantId, version = 1, periods = Week });
        using var response = await clientA.Http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Week, (await GetAsync(clientA)).Periods);
        Assert.Equal(before, await StoredAsync(shopB));
        Assert.Equal(OtherWeek, (await GetAsync(clientB)).Periods);
        Assert.NotEqual(await StoredAsync(shopA), await StoredAsync(shopB));
    }

    [Theory]
    [InlineData("INSERT INTO opening_periods VALUES (@other, 1, 0, 60)")]
    [InlineData("INSERT INTO shop_schedules VALUES (@other, 1)")]
    public async Task The_database_rejects_rows_for_another_shop(string sql)
    {
        var shopA = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var shopB = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await using var connection = await fixture.OpenTenantTransactionAsync(shopA.TenantId, Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("other", shopB.TenantId);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    // --- Stale edits and races ---

    [Fact]
    public async Task Two_tabs_with_the_same_version_the_second_save_is_stale()
    {
        var (shop, firstTab) = await SignedInOwnerAsync();
        using var dispose = firstTab;
        using var secondTab = fixture.Api.CreateApiClient();
        await secondTab.SignInAsync(shop, Ct);
        var version = (await GetAsync(firstTab)).Version;
        Assert.Equal(version, (await GetAsync(secondTab)).Version);

        using var first = await PutAsync(firstTab, version, Week);
        using var second = await PutAsync(secondTab, version, OtherWeek);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(StaleEdit, await ProblemTypeAsync(second, HttpStatusCode.Conflict));
        var now = await GetAsync(secondTab);
        Assert.Equal(2, now.Version);
        Assert.Equal(Week, now.Periods);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.OK)]
    public async Task A_save_that_waited_for_another_is_stale_only_if_the_other_committed(
        bool commit, HttpStatusCode expected)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;

        await using var other = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await other.ExecuteAsync("UPDATE shop_schedules SET version = version + 1", Ct);
        await other.ExecuteAsync(
            $"INSERT INTO opening_periods VALUES ('{shop.TenantId}', 2, 600, 660), ('{shop.TenantId}', 7, 0, 1440)", Ct);
        var request = PutAsync(client, 1, Week);
        await fixture.WaitUntilBlockedByAsync(other, request, Ct);
        await other.ExecuteAsync(commit ? "COMMIT" : "ROLLBACK", Ct);

        using var response = await request;

        Assert.Equal(expected, response.StatusCode);
        var now = await GetAsync(client);
        Assert.Equal(2, now.Version);
        Assert.Equal(commit ? OtherWeek : Week, now.Periods); // one whole week, never a mixture
    }

    [Fact]
    public async Task Of_many_simultaneous_saves_exactly_one_wins_with_its_whole_week()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var weeks = Enumerable.Range(1, 8)
            .Select(i => new WeeklyPeriod[] { new(1, i, i + 100), new(3, 200 + i, 300 + i), new(5, 400 + i, 500 + i) })
            .ToList();

        var responses = await Task.WhenAll(weeks.Select(w => PutAsync(client, 1, w)));

        var winner = Assert.Single(responses.Index(), r => r.Item.StatusCode == HttpStatusCode.OK).Index;
        Assert.All(
            responses.Index().Where(r => r.Index != winner),
            r => Assert.Equal(HttpStatusCode.Conflict, r.Item.StatusCode));
        var now = await GetAsync(client);
        Assert.Equal(2, now.Version);
        Assert.Equal(weeks[winner], now.Periods);
    }

    [Fact]
    public async Task A_save_that_fails_after_advancing_the_version_restores_both_version_and_week()
    {
        // A separate database, so the failing trigger affects nothing else.
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator);
        await using var api = new SnapFixApiFactory(app);
        await ShopProvisioner.EnsureRolesAsync(api.Services);
        var shop = await TestShop.CreateAsync(api.Services, Ct);
        using var client = api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        (await PutAsync(client, 1, Week)).EnsureSuccessStatusCode();

        await using (var connection = new NpgsqlConnection(migrator))
        {
            await connection.OpenAsync(Ct);
            await connection.ExecuteAsync(
                """
                CREATE FUNCTION fail_insert() RETURNS trigger LANGUAGE plpgsql AS
                  $$ BEGIN RAISE EXCEPTION 'insert refused'; END $$;
                CREATE TRIGGER fail_insert AFTER INSERT ON opening_periods FOR EACH ROW EXECUTE FUNCTION fail_insert();
                """, Ct);
        }

        using var response = await PutAsync(client, 2, OtherWeek);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var now = await GetAsync(client);
        Assert.Equal(2, now.Version);
        Assert.Equal(Week, now.Periods);
    }

    // --- Missing header ---

    [Fact]
    public async Task A_missing_header_is_a_logged_configuration_error_not_a_stale_edit_or_a_closed_week()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await using (var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct))
        {
            await connection.ExecuteAsync("DELETE FROM shop_schedules; COMMIT", Ct);
        }

        using var logs = new CapturedLogs();
        await using var api = fixture.Api.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        using var client = new ApiClient(api.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }));
        await client.SignInAsync(shop, Ct);

        using var get = await client.Http.GetAsync("/api/shop/hours", Ct);
        using var put = await PutAsync(client, 1, Week);

        Assert.Equal(ShopConfiguration, await ProblemTypeAsync(get, HttpStatusCode.InternalServerError));
        Assert.Equal(ShopConfiguration, await ProblemTypeAsync(put, HttpStatusCode.InternalServerError));
        Assert.Equal(2, logs.Errors.Count(e => e.Contains($"{shop.TenantId}", StringComparison.Ordinal)));
    }

    // --- Input ---

    [Theory]
    [InlineData("""[{"weekday":0,"opensMinute":0,"closesMinute":60}]""")]
    [InlineData("""[{"weekday":8,"opensMinute":0,"closesMinute":60}]""")]
    [InlineData("""[{"weekday":1,"opensMinute":-1,"closesMinute":60}]""")]
    [InlineData("""[{"weekday":1,"opensMinute":60,"closesMinute":60}]""")]
    [InlineData("""[{"weekday":1,"opensMinute":120,"closesMinute":60}]""")]
    [InlineData("""[{"weekday":1,"opensMinute":1080,"closesMinute":120}]""")] // crosses midnight
    [InlineData("""[{"weekday":1,"opensMinute":1440,"closesMinute":1440}]""")] // 24:00 as a start
    [InlineData("""[{"weekday":1,"opensMinute":0,"closesMinute":1441}]""")]
    [InlineData("""[{"weekday":1,"opensMinute":0,"closesMinute":60},{"weekday":1,"opensMinute":59,"closesMinute":90}]""")]
    [InlineData("""[{"weekday":1,"opensMinute":0,"closesMinute":60},{"weekday":1,"opensMinute":0,"closesMinute":60}]""")]
    [InlineData("[null]")]
    [InlineData("null")]
    public async Task Invalid_weeks_give_400_for_periods_and_nothing_changes(string periods) =>
        await AssertInvalidAsync($$"""{"version":1,"periods":{{periods}}}""", "periods");

    [Fact]
    public async Task Touching_periods_are_rejected_with_advice_to_combine_them() =>
        Assert.Contains("combine", await AssertInvalidAsync(
            """
            {"version":1,"periods":[{"weekday":3,"opensMinute":540,"closesMinute":720},
                                    {"weekday":3,"opensMinute":720,"closesMinute":1020}]}
            """, "periods"), StringComparison.Ordinal);

    [Fact]
    public async Task Five_periods_in_a_day_are_rejected_and_four_are_accepted()
    {
        var five = Enumerable.Range(0, 5).Select(i => new WeeklyPeriod(4, i * 100, (i * 100) + 50)).ToArray();
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;

        using var rejected = await PutAsync(client, 1, five);
        using var accepted = await PutAsync(client, 1, five[..4]);

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task Invalid_versions_give_400(string version) =>
        await AssertInvalidAsync($$"""{"version":{{version}},"periods":[]}""", "version");

    [Theory]
    [InlineData("""{"periods":[]}""")]
    [InlineData("""{"version":1}""")]
    [InlineData("""{"version":"1","periods":[]}""")]
    [InlineData("""{"version":1.5,"periods":[]}""")]
    [InlineData("""{"version":1,"periods":[{"weekday":1,"opensMinute":0}]}""")]
    [InlineData("""{"version":1,"periods":[{"weekday":1,"opensMinute":0.5,"closesMinute":60}]}""")]
    [InlineData("not json")]
    public async Task Missing_or_malformed_fields_give_400_and_nothing_changes(string json) =>
        await AssertInvalidAsync(json, field: null);

    [Theory]
    [InlineData("0, 0, 60", "ck_opening_periods_weekday")]
    [InlineData("8, 0, 60", "ck_opening_periods_weekday")]
    [InlineData("1, -1, 60", "ck_opening_periods_minutes")]
    [InlineData("1, 0, 1441", "ck_opening_periods_minutes")]
    [InlineData("1, 1440, 1440", "ck_opening_periods_minutes")]
    [InlineData("1, 60, 60", "ck_opening_periods_minutes")]
    public async Task The_database_rejects_invalid_single_rows(string values, string constraint)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => connection.ExecuteAsync($"INSERT INTO opening_periods VALUES ('{shop.TenantId}', {values})", Ct));

        Assert.Equal(constraint, error.ConstraintName);
    }

    // --- Helpers ---

    private async Task<string> AssertInvalidAsync(string json, string? field)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var before = await StoredAsync(shop);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await client.Http.PutAsync("/api/shop/hours", content, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await StoredAsync(shop));
        if (field is null)
        {
            return string.Empty;
        }

        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!;
        Assert.Equal([field], problem.Errors.Keys);
        return string.Join(" ", problem.Errors[field]);
    }

    private async Task<(TestShop Shop, ApiClient Client)> SignedInOwnerAsync()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return (shop, client);
    }

    private static Task<HttpResponseMessage> PutAsync(ApiClient client, int version, IReadOnlyList<WeeklyPeriod> periods) =>
        client.Http.PutAsJsonAsync("/api/shop/hours", new UpdateWeeklyHoursRequest(version, periods), Ct);

    private static async Task<WeeklyHoursResponse> GetAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<WeeklyHoursResponse>("/api/shop/hours", Ct))!;

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type;
    }

    /// <summary>The stored header and every stored period, read past the API.</summary>
    private Task<string> StoredAsync(TestShop shop) => fixture.ReadAsTenantAsync(
        shop.TenantId,
        """
        SELECT s.tenant_id || ' v' || s.version || ' ' || COALESCE((
            SELECT string_agg(weekday || ':' || opens_minute || '-' || closes_minute, ',' ORDER BY weekday, opens_minute)
            FROM opening_periods), 'empty')
        FROM shop_schedules s
        """,
        Ct);

    private static async Task MigrateAsync(string migrator)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, migrator);
        await using var db = new AppDbContext(options.Options, new TenantContext());
        await db.Database.MigrateAsync(Ct);
    }

    private sealed class CapturedLogs : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _errors = new();

        public IReadOnlyCollection<string> Errors => _errors;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                _errors.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
