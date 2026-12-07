using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Operations;
using SnapFix.IntegrationTests.Api;
using SnapFix.IntegrationTests.Conversations;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Operations;

/// <summary>
/// Deactivating and reactivating a shop (ADR 0021): no sign-in, request, inbound message, model call or delivery of an
/// inactive shop; nothing revoked comes back with a reactivation; other shops are untouched.
/// </summary>
public sealed class ShopActivationTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(int Exit, string Output, string Error)> AdminAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await AdminCommands.RunAsync(fixture.Api.Services, args, new NoPasswords(), output, error, Ct);
        return (exit, output.ToString(), error.ToString());
    }

    private Task<(int Exit, string Output, string Error)> DeactivateAsync(Guid shop) =>
        AdminAsync("deactivate-shop", "--shop", shop.ToString());

    private Task<(int Exit, string Output, string Error)> ReactivateAsync(Guid shop) =>
        AdminAsync("activate-shop", "--shop", shop.ToString());

    private async Task<HttpStatusCode> LoginStatusAsync(string email)
    {
        using var client = fixture.Api.CreateApiClient();
        using var response = await client.LoginAsync(email, TestShop.DefaultPassword, Ct);
        return response.StatusCode;
    }

    /// <summary>The sign-in cookie, kept apart from the client, which drops it once a request is refused.</summary>
    private async Task<string> CookieOfAsync(string email)
    {
        using var client = fixture.Api.CreateApiClient();
        using var login = await client.LoginAsync(email, TestShop.DefaultPassword, Ct);
        return login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("snapfix.auth=", StringComparison.Ordinal))
            .Split(';')[0];
    }

    /// <summary>A request with exactly this cookie, as a device that kept it would send.</summary>
    private async Task<HttpStatusCode> ShopStatusWithAsync(string cookie)
    {
        using var http = fixture.Api.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/shop");
        request.Headers.Add("Cookie", cookie);
        using var response = await http.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task Deactivating_ends_every_sign_in_and_reactivating_revives_none()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var other = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        var device = await shop.AddCounterDeviceAsync(fixture.Api.Services);
        var ownerCookie = await CookieOfAsync(shop.OwnerEmail);
        var staffCookie = await CookieOfAsync(staff);
        var neighbourCookie = await CookieOfAsync(other.OwnerEmail);
        Assert.Equal(HttpStatusCode.OK, await ShopStatusWithAsync(ownerCookie));

        Assert.Equal(AdminCommands.Done, (await DeactivateAsync(shop.TenantId)).Exit);

        Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusWithAsync(ownerCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusWithAsync(staffCookie));
        foreach (var email in new[] { shop.OwnerEmail, staff, device })
        {
            // The same answer as a wrong password: it does not say that the shop exists or is inactive.
            Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(email));
        }

        Assert.Equal(HttpStatusCode.OK, await ShopStatusWithAsync(neighbourCookie));

        // The cookies from before stay dead: their accounts' stamps were replaced.
        Assert.Equal(AdminCommands.Done, (await ReactivateAsync(shop.TenantId)).Exit);
        Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusWithAsync(ownerCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusWithAsync(staffCookie));
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(shop.OwnerEmail));
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(staff));
    }

    /// <summary>The second, independent check: on every request, even with the account's stamp unchanged.</summary>
    [Fact]
    public async Task An_inactive_shop_is_refused_on_every_request_without_a_new_stamp()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var cookie = await CookieOfAsync(shop.OwnerEmail);
        await using (var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct))
        {
            await connection.ExecuteAsync($"UPDATE tenants SET is_active = false WHERE id = '{shop.TenantId}'", Ct);
            await connection.ExecuteAsync("COMMIT", Ct);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await ShopStatusWithAsync(cookie));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(shop.OwnerEmail));
    }

    [Fact]
    public async Task A_reply_queued_before_deactivation_is_never_sent_even_after_reactivation()
    {
        await using var delivery = await DeliveryTests.Delivery.CreateAsync(fixture);
        var reply = await delivery.QueueAsync("Your phone is ready");
        var untouched = await delivery.QueueAsync("Elsewhere", to: "+15550199");

        var (exit, output, _) = await DeactivateAsync(delivery.Jobs.TenantId);
        Assert.Equal(AdminCommands.Done, exit);
        Assert.Contains("2 queued replies were withdrawn", output, StringComparison.Ordinal);
        Assert.Equal(AdminCommands.Done, (await ReactivateAsync(delivery.Jobs.TenantId)).Exit);

        Assert.True(await delivery.RunAsync());
        Assert.True(await delivery.RunAsync());
        Assert.Empty(delivery.Channel.HandedOver);
        Assert.Equal("Cancelled", await delivery.StatusAsync(reply));
        Assert.Equal("Cancelled", await delivery.StatusAsync(untouched));
    }

    [Fact]
    public async Task A_reply_whose_attempt_failed_is_not_sent_by_its_retry_after_deactivation()
    {
        await using var delivery = await DeliveryTests.Delivery.CreateAsync(fixture);
        var reply = await delivery.QueueAsync("Your phone is ready");
        delivery.Channel.BeforeHandOver = (_, _) => throw new TimeoutException("The channel did not answer.");
        Assert.True(await delivery.RunAsync());
        delivery.Channel.BeforeHandOver = (_, _) => Task.CompletedTask;

        await DeactivateAsync(delivery.Jobs.TenantId);
        await ReactivateAsync(delivery.Jobs.TenantId);
        await delivery.RetryAsync(reply);

        Assert.Empty(delivery.Channel.HandedOver);
        Assert.Equal("Cancelled", await delivery.StatusAsync(reply));
    }

    /// <summary>
    /// As for a reply queued after the withdrawal, by a turn that was already running: the shop is inactive, but nothing
    /// withdrew the reply. The hand-over checks the shop itself.
    /// </summary>
    [Fact]
    public async Task A_reply_reaching_the_hand_over_while_the_shop_is_inactive_is_withdrawn_for_good()
    {
        await using var delivery = await DeliveryTests.Delivery.CreateAsync(fixture);
        var reply = await delivery.QueueAsync("Queued afterwards");
        await using (var connection = await fixture.OpenTenantTransactionAsync(delivery.Jobs.TenantId, Ct))
        {
            await connection.ExecuteAsync($"UPDATE tenants SET is_active = false WHERE id = '{delivery.Jobs.TenantId}'", Ct);
            await connection.ExecuteAsync("COMMIT", Ct);
        }

        Assert.True(await delivery.RunAsync());
        await ReactivateAsync(delivery.Jobs.TenantId);

        Assert.Empty(delivery.Channel.HandedOver);
        Assert.Equal("Cancelled", await delivery.StatusAsync(reply));
        Assert.Equal("1", await delivery.ReadAsync($"SELECT count(*)::text FROM messages WHERE id = '{reply.Id}' AND withdrawn_at IS NOT NULL"));
    }

    [Fact]
    public async Task An_inactive_shop_keeps_only_an_opt_out()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await DeactivateAsync(shop.TenantId);

        var hello = await IngestAsync(shop.TenantId, "Hello", [[1, 2, 3]]);
        Assert.Equal(IngestOutcome.ShopInactive, hello.Outcome);
        Assert.Equal("0/0", await fixture.ReadAsTenantAsync(
            shop.TenantId, "SELECT (SELECT count(*) FROM messages) || '/' || (SELECT count(*) FROM jobs WHERE tenant_id = current_setting('app.tenant_id')::uuid)", Ct));

        // A photo beside it is not kept: nothing of an inactive shop's customers is, but the opt-out.
        var stop = await IngestAsync(shop.TenantId, "STOP", [[1, 2, 3]]);
        Assert.Equal(IngestOutcome.Stored, stop.Outcome);
        Assert.Equal("1/0/1", await fixture.ReadAsTenantAsync(
            shop.TenantId,
            "SELECT (SELECT count(*) FROM messages) || '/' || (SELECT count(*) FROM message_photos) || '/' || (SELECT count(*) FROM consent_events)",
            Ct));
    }

    [Fact]
    public async Task The_commands_refuse_an_unknown_shop_and_change_nothing_twice()
    {
        var unknown = await DeactivateAsync(Guid.NewGuid());
        Assert.Equal(AdminCommands.Failed, unknown.Exit);
        Assert.Contains("There is no shop with this ID", unknown.Error, StringComparison.Ordinal);
        Assert.Equal(AdminCommands.Usage, (await AdminAsync("deactivate-shop", "--shop")).Exit);

        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        Assert.Contains("already active", (await ReactivateAsync(shop.TenantId)).Output, StringComparison.Ordinal);
        await DeactivateAsync(shop.TenantId);
        var stamp = await fixture.ReadAcrossShopsAsync("SELECT security_stamp FROM users WHERE email = @p", shop.OwnerEmail, Ct);
        var again = await DeactivateAsync(shop.TenantId);
        Assert.Equal(AdminCommands.Done, again.Exit);
        Assert.Contains("already inactive", again.Output, StringComparison.Ordinal);
        Assert.Equal(stamp, await fixture.ReadAcrossShopsAsync("SELECT security_stamp FROM users WHERE email = @p", shop.OwnerEmail, Ct));
    }

    [Fact]
    public async Task The_security_log_is_written_after_the_change_with_ids_only()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var logs = new PasswordTests.RecordingLogs();
        await using var api = new SnapFixApiFactory(fixture.AppConnectionString());
        await using var logged = api.WithWebHostBuilder(b => b.ConfigureLogging(l =>
            l.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddFilter<PasswordTests.RecordingLogs>(null, LogLevel.Trace).AddProvider(logs)));
        using var output = new StringWriter();
        using var error = new StringWriter();

        // A shop that does not exist changes nothing and logs nothing.
        await AdminCommands.RunAsync(logged.Services, ["deactivate-shop", "--shop", Guid.NewGuid().ToString()], new NoPasswords(), output, error, Ct);
        await AdminCommands.RunAsync(logged.Services, ["deactivate-shop", "--shop", shop.TenantId.ToString()], new NoPasswords(), output, error, Ct);
        await AdminCommands.RunAsync(logged.Services, ["activate-shop", "--shop", shop.TenantId.ToString()], new NoPasswords(), output, error, Ct);

        var security = logs.Lines.Where(l => l.Category == SecurityEvents.Category).Select(l => l.Text).ToList();
        Assert.Equal(2, security.Count);
        Assert.Contains(SecurityEvents.ShopDeactivation, security[0], StringComparison.Ordinal);
        Assert.Contains(SecurityEvents.ShopReactivation, security[1], StringComparison.Ordinal);
        Assert.All(security, l => Assert.Contains(shop.TenantId.ToString(), l, StringComparison.Ordinal));
        Assert.All(logs.Lines, l => Assert.DoesNotContain(shop.OwnerEmail, l.Text, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<IngestResult> IngestAsync(Guid tenant, string text, byte[][] photos)
    {
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenant);
        return await scope.ServiceProvider.GetRequiredService<IngestInboundMessage>().HandleAsync(
            new InboundMessage(
                ChannelType.Simulated, $"{Guid.NewGuid()}", "+15550142", $"sim-{tenant}", text, DateTimeOffset.UtcNow, photos),
            Ct);
    }

    private sealed class NoPasswords : IPasswordReader
    {
        public string? Read(string prompt) => throw new InvalidOperationException("No password is asked for.");
    }
}
