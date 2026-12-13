using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Operations;

namespace SnapFix.IntegrationTests.Fixtures;

public sealed record TestShop(Guid TenantId, string Name, string OwnerEmail, string OwnerPassword)
{
    public const string DefaultPassword = "Integration-Test-Passw0rd!";

    /// <summary>Provisions a uniquely named shop and owner so tests never depend on each other's data.</summary>
    public static async Task<TestShop> CreateAsync(
        IServiceProvider services, CancellationToken cancellationToken, string timeZone = "Europe/Berlin")
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var definition = new ShopDefinition($"Test Shop {suffix}", $"owner-{suffix}@example.test", timeZone, "EUR", "de-DE");
        var tenantId = await ShopProvisioner.ProvisionAsync(services, definition, DefaultPassword, cancellationToken);
        return new TestShop(tenantId, definition.Name, definition.OwnerEmail, DefaultPassword);
    }

    /// <summary>Adds a Staff account to this shop and returns its email. Staff exist only in tests so far.</summary>
    public async Task<string> AddStaffAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"staff-{Guid.NewGuid():N}@example.test";
        var staff = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, TenantId = TenantId };
        Assert.True((await users.CreateAsync(staff, DefaultPassword)).Succeeded);
        Assert.True((await users.AddToRoleAsync(staff, Roles.Staff)).Succeeded);
        return email;
    }

    /// <summary>Adds a counter device's account to this shop and returns its email (ADR 0013).</summary>
    public async Task<string> AddCounterDeviceAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"counter-{Guid.NewGuid():N}@example.test";
        var device = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, TenantId = TenantId };
        Assert.True((await users.CreateAsync(device, DefaultPassword)).Succeeded);
        Assert.True((await users.AddToRoleAsync(device, Roles.Counter)).Succeeded);
        return email;
    }
}
