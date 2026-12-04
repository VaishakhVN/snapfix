using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>Test shops use EUR. See <see cref="ServiceCurrencyTests"/> for currency changes.</summary>
public sealed class ServiceTests(IntegrationFixture fixture)
{
    private const string StaleEdit = "urn:snapfix:problem:stale-edit";

    private static readonly CreateServiceRequest Screen = new("  Screen repair ", 45, "50", "90.5", "EUR");
    private static readonly CreateServiceRequest Quote = new("Water damage", 60, null, null);
    private static readonly CreateServiceRequest Free = new("Diagnostic", 20, "0", "0", "EUR");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Saving and reading ---

    [Fact]
    public async Task Services_are_read_back_by_name_at_display_precision()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        Assert.Empty(await ListAsync(client));

        var quote = await CreateAsync(client, Quote);
        var screen = await CreateAsync(client, Screen);

        Assert.Equal(new ServiceResponse(screen.Id, 1, "Screen repair", 45, "50.00", "90.50", "EUR"), screen);
        Assert.Equal([screen, quote], await ListAsync(client));
    }

    [Fact]
    public async Task Free_and_unpriced_stay_different_in_storage_and_responses()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;

        var free = await CreateAsync(client, Free);
        var quote = await CreateAsync(client, Quote);

        Assert.Equal(("0.00", "0.00", "EUR"), (free.PriceMin, free.PriceMax, free.Currency));
        Assert.Equal((null, null, null), (quote.PriceMin, quote.PriceMax, quote.Currency));
        Assert.Equal([free, quote], await ListAsync(client));
        Assert.Equal(
            "Diagnostic=0.000/0.000/EUR,Water damage=null/null/null",
            await fixture.ReadAsTenantAsync(shop.TenantId, """
                SELECT string_agg(name || '=' || COALESCE(price_min::text, 'null') || '/' || COALESCE(price_max::text, 'null')
                                  || '/' || COALESCE(price_currency, 'null'), ',' ORDER BY name) FROM services
                """, Ct));
    }

    [Fact]
    public async Task A_service_can_move_between_unpriced_free_fixed_and_range()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var service = await CreateAsync(client, Quote);
        (string? Min, string? Max)[] prices = [("0", "0"), ("25", "25"), ("25", "40"), (null, null), ("10", "10")];

        for (var i = 0; i < prices.Length; i++)
        {
            var (min, max) = prices[i];
            using var response = await PutAsync(
                client, service.Id, new(i + 1, "Water damage", 60, min, max, min is null ? null : "EUR"));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var now = Assert.Single(await ListAsync(client));
            Assert.Equal(i + 2, now.Version);
            Assert.Equal(min is null ? null : $"{min}.00", now.PriceMin);
            Assert.Equal(max is null ? null : $"{max}.00", now.PriceMax);
            Assert.Equal(min is null ? null : "EUR", now.Currency);
        }
    }

    [Fact]
    public async Task Editing_one_service_leaves_others_alone_and_deleting_is_permanent()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var screen = await CreateAsync(client, Screen);
        var other = await CreateAsync(client, Quote);

        using var edit = await PutAsync(client, screen.Id, new(1, "Battery", 1440, "1", "2", "EUR"));
        Assert.Equal(
            [new ServiceResponse(screen.Id, 2, "Battery", 1440, "1.00", "2.00", "EUR"), other], await ListAsync(client));

        using var delete = await DeleteAsync(client, screen.Id, 2);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal([other], await ListAsync(client));

        // It is archived, because bookings may refer to it, and its price cannot hold back a currency change.
        Assert.Equal("Battery/3/true", await fixture.ReadAsTenantAsync(
            shop.TenantId,
            $"SELECT name || '/' || version || '/' || (archived_at IS NOT NULL AND price_min IS NULL AND price_currency IS NULL) FROM services WHERE id = '{screen.Id}'",
            Ct));
    }

    // --- Who may write ---

    [Fact]
    public async Task Staff_can_read_but_get_403_on_every_write_and_nothing_changes()
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        var service = await CreateAsync(owner, Screen);
        using var staff = fixture.Api.CreateApiClient();
        await staff.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);
        var before = await StoredAsync(shop);

        // The client holds a valid antiforgery token, so only authorization can refuse these.
        await AssertEveryWriteAsync(staff, service, HttpStatusCode.Forbidden);

        Assert.Equal(before, await StoredAsync(shop));
        Assert.Equal([service], await ListAsync(staff));
    }

    [Fact]
    public async Task Anonymous_requests_get_401_and_nothing_changes()
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        var service = await CreateAsync(owner, Screen);
        using var anonymous = fixture.Api.CreateApiClient();
        await anonymous.RefreshAntiforgeryTokenAsync(Ct);
        var before = await StoredAsync(shop);

        await AssertEveryWriteAsync(anonymous, service, HttpStatusCode.Unauthorized);
        using var list = await anonymous.Http.GetAsync("/api/shop/services", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(before, await StoredAsync(shop));
    }

    [Fact]
    public async Task An_owner_without_an_antiforgery_token_is_refused_and_nothing_changes()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var service = await CreateAsync(client, Screen);
        client.RemoveAntiforgeryToken();
        var before = await StoredAsync(shop);

        await AssertEveryWriteAsync(client, service, HttpStatusCode.BadRequest);

        Assert.Equal(before, await StoredAsync(shop));
    }

    // --- Whose data ---

    [Fact]
    public async Task Another_shops_service_cannot_be_seen_edited_or_deleted_and_looks_like_it_does_not_exist()
    {
        var (_, ownerA) = await SignedInOwnerAsync();
        var (shopB, ownerB) = await SignedInOwnerAsync();
        using var disposeA = ownerA;
        using var disposeB = ownerB;
        var serviceA = await CreateAsync(ownerA, Quote); // so "has services" cannot stand in for "has this service"
        var serviceB = await CreateAsync(ownerB, Screen);
        var before = await StoredAsync(shopB);

        using var put = await PutAsync(ownerA, serviceB.Id, new(1, "Written by A", 5, "1", "1", "EUR"));
        using var delete = await DeleteAsync(ownerA, serviceB.Id, 1);
        using var unknown = await DeleteAsync(ownerA, Guid.NewGuid(), 1);

        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(await ComparableProblemAsync(unknown), await ComparableProblemAsync(delete));
        Assert.Equal([serviceA], await ListAsync(ownerA));
        Assert.Equal(before, await StoredAsync(shopB));
    }

    [Fact]
    public async Task A_new_service_belongs_to_the_signed_in_shop_even_when_naming_another()
    {
        var (_, ownerA) = await SignedInOwnerAsync();
        var (shopB, ownerB) = await SignedInOwnerAsync();
        using var disposeA = ownerA;
        using var disposeB = ownerB;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/shop/services?tenantId={shopB.TenantId}");
        request.Headers.Add("X-Tenant-Id", shopB.TenantId.ToString());
        request.Content = JsonContent.Create(new
        {
            tenantId = shopB.TenantId,
            name = "Unpriced",
            durationMinutes = 30,
            priceMin = (string?)null,
            priceMax = (string?)null,
        });
        using var response = await ownerA.Http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Single(await ListAsync(ownerA));
        Assert.Empty(await ListAsync(ownerB));
    }

    [Theory]
    [InlineData("NULL, NULL, NULL")] // unpriced: the currency key does not look at this row
    [InlineData("1, 1, 'EUR'")]
    public async Task The_database_rejects_a_service_for_another_shop(string price)
    {
        var shopA = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var shopB = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await using var connection = await fixture.OpenTenantTransactionAsync(shopA.TenantId, Ct);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => connection.ExecuteAsync(Insert(shopB.TenantId, $"30, {price}, 1"), Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task An_unpriced_service_still_needs_an_existing_tenant()
    {
        // Row-level security alone would allow this: the row matches the (invented) tenant context.
        var nobody = Guid.NewGuid();
        await using var connection = await fixture.OpenTenantTransactionAsync(nobody, Ct);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => connection.ExecuteAsync(Insert(nobody, "30, NULL, NULL, NULL, 1"), Ct));

        Assert.Equal("fk_services_tenants_tenant_id", error.ConstraintName);
    }

    // --- Versions ---

    [Fact]
    public async Task Two_tabs_with_the_same_version_the_second_edit_or_delete_is_stale()
    {
        var (shop, firstTab) = await SignedInOwnerAsync();
        using var dispose = firstTab;
        using var secondTab = fixture.Api.CreateApiClient();
        await secondTab.SignInAsync(shop, Ct);
        var service = await CreateAsync(firstTab, Screen);

        using var first = await PutAsync(firstTab, service.Id, new(1, "First tab", 45, "50", "50", "EUR"));
        using var staleEdit = await PutAsync(secondTab, service.Id, new(1, "Second tab", 45, "60", "60", "EUR"));
        using var staleDelete = await DeleteAsync(secondTab, service.Id, 1);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(StaleEdit, await ProblemTypeAsync(staleEdit, HttpStatusCode.Conflict));
        Assert.Equal(StaleEdit, await ProblemTypeAsync(staleDelete, HttpStatusCode.Conflict));
        Assert.Equal(
            [new ServiceResponse(service.Id, 2, "First tab", 45, "50.00", "50.00", "EUR")], await ListAsync(secondTab));
    }

    [Fact]
    public async Task Editing_or_deleting_a_service_that_was_deleted_elsewhere_gives_404()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var service = await CreateAsync(client, Screen);
        var other = await CreateAsync(client, Quote);
        (await DeleteAsync(client, service.Id, 1)).EnsureSuccessStatusCode();

        using var edit = await PutAsync(client, service.Id, new(1, "Gone", 45, null, null));
        using var delete = await DeleteAsync(client, service.Id, 1);

        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal([other], await ListAsync(client));
    }

    [Theory]
    [InlineData("UPDATE services SET version = version + 1", true, HttpStatusCode.Conflict, HttpStatusCode.Conflict)]
    [InlineData("UPDATE services SET version = version + 1", false, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [InlineData("DELETE FROM services", true, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    [InlineData("DELETE FROM services", false, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    public async Task A_write_that_waited_for_another_sees_only_what_committed(
        string competing, bool commit, HttpStatusCode editResult, HttpStatusCode deleteResult)
    {
        foreach (var (isEdit, expected) in new[] { (true, editResult), (false, deleteResult) })
        {
            var (shop, client) = await SignedInOwnerAsync();
            using var dispose = client;
            var service = await CreateAsync(client, Screen);
            await using var other = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
            await other.ExecuteAsync(competing, Ct);

            var request = isEdit
                ? PutAsync(client, service.Id, new(1, "Edited", 45, "1", "1", "EUR"))
                : DeleteAsync(client, service.Id, 1);
            await fixture.WaitUntilBlockedByAsync(other, request, Ct);
            await other.ExecuteAsync(commit ? "COMMIT" : "ROLLBACK", Ct);

            using var response = await request;
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("?version=0")]
    [InlineData("?version=-1")]
    [InlineData("?version=abc")]
    [InlineData("?version=99999999999")]
    public async Task Deleting_with_a_missing_or_invalid_version_gives_400_and_nothing_changes(string query)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var service = await CreateAsync(client, Screen);
        var before = await StoredAsync(shop);

        using var response = await client.Http.DeleteAsync($"/api/shop/services/{service.Id}{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await StoredAsync(shop));
    }

    // --- Input ---

    [Theory]
    [InlineData("name", "\" \"", "name")]
    [InlineData("name", "null", "name")]
    [InlineData("name", "\"a\\u0000b\"", "name")]
    [InlineData("durationMinutes", "0", "durationMinutes")]
    [InlineData("durationMinutes", "1441", "durationMinutes")]
    [InlineData("priceMin", "null", "priceMin")]
    [InlineData("priceMax", "null", "priceMax")]
    [InlineData("priceMin", "\"91\"", "priceMax")]
    [InlineData("priceMin", "\"-1\"", "priceMin")]
    [InlineData("priceMin", "\"49,90\"", "priceMin")]
    [InlineData("priceMax", "\"90.001\"", "priceMax")]
    [InlineData("currency", "null", "currency")]
    [InlineData("currency", "\"ZZZ\"", "currency")]
    public async Task Invalid_values_give_400_for_that_field_on_create_and_edit_and_nothing_changes(
        string field, string json, string reported)
    {
        foreach (var response in await SendBothAsync(Body(field, json)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal([reported], (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!.Errors.Keys);
        }
    }

    [Theory]
    [InlineData("name", null)]
    [InlineData("durationMinutes", null)]
    [InlineData("priceMin", null)] // leaving prices out must not silently mean "on request"
    [InlineData("priceMax", null)]
    [InlineData("priceMin", "50")] // a JSON number, not a decimal string
    [InlineData("durationMinutes", "\"30\"")]
    [InlineData("durationMinutes", "1.5")]
    public async Task Missing_or_malformed_fields_give_400_on_create_and_edit_and_nothing_changes(string field, string? json)
    {
        foreach (var response in await SendBothAsync(Body(field, json)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(""","priceMax":null""")]
    [InlineData(""","priceMin":null""")]
    public async Task Leaving_out_a_price_field_never_unprices_a_service(string prices)
    {
        // With nothing else wrong, only the missing field can refuse this.
        foreach (var response in await SendBothAsync($$"""{"version":1,"name":"Screen","durationMinutes":30{{prices}}}"""))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("null")]
    [InlineData("\"1\"")]
    [InlineData(null)]
    public async Task Editing_with_a_missing_or_invalid_version_gives_400(string? version)
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var service = await CreateAsync(client, Screen);
        using var content = Json(Body("version", version));

        using var response = await client.Http.PutAsync($"/api/shop/services/{service.Id}", content, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("0, NULL, NULL, NULL, 1", "ck_services_duration")]
    [InlineData("1441, NULL, NULL, NULL, 1", "ck_services_duration")]
    [InlineData("30, NULL, NULL, NULL, 0", "ck_services_version")]
    [InlineData("30, 1, NULL, 'EUR', 1", "ck_services_price")]
    [InlineData("30, NULL, 1, 'EUR', 1", "ck_services_price")]
    [InlineData("30, 1, 1, NULL, 1", "ck_services_price")]
    [InlineData("30, NULL, NULL, 'EUR', 1", "ck_services_price")]
    [InlineData("30, -1, 1, 'EUR', 1", "ck_services_price")]
    [InlineData("30, 2, 1, 'EUR', 1", "ck_services_price")]
    [InlineData("30, 1, 'NaN', 'EUR', 1", "ck_services_price")]
    [InlineData("30, 1, 1, 'USD', 1", "fk_services_shop_currency")] // not this shop's currency
    public async Task The_database_rejects_invalid_single_rows(string values, string constraint)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => connection.ExecuteAsync(Insert(shop.TenantId, values), Ct));

        Assert.Equal(constraint, error.ConstraintName);
    }

    // --- Helpers ---

    private async Task<HttpResponseMessage[]> SendBothAsync(string json)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var existing = await CreateAsync(client, Screen);
        var before = await StoredAsync(shop);
        using var createContent = Json(json);
        using var editContent = Json(json);

        HttpResponseMessage[] responses =
        [
            await client.Http.PostAsync("/api/shop/services", createContent, Ct),
            await client.Http.PutAsync($"/api/shop/services/{existing.Id}", editContent, Ct),
        ];

        Assert.Equal(before, await StoredAsync(shop));
        return responses;
    }

    private static async Task AssertEveryWriteAsync(ApiClient client, ServiceResponse service, HttpStatusCode expected)
    {
        using var post = await client.Http.PostAsJsonAsync("/api/shop/services", Quote, Ct);
        using var put = await PutAsync(client, service.Id, new(service.Version, "Changed", 5, "1", "1", "EUR"));
        using var delete = await DeleteAsync(client, service.Id, service.Version);

        Assert.Equal([expected, expected, expected], [post.StatusCode, put.StatusCode, delete.StatusCode]);
    }

    private async Task<(TestShop Shop, ApiClient Client)> SignedInOwnerAsync()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return (shop, client);
    }

    private static async Task<ServiceResponse> CreateAsync(ApiClient client, CreateServiceRequest request)
    {
        using var response = await client.Http.PostAsJsonAsync("/api/shop/services", request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ServiceResponse>(Ct))!;
    }

    private static Task<HttpResponseMessage> PutAsync(ApiClient client, Guid id, UpdateServiceRequest request) =>
        client.Http.PutAsJsonAsync($"/api/shop/services/{id}", request, Ct);

    private static Task<HttpResponseMessage> DeleteAsync(ApiClient client, Guid id, int version) =>
        client.Http.DeleteAsync($"/api/shop/services/{id}?version={version}", Ct);

    private static async Task<List<ServiceResponse>> ListAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<List<ServiceResponse>>("/api/shop/services", Ct))!;

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type;
    }

    private static async Task<(int?, string?, string?, string?)> ComparableProblemAsync(HttpResponseMessage response)
    {
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        return (problem.Status, problem.Type, problem.Title, problem.Detail);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>A valid body with one field replaced by raw JSON, or left out when it is null.</summary>
    private static string Body(string field, string? json)
    {
        var fields = new Dictionary<string, string?>
        {
            ["version"] = "1",
            ["name"] = "\"Screen\"",
            ["durationMinutes"] = "30",
            ["priceMin"] = "\"50\"",
            ["priceMax"] = "\"90\"",
            ["currency"] = "\"EUR\"",
            [field] = json,
        };
        return "{" + string.Join(",", fields.Where(f => f.Value is not null).Select(f => $"\"{f.Key}\":{f.Value}")) + "}";
    }

    private static string Insert(Guid tenantId, string values) =>
        "INSERT INTO services (tenant_id, id, name, duration_minutes, price_min, price_max, price_currency, version) "
        + $"VALUES ('{tenantId}', gen_random_uuid(), 'Raw', {values})";

    /// <summary>Every stored service of the shop, read past the API.</summary>
    private Task<string> StoredAsync(TestShop shop) => fixture.ReadAsTenantAsync(
        shop.TenantId, "SELECT COALESCE(string_agg(to_jsonb(s)::text, ',' ORDER BY id), 'none') FROM services s", Ct);
}
