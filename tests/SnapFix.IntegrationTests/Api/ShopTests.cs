using System.Net;
using System.Net.Http.Json;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

public sealed class ShopTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Shop_endpoint_requires_authentication()
    {
        using var client = fixture.Api.CreateApiClient();

        using var response = await client.Http.GetAsync("/api/shop", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Shop_endpoint_returns_the_callers_shop_with_regional_settings()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct, timeZone: "Asia/Tokyo");
        using var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);

        var response = await client.Http.GetFromJsonAsync<ShopResponse>("/api/shop", Ct);

        Assert.Equal(new ShopResponse(shop.TenantId, shop.Name, "Asia/Tokyo", "EUR", "de-DE", Capacity: 1, Version: 1), response);
    }

    [Fact]
    public async Task Concurrent_requests_from_two_shops_never_see_each_others_data()
    {
        var shopA = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var shopB = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var clientA = fixture.Api.CreateApiClient();
        using var clientB = fixture.Api.CreateApiClient();
        await clientA.SignInAsync(shopA, Ct);
        await clientB.SignInAsync(shopB, Ct);

        // 100 interleaved requests share the same connection pool; any tenant context leaking
        // between pooled connections or scopes would show up as a mismatched shop.
        var requests = Enumerable.Range(0, 100).Select(async i =>
        {
            var (client, expected) = i % 2 == 0 ? (clientA, shopA) : (clientB, shopB);
            var shop = await client.Http.GetFromJsonAsync<ShopResponse>("/api/shop", Ct);
            return (Expected: expected.TenantId, Actual: shop!.Id);
        });

        var results = await Task.WhenAll(requests);

        Assert.All(results, r => Assert.Equal(r.Expected, r.Actual));
    }

    [Fact]
    public async Task Unknown_api_routes_return_404_rather_than_the_spa()
    {
        using var client = fixture.Api.CreateApiClient();

        using var response = await client.Http.GetAsync("/api/does-not-exist", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}
