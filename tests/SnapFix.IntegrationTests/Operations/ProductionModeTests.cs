using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Operations;

/// <summary>The API in Production (M6 Part B): it refuses development settings and keeps sign-ins across restarts.</summary>
public sealed class ProductionModeTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewKeysPath() => Path.Combine(Path.GetTempPath(), $"snapfix-keys-{Guid.NewGuid():N}");

    private WebApplicationFactory<Program> Production(string keysPath, params (string Key, string Value)[] changes)
    {
        var settings = IntegrationFixture.ProductionSettings(keysPath);
        settings["Counter:Enabled"] = "false"; // as in docker-compose.prod.yml
        foreach (var (key, value) in changes)
        {
            settings[key] = value;
        }

        return new SnapFixApiFactory(fixture.AppConnectionString(), settings).WithWebHostBuilder(b => b.UseEnvironment("Production"));
    }

    [Fact]
    public async Task It_starts_without_the_simulator_or_the_counter()
    {
        await using var api = Production(NewKeysPath());

        var names = api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName)
            .ToList();

        Assert.Contains("Login", names);
        Assert.DoesNotContain("SendSimulatorMessage", names);
        Assert.DoesNotContain("StartCounterSession", names);
    }

    [Theory]
    [InlineData("Simulator:Enabled", "true")]
    [InlineData("Assistant:Provider", "Anthropic")]
    [InlineData("Seed:Enabled", "true")]
    [InlineData("AllowedHosts", "*")]
    public async Task It_refuses_to_start_with_a_development_setting(string key, string value)
    {
        await using var api = Production(NewKeysPath(), (key, value));

        var error = Assert.ThrowsAny<Exception>(() => api.Services);

        Assert.Contains(key, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_in_survives_a_new_instance_with_the_same_keys_and_not_with_others()
    {
        var keys = NewKeysPath();
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        string cookie;
        await using (var first = Production(keys))
        {
            using var client = new ApiClient(first.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = true,
            }));
            using var login = await client.LoginAsync(shop.OwnerEmail, shop.OwnerPassword, Ct);
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("snapfix.auth=", StringComparison.Ordinal)).Split(';')[0];
        }

        Assert.NotEmpty(Directory.GetFiles(keys, "key-*.xml"));
        Assert.Equal(HttpStatusCode.OK, await ShopStatusAsync(Production(keys), cookie));
        Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusAsync(Production(NewKeysPath()), cookie));
    }

    private static async Task<HttpStatusCode> ShopStatusAsync(WebApplicationFactory<Program> api, string cookie)
    {
        await using (api)
        {
            using var client = api.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = false,
            });
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/shop");
            request.Headers.Add("Cookie", cookie);
            using var response = await client.SendAsync(request, Ct);
            return response.StatusCode;
        }
    }
}
