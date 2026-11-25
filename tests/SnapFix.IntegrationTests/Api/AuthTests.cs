using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

public sealed class AuthTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Login_with_valid_credentials_sets_a_hardened_auth_cookie()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = fixture.Api.CreateApiClient();

        using var response = await client.LoginAsync(shop.OwnerEmail, shop.OwnerPassword, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var authCookie = response.Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith("snapfix.auth=", StringComparison.Ordinal))
            .ToLowerInvariant();
        Assert.Contains("httponly", authCookie, StringComparison.Ordinal);
        Assert.Contains("secure", authCookie, StringComparison.Ordinal);
        Assert.Contains("samesite=strict", authCookie, StringComparison.Ordinal);

        var session = await response.Content.ReadFromJsonAsync<SessionResponse>(Ct);
        Assert.NotNull(session);
        Assert.Equal(shop.TenantId, session.TenantId);
        Assert.Equal(shop.OwnerEmail, session.Email);
        Assert.Equal(["Owner"], session.Roles);
    }

    [Fact]
    public async Task Login_with_a_wrong_password_returns_401_problem_details()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = fixture.Api.CreateApiClient();

        using var response = await client.LoginAsync(shop.OwnerEmail, "Wrong-Password-123!", Ct);

        await AssertInvalidCredentialsAsync(response);
    }

    [Fact]
    public async Task Login_with_an_unknown_email_returns_the_same_401()
    {
        using var client = fixture.Api.CreateApiClient();

        using var response = await client.LoginAsync("nobody@example.test", "Whatever-Password-1!", Ct);

        await AssertInvalidCredentialsAsync(response);
    }

    [Fact]
    public async Task Login_without_an_antiforgery_token_is_rejected()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = fixture.Api.CreateApiClient();

        using var response = await client.Http.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(shop.OwnerEmail, shop.OwnerPassword), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(
            response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [],
            c => c.StartsWith("snapfix.auth=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Account_is_locked_after_repeated_failures()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = fixture.Api.CreateApiClient();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var failed = await client.LoginAsync(shop.OwnerEmail, "Wrong-Password-123!", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using var response = await client.LoginAsync(shop.OwnerEmail, shop.OwnerPassword, Ct);

        // Even the correct password is refused, with the same response as a wrong one.
        await AssertInvalidCredentialsAsync(response);
    }

    [Fact]
    public async Task Login_attempts_are_rate_limited()
    {
        await using var api = new SnapFixApiFactory(
            fixture.AppConnectionString(),
            new Dictionary<string, string> { ["RateLimiting:Login:PermitLimit"] = "3" });
        using var client = api.CreateApiClient();

        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var response = await client.LoginAsync("nobody@example.test", "Whatever-Password-1!", Ct);
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests],
            statuses);
    }

    [Fact]
    public async Task Local_configuration_allows_sign_in_over_plain_http()
    {
        // Mirrors the docker-compose stack on http://localhost (found by the E2E suite: antiforgery
        // refuses Secure-only cookies on plain-HTTP requests unless explicitly allowed).
        await using var api = new SnapFixApiFactory(
            fixture.AppConnectionString(),
            new Dictionary<string, string> { ["Security:AllowAntiforgeryOverHttp"] = "true" });
        var shop = await TestShop.CreateAsync(api.Services, Ct);
        using var client = new ApiClient(api.CreateClient()); // http://localhost

        using var response = await client.LoginAsync(shop.OwnerEmail, shop.OwnerPassword, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Session_endpoint_requires_authentication()
    {
        using var client = fixture.Api.CreateApiClient();

        using var response = await client.Http.GetAsync("/api/auth/me", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Session_endpoint_returns_the_signed_in_user()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);

        var session = await client.Http.GetFromJsonAsync<SessionResponse>("/api/auth/me", Ct);

        Assert.NotNull(session);
        Assert.Equal(shop.TenantId, session.TenantId);
        Assert.Equal(shop.OwnerEmail, session.Email);
    }

    [Fact]
    public async Task Logout_requires_an_antiforgery_token_and_ends_the_session()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);

        client.RemoveAntiforgeryToken();
        using (var withoutToken = await client.Http.PostAsync("/api/auth/logout", null, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
        }

        await client.RefreshAntiforgeryTokenAsync(Ct);
        using (var logout = await client.Http.PostAsync("/api/auth/logout", null, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }

        using var afterLogout = await client.Http.GetAsync("/api/auth/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    private static async Task AssertInvalidCredentialsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal("Invalid email or password.", problem?.Title);
    }
}
