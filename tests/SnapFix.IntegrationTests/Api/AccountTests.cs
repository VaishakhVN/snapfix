using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// The owner manages the shop's staff and counter device accounts (ADR 0019): authorization, tenant isolation, no privilege
/// escalation, disabling apart from lockout, temporary staff passwords, and changes made at the same time.
/// </summary>
public sealed class AccountTests(IntegrationFixture fixture)
{
    private const string TempPassword = "Temporary-Passw0rd-Staff!";
    private const string ChosenPassword = "Chosen-By-Staff-Passw0rd!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiClient> SignedInAsync(string email, string password = TestShop.DefaultPassword)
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

    private Task<string> RowAsync(string email) => fixture.ReadAcrossShopsAsync(
        """
        SELECT concat_ws('|', password_hash, security_stamp, concurrency_stamp, lockout_end::text, access_failed_count::text,
          disabled_at::text, must_change_password::text)
        FROM users WHERE email = @p
        """, email, Ct);

    private Task<string> IdOfAsync(string email) => fixture.ReadAcrossShopsAsync("SELECT id::text FROM users WHERE email = @p", email, Ct);

    private static async Task<List<AccountResponse>> ListAsync(ApiClient owner) =>
        (await owner.Http.GetFromJsonAsync<List<AccountResponse>>("/api/accounts", Ct))!;

    private static Task<HttpResponseMessage> CreateAsync(ApiClient owner, string email, string role, string password = TempPassword) =>
        owner.Http.PostAsJsonAsync("/api/accounts", new CreateAccountRequest(email, role, password), Ct);

    private static Task<HttpResponseMessage> ActAsync(ApiClient owner, string id, string action) =>
        owner.Http.PostAsync($"/api/accounts/{id}/{action}", null, Ct);

    private static Task<HttpResponseMessage> ResetAsync(ApiClient owner, string id, string password = TempPassword) =>
        owner.Http.PostAsJsonAsync($"/api/accounts/{id}/password", new ResetAccountPasswordRequest(password), Ct);

    /// <summary>A route of each kind: the session itself, a staff route and an owner's route.</summary>
    private static async Task<HttpStatusCode[]> RoutesAsync(ApiClient client) =>
    [
        (await client.Http.GetAsync("/api/auth/me", Ct)).StatusCode,
        (await client.Http.GetAsync("/api/shop", Ct)).StatusCode,
        (await client.Http.GetAsync("/api/shop/services", Ct)).StatusCode,
    ];

    private static readonly HttpStatusCode[] AllOk = [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK];
    private static readonly HttpStatusCode[] AllEnded =
        [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized];

    private static string NewEmail(string role) => $"{role}-{Guid.NewGuid():N}@accounts.test";

    private static async Task<SessionResponse> SessionAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<SessionResponse>("/api/auth/me", Ct))!;

    [Fact]
    public async Task The_owner_lists_only_the_shops_own_staff_and_devices()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var other = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        var device = await shop.AddCounterDeviceAsync(fixture.Api.Services);
        var elsewhere = await other.AddStaffAsync(fixture.Api.Services);
        using var owner = await SignedInAsync(shop.OwnerEmail);

        var accounts = await ListAsync(owner);

        Assert.Equal(
            new[] { (device, "Counter"), (staff, "Staff") }.OrderBy(a => a.Item1, StringComparer.OrdinalIgnoreCase),
            accounts.Select(a => (a.Email, a.Role)));
        Assert.DoesNotContain(accounts, a => a.Email == shop.OwnerEmail || a.Email == elsewhere);
        Assert.All(accounts, a => Assert.False(a.Disabled || a.MustChangePassword || a.LockedOut));
    }

    [Fact]
    public async Task Only_an_owner_reaches_account_management()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        var device = await shop.AddCounterDeviceAsync(fixture.Api.Services);
        var target = await IdOfAsync(device);
        using var staffClient = await SignedInAsync(staff);
        using var deviceClient = await SignedInAsync(device);
        using var anonymous = fixture.Api.CreateApiClient();
        await anonymous.RefreshAntiforgeryTokenAsync(Ct);
        var before = await RowAsync(device);

        foreach (var (client, expected) in new[]
                 {
                     (staffClient, HttpStatusCode.Forbidden), (deviceClient, HttpStatusCode.Forbidden),
                     (anonymous, HttpStatusCode.Unauthorized),
                 })
        {
            Assert.Equal(expected, (await client.Http.GetAsync("/api/accounts", Ct)).StatusCode);
            Assert.Equal(expected, (await CreateAsync(client, NewEmail("staff"), "Staff")).StatusCode);
            Assert.Equal(expected, (await ActAsync(client, target, "disable")).StatusCode);
            Assert.Equal(expected, (await ActAsync(client, target, "enable")).StatusCode);
            Assert.Equal(expected, (await ResetAsync(client, target)).StatusCode);
        }

        Assert.Equal(before, await RowAsync(device));
    }

    [Fact]
    public async Task Another_shops_accounts_and_every_owner_are_out_of_reach()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var other = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var otherStaff = await other.AddStaffAsync(fixture.Api.Services);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        using var otherStaffClient = await SignedInAsync(otherStaff);
        var targets = new[] { otherStaff, other.OwnerEmail, shop.OwnerEmail };
        var before = await Task.WhenAll(targets.Select(RowAsync));

        foreach (var email in targets)
        {
            var id = await IdOfAsync(email);
            foreach (var action in new[] { "disable", "enable" })
            {
                using var response = await ActAsync(owner, id, action);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }

            using var reset = await ResetAsync(owner, id);
            Assert.Equal(HttpStatusCode.NotFound, reset.StatusCode);
        }

        using var unknown = await ActAsync(owner, Guid.NewGuid().ToString(), "disable");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(before, await Task.WhenAll(targets.Select(RowAsync)));
        Assert.Equal(AllOk, await RoutesAsync(otherStaffClient));
        Assert.Equal(AllOk, await RoutesAsync(owner));
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("owner")]
    [InlineData("Counter,Staff")]
    [InlineData("")]
    public async Task No_other_role_can_be_created(string role)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        var email = NewEmail("escalate");

        using var response = await CreateAsync(owner, email, role);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("", await RowAsync(email));
    }

    [Fact]
    public async Task Bad_input_and_an_email_in_use_create_nothing_and_name_no_shop()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var other = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        var email = NewEmail("staff");

        using var badEmail = await CreateAsync(owner, "not an email", "Staff");
        using var weak = await CreateAsync(owner, email, "Staff", "short1!A");
        using var taken = await CreateAsync(owner, other.OwnerEmail, "Staff");

        Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.DoesNotContain("short1!A", await weak.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.DoesNotContain(other.TenantId.ToString(), await taken.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("", await RowAsync(email));
        Assert.Empty(await ListAsync(owner)); // nothing added: the shop had no staff or device
    }

    [Fact]
    public async Task New_staff_must_change_the_temporary_password_before_anything_else()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        var email = NewEmail("staff");

        using var created = await CreateAsync(owner, email, "Staff");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var account = (await created.Content.ReadFromJsonAsync<AccountResponse>(Ct))!;
        Assert.True(account.MustChangePassword);

        using var staff = await SignedInAsync(email, TempPassword);
        Assert.True((await SessionAsync(staff)).MustChangePassword);
        // Server-side: every route but the session and the password change is refused.
        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden],
            await RoutesAsync(staff));
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.GetAsync("/api/conversations", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.GetAsync("/api/proposals", Ct)).StatusCode);

        using var changed = await staff.Http.PostAsJsonAsync(
            "/api/auth/password", new ChangePasswordRequest(TempPassword, ChosenPassword), Ct);

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.False((await SessionAsync(staff)).MustChangePassword);
        Assert.Equal(AllOk, await RoutesAsync(staff));
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(email, ChosenPassword));
    }

    /// <summary>
    /// No owner is ever given a temporary password, but the owner's policy refuses one anyway: the check does not rest on how
    /// an account got its flag.
    /// </summary>
    [Fact]
    public async Task An_owner_flagged_for_a_change_reaches_only_the_session_and_the_change()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        await fixture.ReadAcrossShopsAsync(
            "UPDATE users SET must_change_password = true WHERE email = @p RETURNING 1", shop.OwnerEmail, Ct);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden], await RoutesAsync(owner));
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.Http.GetAsync("/api/accounts", Ct)).StatusCode);
        using var change = await CreateAsync(owner, NewEmail("staff"), "Staff");
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
    }

    [Fact]
    public async Task A_new_counter_device_keeps_its_password_and_reaches_the_counter()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        var email = NewEmail("counter");

        using var created = await CreateAsync(owner, email, "Counter");

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False((await created.Content.ReadFromJsonAsync<AccountResponse>(Ct))!.MustChangePassword);
        using var device = await SignedInAsync(email, TempPassword);
        Assert.False((await SessionAsync(device)).MustChangePassword);
        Assert.Equal(HttpStatusCode.OK, (await device.Http.GetAsync("/api/counter/services", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await device.Http.GetAsync("/api/shop", Ct)).StatusCode);
    }

    [Fact]
    public async Task Disabling_ends_every_sign_in_at_once_and_enabling_revives_none()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        var colleague = await shop.AddStaffAsync(fixture.Api.Services);
        var id = await IdOfAsync(staff);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        using var first = await SignedInAsync(staff);
        using var second = await SignedInAsync(staff);
        using var colleagueClient = await SignedInAsync(colleague);

        using var disabled = await ActAsync(owner, id, "disable");

        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.True((await disabled.Content.ReadFromJsonAsync<AccountResponse>(Ct))!.Disabled);
        Assert.Equal(AllEnded, await RoutesAsync(first));
        Assert.Equal(AllEnded, await RoutesAsync(second));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(staff, TestShop.DefaultPassword));
        Assert.Equal(AllOk, await RoutesAsync(colleagueClient));

        var afterDisable = await RowAsync(staff);
        using var again = await ActAsync(owner, id, "disable");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(afterDisable, await RowAsync(staff)); // repeating it changes nothing

        using var enabled = await ActAsync(owner, id, "enable");

        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.Equal(AllEnded, await RoutesAsync(first)); // the old sign-ins stay ended
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(staff, TestShop.DefaultPassword));
    }

    /// <summary>
    /// Disabling also replaces the security stamp, but the stamp check refuses a disabled account on its own: a row disabled
    /// without a new stamp still ends every sign-in at its next request.
    /// </summary>
    [Fact]
    public async Task A_disabled_account_is_refused_even_with_its_old_stamp()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        using var staffClient = await SignedInAsync(staff);
        Assert.Equal(AllOk, await RoutesAsync(staffClient));

        await fixture.ReadAcrossShopsAsync(
            "UPDATE users SET disabled_at = now() WHERE email = @p RETURNING 1", staff, Ct);

        Assert.Equal(AllEnded, await RoutesAsync(staffClient));
    }

    [Fact]
    public async Task Disabling_is_independent_of_lockout()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        var id = await IdOfAsync(staff);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(staff, "Wrong-Passw0rd-Guess!"));
        }

        var locked = (await ListAsync(owner)).Single();
        Assert.True(locked.LockedOut && !locked.Disabled);
        var lockout = await fixture.ReadAcrossShopsAsync("SELECT lockout_end::text FROM users WHERE email = @p", staff, Ct);

        Assert.Equal(HttpStatusCode.OK, (await ActAsync(owner, id, "disable")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ActAsync(owner, id, "enable")).StatusCode);

        // Enabling did not unlock it, and disabling did not touch the lockout.
        Assert.Equal(lockout, await fixture.ReadAcrossShopsAsync("SELECT lockout_end::text FROM users WHERE email = @p", staff, Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(staff, TestShop.DefaultPassword));

        // And a disabled account whose lockout has expired still cannot sign in.
        Assert.Equal(HttpStatusCode.OK, (await ActAsync(owner, id, "disable")).StatusCode);
        await fixture.ReadAcrossShopsAsync(
            "UPDATE users SET lockout_end = now() - interval '1 minute', access_failed_count = 0 WHERE email = @p RETURNING 1", staff, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(staff, TestShop.DefaultPassword));
    }

    [Fact]
    public async Task A_staff_reset_ends_sign_ins_unlocks_and_requires_a_change_a_device_reset_does_not()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        var device = await shop.AddCounterDeviceAsync(fixture.Api.Services);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        using var staffClient = await SignedInAsync(staff);
        using var deviceClient = await SignedInAsync(device);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await LoginStatusAsync(staff, "Wrong-Passw0rd-Guess!");
        }

        using var staffReset = await ResetAsync(owner, await IdOfAsync(staff));
        using var deviceReset = await ResetAsync(owner, await IdOfAsync(device));

        Assert.Equal(HttpStatusCode.OK, staffReset.StatusCode);
        Assert.Equal(HttpStatusCode.OK, deviceReset.StatusCode);
        Assert.Equal(AllEnded, await RoutesAsync(staffClient));
        Assert.Equal(HttpStatusCode.Unauthorized, (await deviceClient.Http.GetAsync("/api/counter/services", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(staff, TestShop.DefaultPassword));
        using var newStaff = await SignedInAsync(staff, TempPassword); // the lockout was cleared
        Assert.True((await SessionAsync(newStaff)).MustChangePassword);
        using var newDevice = await SignedInAsync(device, TempPassword);
        Assert.False((await SessionAsync(newDevice)).MustChangePassword);
        Assert.Equal(HttpStatusCode.OK, (await newDevice.Http.GetAsync("/api/counter/services", Ct)).StatusCode);
        Assert.Equal(AllOk, await RoutesAsync(owner));
    }

    [Fact]
    public async Task A_refused_reset_changes_nothing()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        using var staffClient = await SignedInAsync(staff);
        var before = await RowAsync(staff);

        using var response = await ResetAsync(owner, await IdOfAsync(staff), "short1!A");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await RowAsync(staff));
        Assert.Equal(AllOk, await RoutesAsync(staffClient));
    }

    [Fact]
    public async Task A_disabled_devices_open_session_stays_for_staff_to_see()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var device = await shop.AddCounterDeviceAsync(fixture.Api.Services);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        using var deviceClient = await SignedInAsync(device);
        using var started = await deviceClient.Http.PostAsync("/api/counter/sessions", null, Ct);
        var session = (await started.Content.ReadFromJsonAsync<CounterSessionResponse>(Ct))!;
        using var intake = await deviceClient.Http.PostAsJsonAsync(
            $"/api/counter/sessions/{session.SessionId}/intake",
            new CounterIntakeRequest("Pixel 7", "Cracked screen", false, false, false), Ct);
        Assert.Equal(HttpStatusCode.OK, intake.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await ActAsync(owner, await IdOfAsync(device), "disable")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await deviceClient.Http.GetAsync("/api/counter/services", Ct)).StatusCode);
        Assert.Equal("1", await fixture.ReadAsTenantAsync(
            shop.TenantId, $"SELECT count(*)::text FROM counter_sessions WHERE id = '{session.SessionId}' AND closed_at IS NULL", Ct));
        using var staffClient = await SignedInAsync(staff);
        var inbox = await staffClient.Http.GetFromJsonAsync<JsonElement>("/api/conversations", Ct);
        Assert.Equal(1, inbox.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Changes_made_at_the_same_time_never_leave_a_half_applied_account()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var staff = await shop.AddStaffAsync(fixture.Api.Services);
        var id = await IdOfAsync(staff);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        using var second = await SignedInAsync(shop.OwnerEmail);

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => (i % 3) switch
        {
            0 => ActAsync(i % 2 == 0 ? owner : second, id, "disable"),
            1 => ResetAsync(i % 2 == 0 ? owner : second, id),
            _ => ActAsync(i % 2 == 0 ? owner : second, id, "enable"),
        }));

        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.OK);
        // Whatever won, the row is whole: if any reset succeeded, the temporary password signs in unless disabled.
        var account = (await ListAsync(owner)).Single();
        var resetWon = responses.Where((_, i) => i % 3 == 1).Any(r => r.StatusCode == HttpStatusCode.OK);
        var login = await LoginStatusAsync(staff, resetWon ? TempPassword : TestShop.DefaultPassword);
        Assert.Equal(account.Disabled ? HttpStatusCode.Unauthorized : HttpStatusCode.OK, login);
        Assert.Equal(resetWon, account.MustChangePassword);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Creating_one_email_at_the_same_time_makes_exactly_one_account()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var owner = await SignedInAsync(shop.OwnerEmail);
        var email = NewEmail("race");

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => CreateAsync(owner, email, "Staff")));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        Assert.Equal("1", await fixture.ReadAcrossShopsAsync("SELECT count(*) FROM users WHERE email = @p", email, Ct));
        Assert.Equal("1", await fixture.ReadAcrossShopsAsync(
            "SELECT count(*) FROM user_roles JOIN users ON users.id = user_id WHERE email = @p", email, Ct));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Account_changes_are_logged_with_ids_only()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var logs = new PasswordTests.RecordingLogs();
        await using var api = new SnapFixApiFactory(fixture.AppConnectionString());
        await using var logged = api.WithWebHostBuilder(b => b.ConfigureLogging(l =>
            l.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddFilter<PasswordTests.RecordingLogs>(null, LogLevel.Trace).AddProvider(logs)));
        using var owner = new ApiClient(logged.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));
        await owner.SignInAsync(shop, Ct);
        var email = NewEmail("staff");

        using var created = await CreateAsync(owner, email, "Staff");
        var id = (await created.Content.ReadFromJsonAsync<AccountResponse>(Ct))!.Id.ToString();
        using var disabled = await ActAsync(owner, id, "disable");
        using var enabled = await ActAsync(owner, id, "enable");
        using var reset = await ResetAsync(owner, id, ChosenPassword);

        var security = logs.Lines.Where(l => l.Category == SecurityEvents.Category).Select(l => l.Text).ToList();
        Assert.Equal(4, security.Count);
        foreach (var name in new[]
                 {
                     SecurityEvents.AccountCreated, SecurityEvents.AccountDisabled, SecurityEvents.AccountEnabled,
                     SecurityEvents.OwnerReset,
                 })
        {
            Assert.Single(security, l => l.Contains(name, StringComparison.Ordinal) && l.Contains(id, StringComparison.Ordinal));
        }

        foreach (var line in logs.Lines.Select(l => l.Text))
        {
            Assert.DoesNotContain(email, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(shop.OwnerEmail, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(TempPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(ChosenPassword, line, StringComparison.Ordinal);
        }
    }
}
