using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

public sealed class ShopUpdateTests(IntegrationFixture fixture)
{
    private const string StaleEdit = "urn:snapfix:problem:stale-edit";

    private static readonly UpdateShopRequest Edit =
        new("  Renamed Shop ", "Asia/Tokyo", "JPY", "ja-jp", Capacity: 3, Version: 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Who may write ---

    [Fact]
    public async Task Owner_can_save_the_whole_profile()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var _ = client;

        using var response = await PutAsync(client, Edit);

        var expected = new ShopResponse(shop.TenantId, "Renamed Shop", "Asia/Tokyo", "JPY", "ja-JP", 3, 2);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, await response.Content.ReadFromJsonAsync<ShopResponse>(Ct));
        Assert.Equal(expected, await GetAsync(client));
        Assert.Contains("Renamed Shop", await StoredRowAsync(shop), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staff_get_403_and_nothing_changes()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var staff = fixture.Api.CreateApiClient();
        await staff.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);
        var before = await StoredRowAsync(shop);

        // Signing in left a valid antiforgery token on the client, so only authorization can refuse this.
        using var response = await PutAsync(staff, Edit);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(before, await StoredRowAsync(shop));
        Assert.Equal(1, (await GetAsync(staff)).Version);
    }

    [Fact]
    public async Task Anonymous_requests_get_401_and_nothing_changes()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var anonymous = fixture.Api.CreateApiClient();
        await anonymous.RefreshAntiforgeryTokenAsync(Ct);
        var before = await StoredRowAsync(shop);

        using var response = await PutAsync(anonymous, Edit);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(before, await StoredRowAsync(shop));
    }

    [Fact]
    public async Task Staff_and_anonymous_requests_are_refused_before_their_input_is_checked()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var staff = fixture.Api.CreateApiClient();
        await staff.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);
        using var anonymous = fixture.Api.CreateApiClient();
        await anonymous.RefreshAntiforgeryTokenAsync(Ct);

        using var staffResponse = await PutJsonAsync(staff, "not json");
        using var anonymousResponse = await PutJsonAsync(anonymous, "not json");

        Assert.Equal(HttpStatusCode.Forbidden, staffResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
    }

    [Fact]
    public async Task An_owner_without_an_antiforgery_token_is_refused_and_nothing_changes()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var _ = client;
        client.RemoveAntiforgeryToken();
        var before = await StoredRowAsync(shop);

        using var response = await PutAsync(client, Edit);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            "urn:snapfix:problem:antiforgery", (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type);
        Assert.Equal(before, await StoredRowAsync(shop));
    }

    // --- Whose data ---

    [Fact]
    public async Task An_owner_changes_only_their_own_shop_even_when_naming_another()
    {
        var (_, clientA) = await SignedInOwnerAsync();
        var (shopB, clientB) = await SignedInOwnerAsync();
        using var disposeA = clientA;
        using var disposeB = clientB;
        var before = await StoredRowAsync(shopB);
        var seenByB = await GetAsync(clientB);

        // The tenant must come only from the cookie: an id in the body, query or header is ignored.
        using var request = new HttpRequestMessage(
            HttpMethod.Put, $"/api/shop?tenantId={shopB.TenantId}&id={shopB.TenantId}");
        request.Headers.Add("X-Tenant-Id", shopB.TenantId.ToString());
        request.Content = JsonContent.Create(new
        {
            id = shopB.TenantId,
            tenantId = shopB.TenantId,
            name = "Written by A",
            timeZone = "UTC",
            currency = "USD",
            locale = "en-US",
            capacity = 9,
            version = 1,
        });
        using var response = await clientA.Http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Written by A", (await GetAsync(clientA)).Name);
        Assert.Equal(before, await StoredRowAsync(shopB));
        Assert.Equal(seenByB, await GetAsync(clientB));
    }

    // --- Stale edits ---

    [Fact]
    public async Task Two_tabs_with_the_same_version_the_second_save_is_stale()
    {
        var (shop, firstTab) = await SignedInOwnerAsync();
        using var _ = firstTab;
        using var secondTab = fixture.Api.CreateApiClient();
        await secondTab.SignInAsync(shop, Ct);
        var loadedFirst = await GetAsync(firstTab);
        var loadedSecond = await GetAsync(secondTab);
        Assert.Equal(loadedFirst, loadedSecond);

        using var first = await PutAsync(firstTab, Edit with { Name = "First tab", Version = loadedFirst.Version });
        var saved = await StoredRowAsync(shop);
        using var second = await PutAsync(secondTab, Edit with { Name = "Second tab", Version = loadedSecond.Version });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertStaleAsync(second);
        Assert.Equal(saved, await StoredRowAsync(shop));
        Assert.Equal(
            new ShopResponse(shop.TenantId, "First tab", "Asia/Tokyo", "JPY", "ja-JP", 3, 2), await GetAsync(secondTab));
    }

    [Fact]
    public async Task A_save_with_unchanged_values_still_advances_the_version()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var shop = await GetAsync(client);
        var same = new UpdateShopRequest(shop.Name, shop.TimeZone, shop.Currency, shop.Locale, shop.Capacity, shop.Version);

        using var first = await PutAsync(client, same);
        using var second = await PutAsync(client, same);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertStaleAsync(second);
    }

    [Fact]
    public async Task A_version_from_the_future_is_stale_too()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var _ = client;
        var before = await StoredRowAsync(shop);

        using var response = await PutAsync(client, Edit with { Version = 2 });

        await AssertStaleAsync(response);
        Assert.Equal(before, await StoredRowAsync(shop));
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.OK)]
    public async Task A_save_that_waited_for_another_is_stale_only_if_the_other_committed(
        bool commit, HttpStatusCode expected)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var _ = client;

        // An independent transaction holds the row, so the request passes its first version check and waits.
        await using var other = await OpenAsync(shop.TenantId);
        await ExecuteAsync(other, "UPDATE shop_profiles SET name = 'Other save', version = version + 1");
        var request = PutAsync(client, Edit);
        await WaitUntilBlockedByAsync(other, request);
        await ExecuteAsync(other, commit ? "COMMIT" : "ROLLBACK");

        using var response = await request;

        Assert.Equal(expected, response.StatusCode);
        var shopNow = await GetAsync(client);
        Assert.Equal(commit ? "Other save" : "Renamed Shop", shopNow.Name);
        Assert.Equal(2, shopNow.Version);
        if (commit)
        {
            await AssertStaleAsync(response);
        }
    }

    // --- Input ---

    [Theory]
    [InlineData("name", "\"   \"")]
    [InlineData("name", "null")]
    [InlineData("timeZone", "\"Not/AZone\"")]
    [InlineData("timeZone", "null")]
    [InlineData("currency", "\"ZZZ\"")]
    [InlineData("currency", "\"usd\"")]
    [InlineData("locale", "\"xx-NOTREAL\"")]
    [InlineData("locale", "\"\"")]
    [InlineData("capacity", "0")]
    [InlineData("capacity", "101")]
    [InlineData("version", "0")]
    [InlineData("version", "-1")]
    public async Task Invalid_values_give_400_for_that_field_and_nothing_changes(string field, string json)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var _ = client;
        var before = await StoredRowAsync(shop);

        using var response = await PutJsonAsync(client, Body(field, json));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct);
        Assert.Equal([field], problem!.Errors.Keys);
        Assert.Equal(before, await StoredRowAsync(shop));
    }

    [Theory]
    [InlineData("version", null)]
    [InlineData("capacity", null)]
    [InlineData("name", null)]
    [InlineData("version", "\"1\"")]
    [InlineData("version", "1.5")]
    [InlineData("version", "null")]
    [InlineData("version", "99999999999")]
    [InlineData("capacity", "1.5")]
    public async Task Missing_or_malformed_fields_give_400_and_nothing_changes(string field, string? json)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var _ = client;
        var before = await StoredRowAsync(shop);

        using var response = await PutJsonAsync(client, Body(field, json));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(before, await StoredRowAsync(shop));
    }

    [Fact]
    public async Task Invalid_input_is_reported_before_a_stale_version()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;

        using var response = await PutAsync(client, Edit with { Capacity = 0, Version = 99 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_owner_can_read_and_correct_an_invalid_stored_zone_and_currency()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var _ = client;
        await using (var connection = await OpenAsync(shop.TenantId))
        {
            await ExecuteAsync(connection, "UPDATE shop_profiles SET time_zone = 'Not/AZone', currency = 'ZZZ'; COMMIT");
        }

        Assert.Equal("Not/AZone", (await GetAsync(client)).TimeZone);
        using var response = await PutAsync(client, Edit);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Asia/Tokyo", (await GetAsync(client)).TimeZone);
    }

    [Fact]
    public async Task A_missing_profile_gives_404()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var _ = client;
        await using (var connection = await OpenAsync(shop.TenantId))
        {
            await ExecuteAsync(connection, "DELETE FROM shop_profiles; COMMIT");
        }

        using var response = await PutAsync(client, Edit);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("capacity = 0", "ck_shop_profiles_capacity")]
    [InlineData("capacity = 101", "ck_shop_profiles_capacity")]
    [InlineData("version = 0", "ck_shop_profiles_version")]
    public async Task The_database_rejects_invalid_capacity_and_version(string assignment, string constraint)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await using var connection = await OpenAsync(shop.TenantId);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(connection, $"UPDATE shop_profiles SET {assignment}"));

        Assert.Equal(constraint, error.ConstraintName);
    }

    // --- Helpers ---

    private async Task<(TestShop Shop, ApiClient Client)> SignedInOwnerAsync()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return (shop, client);
    }

    private static Task<HttpResponseMessage> PutAsync(ApiClient client, UpdateShopRequest request) =>
        client.Http.PutAsJsonAsync("/api/shop", request, Ct);

    private static async Task<HttpResponseMessage> PutJsonAsync(ApiClient client, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.Http.PutAsync("/api/shop", content, Ct);
    }

    private static async Task<ShopResponse> GetAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<ShopResponse>("/api/shop", Ct))!;

    private static async Task AssertStaleAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(StaleEdit, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type);
    }

    /// <summary>A valid body with one field replaced by raw JSON, or left out when it is null.</summary>
    private static string Body(string field, string? json)
    {
        var fields = new Dictionary<string, string?>
        {
            ["name"] = "\"Shop\"",
            ["timeZone"] = "\"UTC\"",
            ["currency"] = "\"EUR\"",
            ["locale"] = "\"en\"",
            ["capacity"] = "2",
            ["version"] = "1",
            [field] = json,
        };
        return "{" + string.Join(",", fields.Where(f => f.Value is not null).Select(f => $"\"{f.Key}\":{f.Value}")) + "}";
    }

    /// <summary>The whole stored row, read past the API as the app role under the shop's tenant.</summary>
    private async Task<string> StoredRowAsync(TestShop shop)
    {
        await using var connection = await OpenAsync(shop.TenantId);
        await using var command = new NpgsqlCommand("SELECT to_jsonb(p)::text FROM shop_profiles p", connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>A connection with an open transaction for the tenant.</summary>
    private async Task<NpgsqlConnection> OpenAsync(Guid tenantId)
    {
        var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await ExecuteAsync(connection, "BEGIN");
        await using var command = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection);
        command.Parameters.AddWithValue("tenant", tenantId.ToString());
        await command.ExecuteNonQueryAsync(Ct);
        return connection;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task WaitUntilBlockedByAsync(NpgsqlConnection blocker, Task request)
    {
        await using var observer = new NpgsqlConnection(fixture.AppConnectionString());
        await observer.OpenAsync(Ct);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await using var command = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE @pid = ANY (pg_blocking_pids(pid)))", observer);
            command.Parameters.AddWithValue("pid", blocker.ProcessID);
            if ((bool)(await command.ExecuteScalarAsync(Ct))!)
            {
                return;
            }

            Assert.False(request.IsCompleted, "The request finished without waiting for the row lock.");
            await Task.Delay(25, Ct);
        }

        Assert.Fail("The request never waited for the row lock.");
    }
}
