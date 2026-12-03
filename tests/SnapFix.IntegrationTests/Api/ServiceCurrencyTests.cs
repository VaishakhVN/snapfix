using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// A price must never change meaning. These tests race a currency change against a price save in both
/// commit orderings, using independent PostgreSQL transactions. Test shops start in EUR.
/// </summary>
public sealed class ServiceCurrencyTests(IntegrationFixture fixture)
{
    private const string CurrencyInUse = "urn:snapfix:problem:currency-in-use";
    private const string CurrencyChanged = "urn:snapfix:problem:currency-changed";
    private const string StaleEdit = "urn:snapfix:problem:stale-edit";

    private static readonly CreateServiceRequest Priced = new("Screen", 45, "50", "90", "EUR");
    private static readonly CreateServiceRequest Unpriced = new("Screen", 45, null, null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- One after the other ---

    [Theory]
    [InlineData("50", "90")]
    [InlineData("25", "25")]
    [InlineData("0", "0")] // free is a price
    public async Task A_currency_change_is_refused_while_any_service_has_a_price_and_allowed_once_cleared(string min, string max)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        await CreateAsync(client, Unpriced);
        var priced = await CreateAsync(client, Priced with { PriceMin = min, PriceMax = max });
        var before = await StoredAsync(shop);

        using var refused = await PutShopAsync(client, "USD", version: 1);

        Assert.Equal(CurrencyInUse, await ProblemTypeAsync(refused));
        Assert.Equal(before, await StoredAsync(shop));

        using var cleared = await PutServiceAsync(client, priced.Id, new(1, "Screen", 45, null, null));
        using var allowed = await PutShopAsync(client, "USD", version: 1);

        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal("USD", (await GetShopAsync(client)).Currency);
    }

    [Fact]
    public async Task Deleting_the_last_priced_service_also_allows_the_change()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var priced = await CreateAsync(client, Priced);

        (await client.Http.DeleteAsync($"/api/shop/services/{priced.Id}?version=1", Ct)).EnsureSuccessStatusCode();
        using var allowed = await PutShopAsync(client, "USD", version: 1);

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Other_profile_settings_stay_editable_while_services_have_prices()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var service = await CreateAsync(client, Priced);

        using var response = await client.Http.PutAsJsonAsync(
            "/api/shop", new UpdateShopRequest("New name", "Asia/Tokyo", "EUR", "ja-JP", 7, 1), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([service], await ListAsync(client)); // the prices are exactly as before
    }

    [Fact]
    public async Task Another_shop_can_change_currency_while_mine_has_prices()
    {
        var (shopA, ownerA) = await SignedInOwnerAsync();
        var (_, ownerB) = await SignedInOwnerAsync();
        using var disposeA = ownerA;
        using var disposeB = ownerB;
        await CreateAsync(ownerA, Priced);
        var before = await StoredAsync(shopA);

        using var changed = await PutShopAsync(ownerB, "JPY", version: 1);
        using var priced = await ownerB.Http.PostAsJsonAsync(
            "/api/shop/services", new CreateServiceRequest("Screen", 45, "5000", "5000", "JPY"), Ct);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.Created, priced.StatusCode);
        Assert.Equal("5000", (await priced.Content.ReadFromJsonAsync<ServiceResponse>(Ct))!.PriceMin);
        Assert.Equal(before, await StoredAsync(shopA));
    }

    [Fact]
    public async Task A_price_entered_in_a_currency_the_shop_no_longer_uses_is_refused()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var service = await CreateAsync(client, Unpriced);
        (await PutShopAsync(client, "USD", version: 1)).EnsureSuccessStatusCode();
        var before = await StoredAsync(shop);

        // The owner's form still shows euros.
        using var create = await PostServiceAsync(client, Priced);
        using var update = await PutServiceAsync(client, service.Id, new(1, "Screen", 45, "50", "90", "EUR"));

        Assert.Equal(CurrencyChanged, await ProblemTypeAsync(create));
        Assert.Equal(CurrencyChanged, await ProblemTypeAsync(update));
        Assert.Equal(before, await StoredAsync(shop));
    }

    [Fact]
    public async Task A_missing_or_stale_service_is_reported_before_a_currency_conflict()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var service = await CreateAsync(client, Unpriced);

        using var missing = await PutServiceAsync(client, Guid.NewGuid(), new(1, "Screen", 45, "50", "90", "USD"));
        using var stale = await PutServiceAsync(client, service.Id, new(9, "Screen", 45, "50", "90", "USD"));
        using var currency = await PutServiceAsync(client, service.Id, new(1, "Screen", 45, "50", "90", "USD"));

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(StaleEdit, await ProblemTypeAsync(stale));
        Assert.Equal(CurrencyChanged, await ProblemTypeAsync(currency));
    }

    // --- Racing: the currency change commits (or rolls back) first ---

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_price_save_waits_for_a_currency_change_and_fails_only_if_it_commits(bool isCreate, bool commit)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var existing = await CreateAsync(client, Unpriced);
        var before = await StoredAsync(shop);

        // The save has already seen EUR as the shop's currency when it starts to wait.
        await using var other = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await other.ExecuteAsync("UPDATE shop_profiles SET currency = 'USD', version = version + 1", Ct);
        var request = isCreate
            ? PostServiceAsync(client, Priced)
            : PutServiceAsync(client, existing.Id, new(1, "Screen", 45, "50", "90", "EUR"));
        await fixture.WaitUntilBlockedByAsync(other, request, Ct);
        await other.ExecuteAsync(commit ? "COMMIT" : "ROLLBACK", Ct);

        using var response = await request;

        if (commit)
        {
            Assert.Equal(CurrencyChanged, await ProblemTypeAsync(response));
            Assert.Equal("USD", (await GetShopAsync(client)).Currency);
            Assert.Equal(before[..before.IndexOf('|', StringComparison.Ordinal)], (await StoredAsync(shop)).Split('|')[0]);
        }
        else
        {
            Assert.True(response.IsSuccessStatusCode);
            Assert.Equal("EUR", (await GetShopAsync(client)).Currency);
            Assert.Contains(await ListAsync(client), s => s is { PriceMin: "50.00", Currency: "EUR" });
        }
    }

    // --- Racing: the price save commits (or rolls back) first ---

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_currency_change_waits_for_a_price_save_and_fails_only_if_it_commits(bool isCreate, bool commit)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        await CreateAsync(client, Unpriced);

        await using var other = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await other.ExecuteAsync(
            isCreate
                ? $"""
                   INSERT INTO services (tenant_id, id, name, duration_minutes, price_min, price_max, price_currency, version)
                   VALUES ('{shop.TenantId}', gen_random_uuid(), 'Racing', 30, 0, 0, 'EUR', 1)
                   """
                : "UPDATE services SET price_min = 0, price_max = 0, price_currency = 'EUR', version = version + 1",
            Ct);
        var request = PutShopAsync(client, "USD", version: 1);
        await fixture.WaitUntilBlockedByAsync(other, request, Ct);
        await other.ExecuteAsync(commit ? "COMMIT" : "ROLLBACK", Ct);

        using var response = await request;

        var now = await GetShopAsync(client);
        if (commit)
        {
            Assert.Equal(CurrencyInUse, await ProblemTypeAsync(response));
            Assert.Equal(("EUR", 1), (now.Currency, now.Version));
            Assert.Contains(await ListAsync(client), s => s is { PriceMin: "0.00", Currency: "EUR" });
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(("USD", 2), (now.Currency, now.Version));
            Assert.All(await ListAsync(client), s => Assert.Null(s.Currency));
        }
    }

    [Fact]
    public async Task Of_a_simultaneous_price_save_and_currency_change_exactly_one_succeeds()
    {
        for (var run = 0; run < 15; run++)
        {
            var (_, client) = await SignedInOwnerAsync();
            using var dispose = client;

            var save = PostServiceAsync(client, Priced);
            var change = PutShopAsync(client, "USD", version: 1);
            using var saved = await save;
            using var changed = await change;

            Assert.NotEqual(saved.IsSuccessStatusCode, changed.IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.Conflict, saved.IsSuccessStatusCode ? changed.StatusCode : saved.StatusCode);
            var shop = await GetShopAsync(client);
            Assert.All(await ListAsync(client), s => Assert.Equal(shop.Currency, s.Currency));
        }
    }

    [Fact]
    public async Task A_price_save_does_not_wait_for_an_unrelated_profile_edit()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        await using var other = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await other.ExecuteAsync("UPDATE shop_profiles SET name = 'Unsaved', capacity = 5, version = version + 1", Ct);

        using var response = await PostServiceAsync(client, Priced).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // --- The constraint itself, which EF Core's model cannot see ---

    [Fact]
    public async Task The_currency_key_exists_validated_and_without_cascades()
    {
        await using var connection = new NpgsqlConnection(fixture.MigratorConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT pg_get_constraintdef(oid) || ' validated=' || convalidated::text || ' update=' || confupdtype::text || ' delete=' || confdeltype::text
            FROM pg_constraint WHERE conname = 'fk_services_shop_currency' AND conrelid = 'services'::regclass
            """, connection);

        Assert.Equal(
            "FOREIGN KEY (tenant_id, price_currency) REFERENCES shop_profiles(tenant_id, currency) "
            + "validated=true update=a delete=a",
            await command.ExecuteScalarAsync(Ct));
    }

    // --- Helpers ---

    private async Task<(TestShop Shop, ApiClient Client)> SignedInOwnerAsync()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return (shop, client);
    }

    private static async Task<ServiceResponse> CreateAsync(ApiClient client, CreateServiceRequest request)
    {
        using var response = await PostServiceAsync(client, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ServiceResponse>(Ct))!;
    }

    private static Task<HttpResponseMessage> PostServiceAsync(ApiClient client, CreateServiceRequest request) =>
        client.Http.PostAsJsonAsync("/api/shop/services", request, Ct);

    private static Task<HttpResponseMessage> PutServiceAsync(ApiClient client, Guid id, UpdateServiceRequest request) =>
        client.Http.PutAsJsonAsync($"/api/shop/services/{id}", request, Ct);

    private static Task<HttpResponseMessage> PutShopAsync(ApiClient client, string currency, int version) =>
        client.Http.PutAsJsonAsync("/api/shop", new UpdateShopRequest("Shop", "UTC", currency, "en", 1, version), Ct);

    private static async Task<ShopResponse> GetShopAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<ShopResponse>("/api/shop", Ct))!;

    private static async Task<List<ServiceResponse>> ListAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<List<ServiceResponse>>("/api/shop/services", Ct))!;

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        if (problem.Type != StaleEdit)
        {
            Assert.False(string.IsNullOrWhiteSpace(problem.Detail)); // says what to do next
        }

        return problem.Type;
    }

    /// <summary>The stored services, then the stored profile, read past the API.</summary>
    private Task<string> StoredAsync(TestShop shop) => fixture.ReadAsTenantAsync(
        shop.TenantId,
        """
        SELECT COALESCE((SELECT string_agg(to_jsonb(s)::text, ',' ORDER BY id) FROM services s), 'none')
               || '|' || (SELECT to_jsonb(p)::text FROM shop_profiles p)
        """,
        Ct);
}
