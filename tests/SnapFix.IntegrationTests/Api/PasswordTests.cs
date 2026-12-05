using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// Changing one's own password, and the immediate end of every other sign-in that it causes (ADR 0018): the security stamp
/// is checked on every request, on every route.
/// </summary>
public sealed class PasswordTests(IntegrationFixture fixture)
{
    private const string NewPassword = "Changed-Passw0rd-For-Tests!";
    private const string WrongPassword = "Not-The-Passw0rd-At-All!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> ChangeAsync(ApiClient client, string current, string next) =>
        client.Http.PostAsJsonAsync("/api/auth/password", new ChangePasswordRequest(current, next), Ct);

    private async Task<ApiClient> SignedInAsync(string email, string password)
    {
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(email, password, Ct);
        return client;
    }

    private async Task<HttpStatusCode> LoginStatusAsync(string email, string password)
    {
        using var client = fixture.Api.CreateApiClient();
        using var response = await client.LoginAsync(email, password, Ct);
        return response.StatusCode;
    }

    private Task<string> AccountRowAsync(string email) => fixture.ReadAcrossShopsAsync(
        """
        SELECT concat_ws('|', password_hash, security_stamp, concurrency_stamp, lockout_end::text, access_failed_count::text)
        FROM users WHERE email = @p
        """, email, Ct);

    /// <summary>A route of each kind: the session itself, a staff route, and an owner's configuration route.</summary>
    private static async Task<HttpStatusCode[]> RoutesAsync(ApiClient client) =>
    [
        (await client.Http.GetAsync("/api/auth/me", Ct)).StatusCode,
        (await client.Http.GetAsync("/api/shop", Ct)).StatusCode,
        (await client.Http.GetAsync("/api/shop/services", Ct)).StatusCode,
    ];

    private static readonly HttpStatusCode[] AllOk = [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK];
    private static readonly HttpStatusCode[] AllEnded =
        [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized];

    [Fact]
    public async Task A_change_ends_every_other_sign_in_of_the_account_on_every_route_and_keeps_this_one()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var other = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staffEmail = await shop.AddStaffAsync(fixture.Api.Services);
        using var here = await SignedInAsync(shop.OwnerEmail, shop.OwnerPassword);
        using var elsewhere = await SignedInAsync(shop.OwnerEmail, shop.OwnerPassword);
        using var staff = await SignedInAsync(staffEmail, TestShop.DefaultPassword);
        using var otherOwner = await SignedInAsync(other.OwnerEmail, other.OwnerPassword);

        using var response = await ChangeAsync(here, shop.OwnerPassword, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(AllOk, await RoutesAsync(here));
        Assert.Equal(AllEnded, await RoutesAsync(elsewhere));
        // A write too: the old cookie is refused before its antiforgery token is even looked at.
        using var write = await elsewhere.Http.PostAsync("/api/auth/logout", null, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
        Assert.Equal(AllOk, await RoutesAsync(staff));
        Assert.Equal(AllOk, await RoutesAsync(otherOwner));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(shop.OwnerEmail, shop.OwnerPassword));
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(shop.OwnerEmail, NewPassword));
    }

    [Fact]
    public async Task A_counter_device_cannot_change_its_password()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var device = await shop.AddCounterDeviceAsync(fixture.Api.Services);
        using var client = await SignedInAsync(device, TestShop.DefaultPassword);
        var before = await AccountRowAsync(device);

        using var response = await ChangeAsync(client, TestShop.DefaultPassword, NewPassword);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, await AccountRowAsync(device));
    }

    [Fact]
    public async Task Without_the_antiforgery_header_nothing_changes()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = await SignedInAsync(shop.OwnerEmail, shop.OwnerPassword);
        var before = await AccountRowAsync(shop.OwnerEmail);
        client.RemoveAntiforgeryToken();

        using var response = await ChangeAsync(client, shop.OwnerPassword, NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await AccountRowAsync(shop.OwnerEmail));
    }

    [Theory]
    [InlineData("short1!A")] // too short
    [InlineData(TestShop.DefaultPassword)] // the same as the current one
    public async Task A_refused_new_password_changes_nothing_and_ends_no_sign_in(string next)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = await SignedInAsync(shop.OwnerEmail, shop.OwnerPassword);
        using var elsewhere = await SignedInAsync(shop.OwnerEmail, shop.OwnerPassword);
        var before = await AccountRowAsync(shop.OwnerEmail);

        using var response = await ChangeAsync(client, shop.OwnerPassword, next);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("newPassword", body, StringComparison.Ordinal);
        Assert.DoesNotContain(next, body, StringComparison.Ordinal);
        Assert.Equal(before, await AccountRowAsync(shop.OwnerEmail));
        Assert.Equal(AllOk, await RoutesAsync(elsewhere));
    }

    [Fact]
    public async Task Wrong_current_passwords_count_toward_lockout_and_the_account_is_then_rate_limited()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = await SignedInAsync(shop.OwnerEmail, shop.OwnerPassword);
        var neighbour = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var neighbourClient = await SignedInAsync(neighbour.OwnerEmail, neighbour.OwnerPassword);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var wrong = await ChangeAsync(client, WrongPassword, NewPassword);
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }

        // Five wrong entries locked the account, as five failed sign-ins would: even the right password is refused.
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(shop.OwnerEmail, shop.OwnerPassword));
        // And the account has used its allowance (5 in 15 minutes): the sixth request is not even tried.
        using var sixth = await ChangeAsync(client, shop.OwnerPassword, NewPassword);
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);
        // The limit is the account's, not the client address's, which every device shares on Docker Desktop.
        using var neighbourChange = await ChangeAsync(neighbourClient, neighbour.OwnerPassword, NewPassword);
        Assert.Equal(HttpStatusCode.NoContent, neighbourChange.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(neighbour.OwnerEmail, NewPassword));
    }

    [Fact]
    public async Task The_security_log_names_the_account_by_id_only()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var logs = new RecordingLogs();
        await using var api = new SnapFixApiFactory(fixture.AppConnectionString());
        await using var logged = api.WithWebHostBuilder(b => b.ConfigureLogging(l =>
            l.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddFilter<RecordingLogs>(null, LogLevel.Trace).AddProvider(logs)));
        using var client = new ApiClient(logged.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));
        using var login = await client.LoginAsync(shop.OwnerEmail, shop.OwnerPassword, Ct);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("snapfix.auth=", StringComparison.Ordinal));

        using var refused = await ChangeAsync(client, WrongPassword, NewPassword);
        using var changed = await ChangeAsync(client, shop.OwnerPassword, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        var security = logs.Lines.Where(l => l.Category == SecurityEvents.Category).Select(l => l.Text).ToList();
        Assert.Equal(2, security.Count);
        Assert.Contains(security, l => l.Contains(SecurityEvents.PasswordChangeRefused, StringComparison.Ordinal));
        Assert.Contains(security, l => l.Contains(SecurityEvents.PasswordChanged, StringComparison.Ordinal));
        var cookieValue = cookie.Split(';')[0]["snapfix.auth=".Length..];
        foreach (var line in logs.Lines.Select(l => l.Text))
        {
            Assert.DoesNotContain(shop.OwnerEmail, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(shop.OwnerPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(NewPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(WrongPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(cookieValue, line, StringComparison.Ordinal);
        }

        Assert.Contains(security, l => l.Contains(shop.TenantId.ToString(), StringComparison.Ordinal));
    }

    internal sealed class RecordingLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<(string Category, string Text)> _lines = new();

        public IReadOnlyCollection<(string Category, string Text)> Lines => _lines;

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<(string, string)> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue((category, $"{formatter(state, exception)} {exception}"));
        }
    }
}
