using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// Sign-in limits (ADR 0023): per normalised account, whether or not it exists, and across the installation. Both refuse with
/// the same problem, and Identity's lockout stays as it was.
/// </summary>
public sealed class SignInLimitTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SnapFixApiFactory Api(string windowSeconds = "60") => new(fixture.AppConnectionString(), new Dictionary<string, string>
    {
        ["RateLimiting:Login:AccountPermitLimit"] = "5",
        ["RateLimiting:Login:WindowSeconds"] = windowSeconds,
    });

    [Fact]
    public async Task An_account_gets_five_attempts_a_window_however_its_address_is_written_and_others_are_not_held_up()
    {
        await using var api = Api();
        var shop = await TestShop.CreateAsync(api.Services, Ct);
        using var client = api.CreateApiClient();
        string[] spellings = [shop.OwnerEmail, $"  {shop.OwnerEmail.ToUpperInvariant()} ", shop.OwnerEmail.ToLowerInvariant()];

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var wrong = await client.LoginAsync(spellings[attempt % spellings.Length], "Wrong-Password-1!", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        // Even the right password is refused now, before the account is looked up.
        using var limited = await client.LoginAsync(shop.OwnerEmail, shop.OwnerPassword, Ct);
        var accountProblem = await AssertTooManyAsync(limited);
        using var other = await client.LoginAsync(AddressInAnotherBucket(api, shop.OwnerEmail), "Wrong-Password-1!", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);

        // An address with no account is limited the same way, with the same answer.
        var nobody = $"nobody-{Guid.NewGuid():N}@example.test";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var unknown = await client.LoginAsync(nobody, "Wrong-Password-1!", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        }

        using var unknownLimited = await client.LoginAsync(nobody, "Wrong-Password-1!", Ct);
        Assert.Equivalent(accountProblem, await AssertTooManyAsync(unknownLimited));
    }

    [Fact]
    public async Task The_installation_s_limit_refuses_with_the_same_problem_as_an_account_s()
    {
        await using var api = new SnapFixApiFactory(fixture.AppConnectionString(), new Dictionary<string, string>
        {
            ["RateLimiting:Login:PermitLimit"] = "3",
        });
        using var client = api.CreateApiClient();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await client.LoginAsync($"someone-{attempt}@example.test", "Wrong-Password-1!", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var limited = await client.LoginAsync("someone-else@example.test", "Wrong-Password-1!", Ct);
        var installationProblem = await AssertTooManyAsync(limited);

        await using var accountApi = Api();
        using var accountClient = accountApi.CreateApiClient();
        HttpResponseMessage? last = null;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            last?.Dispose();
            last = await accountClient.LoginAsync("one-account@example.test", "Wrong-Password-1!", Ct);
        }

        Assert.Equivalent(installationProblem, await AssertTooManyAsync(last!));
        last!.Dispose();
    }

    /// <summary>
    /// One window for every device, whatever its address: a limit per address would let each new address start afresh. Each
    /// client here comes from an address of its own, as devices would on Docker Engine.
    /// </summary>
    [Fact]
    public async Task The_installation_s_limit_is_one_window_for_every_client_address()
    {
        await using var api = new SnapFixApiFactory(fixture.AppConnectionString(), new Dictionary<string, string>
        {
            ["RateLimiting:Login:PermitLimit"] = "3",
        }).WithWebHostBuilder(b => b.ConfigureServices(services => services.AddSingleton<IStartupFilter, ClientAddressFromHeader>()));

        for (var device = 1; device <= 3; device++)
        {
            using var client = ClientFrom(api, $"192.168.1.{device}");
            using var response = await client.LoginAsync($"someone-{device}@example.test", "Wrong-Password-1!", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var fourth = ClientFrom(api, "192.168.1.4");
        using var limited = await fourth.LoginAsync("someone-4@example.test", "Wrong-Password-1!", Ct);
        await AssertTooManyAsync(limited);
    }

    private static ApiClient ClientFrom(WebApplicationFactory<Program> api, string address)
    {
        var http = api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        http.DefaultRequestHeaders.Add(ClientAddressFromHeader.Header, address);
        return new ApiClient(http);
    }

    /// <summary>Test only: sets the connection's remote address from a header, before anything else runs.</summary>
    private sealed class ClientAddressFromHeader : IStartupFilter
    {
        public const string Header = "X-Test-Client-Address";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(Header, out var value))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(value.ToString());
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }

    [Fact]
    public async Task The_lockout_still_applies_once_the_window_has_passed()
    {
        await using var api = Api(windowSeconds: "1");
        var shop = await TestShop.CreateAsync(api.Services, Ct);
        using var client = api.CreateApiClient();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var wrong = await client.LoginAsync(shop.OwnerEmail, "Wrong-Password-1!", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
        using var locked = await client.LoginAsync(shop.OwnerEmail, shop.OwnerPassword, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        var problem = await locked.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal("Invalid email or password.", problem?.Title);
    }

    [Fact]
    public void Any_number_of_addresses_fills_at_most_a_fixed_number_of_buckets_with_a_key_of_each_start()
    {
        using var first = new AccountSignInLimiter(Options.Create(new LoginRateLimitOptions()));
        using var second = new AccountSignInLimiter(Options.Create(new LoginRateLimitOptions()));
        var addresses = Enumerable.Range(0, 20_000).Select(i => $"INVENTED-{i}@EXAMPLE.TEST").ToList();

        var buckets = addresses.Select(first.Bucket).ToList();

        Assert.All(buckets, bucket => Assert.InRange(bucket, 0, AccountSignInLimiter.Buckets - 1));
        Assert.True(buckets.Distinct().Count() <= AccountSignInLimiter.Buckets);
        Assert.NotEqual(buckets.Take(50), addresses.Take(50).Select(second.Bucket));
    }

    private static string AddressInAnotherBucket(SnapFixApiFactory api, string email)
    {
        var limiter = api.Services.GetRequiredService<AccountSignInLimiter>();
        var taken = limiter.Bucket(email.ToUpperInvariant());
        return Enumerable.Range(0, 100).Select(i => $"other-{i}@example.test")
            .First(address => limiter.Bucket(address.ToUpperInvariant()) != taken);
    }

    private static async Task<ProblemDetails> AssertTooManyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.NotNull(problem);
        Assert.Equal(429, problem.Status);
        problem.Extensions.Clear(); // the trace ID differs
        return problem;
    }
}
