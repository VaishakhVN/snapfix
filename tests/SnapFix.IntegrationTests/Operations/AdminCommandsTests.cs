using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Operations;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Operations;

/// <summary>Account setup without the development seeder (M6 Part B): all or nothing, and never a silent password reset.</summary>
public sealed class AdminCommandsTests(IntegrationFixture fixture)
{
    private const string Password = "Admin-Command-Passw0rd!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Passwords(params string?[] entries) : IPasswordReader
    {
        private readonly Queue<string?> _entries = new(entries);

        public int Reads { get; private set; }

        public string? Read(string prompt)
        {
            Reads++;
            return _entries.Count > 0 ? _entries.Dequeue() : null;
        }
    }

    private sealed record Run(int Exit, string Output, string Error, int Reads)
    {
        public string All => Output + Error;
    }

    private async Task<Run> RunAsync(string password, params string[] args) => await RunAsync(new Passwords(password), args);

    private async Task<Run> RunAsync(Passwords passwords, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await AdminCommands.RunAsync(fixture.Api.Services, args, passwords, output, error, Ct);
        return new Run(exit, output.ToString(), error.ToString(), passwords.Reads);
    }

    private static string[] CreateShop(string email, string name = "Admin Test Repair", string timeZone = "Europe/London") =>
        ["create-shop", "--name", name, "--time-zone", timeZone, "--currency", "GBP", "--locale", "en-GB", "--owner-email", email];

    private static string NewEmail(string role) => $"{role}-{Guid.NewGuid():N}@admin.test";

    private Task<string> AcrossShopsAsync(string sql, string parameter) => fixture.ReadAcrossShopsAsync(sql, parameter, Ct);

    private Task<string> AsTenantAsync(Guid shop, string sql) => fixture.ReadAsTenantAsync(shop, sql, Ct);

    private static Guid ShopIdOf(Run run) =>
        Guid.Parse(System.Text.RegularExpressions.Regex.Match(run.Output, "Created shop ([0-9a-f-]{36})").Groups[1].Value);

    private async Task<HttpStatusCode> SignInAsync(string email, string password)
    {
        using var client = fixture.Api.CreateApiClient();
        using var response = await client.LoginAsync(email, password, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task Create_shop_makes_the_shop_and_its_owner_together_and_never_prints_the_password()
    {
        var email = NewEmail("owner");

        var run = await RunAsync(Password, CreateShop(email));

        Assert.Equal(AdminCommands.Done, run.Exit);
        Assert.DoesNotContain(Password, run.All, StringComparison.Ordinal);
        var shopId = ShopIdOf(run);
        Assert.Equal("Admin Test Repair", await AsTenantAsync(shopId, "SELECT name FROM shop_profiles"));
        Assert.Equal("1", await AsTenantAsync(shopId, "SELECT count(*)::text FROM shop_schedules"));
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var owner = await users.FindByEmailAsync(email);
        Assert.NotNull(owner);
        Assert.Equal(shopId, owner.TenantId);
        Assert.Equal([Roles.Owner], await users.GetRolesAsync(owner));
        Assert.Equal(HttpStatusCode.OK, await SignInAsync(email, Password));
    }

    [Fact]
    public async Task A_refused_password_leaves_no_shop_and_no_account()
    {
        var email = NewEmail("owner");
        var name = $"Half Made {Guid.NewGuid():N}";

        var run = await RunAsync("short", CreateShop(email, name));

        Assert.Equal(AdminCommands.Failed, run.Exit);
        Assert.Contains("Nothing was created", run.Error, StringComparison.Ordinal);
        Assert.Equal("0", await AcrossShopsAsync("SELECT count(*) FROM shop_profiles WHERE name = @p", name));
        Assert.Equal("0", await AcrossShopsAsync("SELECT count(*) FROM users WHERE email = @p", email));

        // The same command then succeeds: nothing half-made is in the way.
        Assert.Equal(AdminCommands.Done, (await RunAsync(Password, CreateShop(email, name))).Exit);
    }

    [Fact]
    public async Task Running_create_shop_again_changes_nothing_and_never_resets_the_password()
    {
        var email = NewEmail("owner");
        var first = await RunAsync(Password, CreateShop(email));
        var shopId = ShopIdOf(first);

        var again = await RunAsync(new Passwords("Another-Passw0rd-Entirely!"), CreateShop(email, "Renamed"));

        Assert.Equal(AdminCommands.AlreadyExists, again.Exit);
        Assert.Equal(0, again.Reads); // no password asked for, so none can be set
        Assert.Contains(shopId.ToString(), again.Error, StringComparison.Ordinal);
        Assert.Equal("0", await AcrossShopsAsync("SELECT count(*) FROM shop_profiles WHERE name = @p", "Renamed"));
        Assert.Equal("Admin Test Repair", await AsTenantAsync(shopId, "SELECT name FROM shop_profiles"));
        Assert.Equal(HttpStatusCode.OK, await SignInAsync(email, Password));
    }

    [Fact]
    public async Task Invalid_shop_settings_are_refused_before_a_password_is_asked_for()
    {
        var passwords = new Passwords(Password);

        var run = await RunAsync(passwords, CreateShop(NewEmail("owner"), timeZone: "Mars/Olympus_Mons"));

        Assert.Equal(AdminCommands.Failed, run.Exit);
        Assert.Equal(0, run.Reads);
    }

    [Fact]
    public async Task No_password_or_two_different_entries_create_nothing()
    {
        var email = NewEmail("owner");

        var run = await RunAsync(new Passwords([null]), CreateShop(email));

        Assert.Equal(AdminCommands.Failed, run.Exit);
        Assert.Equal("0", await AcrossShopsAsync("SELECT count(*) FROM users WHERE email = @p", email));
    }

    [Theory]
    [InlineData("add-staff", Roles.Staff)]
    [InlineData("add-counter-device", Roles.Counter)]
    public async Task Accounts_join_the_shop_with_one_role_once(string command, string role)
    {
        var shop = ShopIdOf(await RunAsync(Password, CreateShop(NewEmail("owner"))));
        var email = NewEmail(role.ToLowerInvariant());

        var added = await RunAsync(Password, command, "--shop", shop.ToString(), "--email", email);
        var again = await RunAsync(new Passwords("Another-Passw0rd-Entirely!"), command, "--shop", shop.ToString(), "--email", email);

        Assert.Equal(AdminCommands.Done, added.Exit);
        Assert.DoesNotContain(Password, added.All, StringComparison.Ordinal);
        Assert.Equal(AdminCommands.AlreadyExists, again.Exit);
        Assert.Equal(0, again.Reads);
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = await users.FindByEmailAsync(email);
        Assert.NotNull(account);
        Assert.Equal(shop, account.TenantId);
        Assert.Equal([role], await users.GetRolesAsync(account));
        Assert.Equal(HttpStatusCode.OK, await SignInAsync(email, Password));
    }

    [Fact]
    public async Task An_email_in_use_elsewhere_or_an_unknown_shop_is_refused_and_changes_nothing()
    {
        var ownerEmail = NewEmail("owner");
        var shop = ShopIdOf(await RunAsync(Password, CreateShop(ownerEmail)));

        var asStaff = await RunAsync(Password, "add-staff", "--shop", shop.ToString(), "--email", ownerEmail);
        var unknown = await RunAsync(Password, "add-counter-device", "--shop", Guid.NewGuid().ToString(), "--email", NewEmail("counter"));

        Assert.Equal(AdminCommands.Failed, asStaff.Exit);
        Assert.Equal(0, asStaff.Reads);
        Assert.Equal(AdminCommands.Failed, unknown.Exit);
        Assert.Equal(0, unknown.Reads);
        Assert.Equal(HttpStatusCode.OK, await SignInAsync(ownerEmail, Password));
    }

    [Fact]
    public async Task A_refused_account_password_leaves_no_account()
    {
        var shop = ShopIdOf(await RunAsync(Password, CreateShop(NewEmail("owner"))));
        var email = NewEmail("counter");

        var run = await RunAsync("short", "add-counter-device", "--shop", shop.ToString(), "--email", email);

        Assert.Equal(AdminCommands.Failed, run.Exit);
        Assert.Equal("0", await AcrossShopsAsync("SELECT count(*) FROM users WHERE email = @p", email));
    }

    [Theory]
    [InlineData]
    [InlineData("unknown")]
    [InlineData("create-shop", "--name", "Only a name")]
    [InlineData("add-staff", "--shop", "x", "--email", "a@b.test", "--role", "Owner")]
    [InlineData("add-staff", "--shop", "x", "--shop", "y", "--email", "a@b.test")]
    [InlineData("add-staff", "--email")]
    public async Task Anything_else_shows_the_usage_and_asks_for_no_password(params string[] args)
    {
        var run = await RunAsync(new Passwords(Password), args);

        Assert.Equal(AdminCommands.Usage, run.Exit);
        Assert.Equal(0, run.Reads);
        Assert.Contains("Usage:", run.Error, StringComparison.Ordinal);
    }
}
