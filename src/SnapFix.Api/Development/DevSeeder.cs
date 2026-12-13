using Microsoft.AspNetCore.Identity;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Operations;

namespace SnapFix.Api.Development;

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public bool Enabled { get; set; }

    /// <summary>Local-only password shared by the seeded owner and counter device accounts.</summary>
    public string? OwnerPassword { get; set; }
}

/// <summary>
/// Seeds two demo shops in different regions so tenant isolation and regional settings are
/// visible from the first run, each with one counter device (ADR 0013). Runs only in the Development environment, and is
/// idempotent: a shop seeded before the counter existed gets its device on the next start.
/// </summary>
public static class DevSeeder
{
    public static readonly IReadOnlyList<ShopDefinition> Shops =
    [
        new("Northside Phone Repair", "owner@northside.test", "America/Chicago", "USD", "en-US"),
        new("Harbour Device Clinic", "owner@harbour.test", "Europe/London", "GBP", "en-GB"),
    ];

    /// <summary>The counter device of each seeded shop, by its owner's email.</summary>
    public static readonly IReadOnlyDictionary<string, string> CounterDevices = new Dictionary<string, string>
    {
        ["owner@northside.test"] = "counter@northside.test",
        ["owner@harbour.test"] = "counter@harbour.test",
    };

    public static async Task SeedAsync(WebApplication app, CancellationToken cancellationToken)
    {
        var options = app.Configuration.GetSection(SeedOptions.SectionName).Get<SeedOptions>() ?? new SeedOptions();
        if (!app.Environment.IsDevelopment() || !options.Enabled)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(options.OwnerPassword))
        {
            throw new InvalidOperationException("Seed:OwnerPassword must be set when Seed:Enabled is true.");
        }

        await ShopProvisioner.EnsureRolesAsync(app.Services);

        foreach (var shop in Shops)
        {
            Guid tenantId;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                tenantId = await users.FindByEmailAsync(shop.OwnerEmail) is { } owner
                    ? owner.TenantId
                    : Guid.Empty;
            }

            if (tenantId == Guid.Empty)
            {
                tenantId = await ShopProvisioner.ProvisionAsync(app.Services, shop, options.OwnerPassword, cancellationToken);
                app.Logger.LogInformation("Seeded development shop {ShopName}", shop.Name);
            }

            await EnsureCounterDeviceAsync(app, tenantId, CounterDevices[shop.OwnerEmail], options.OwnerPassword);
        }
    }

    /// <summary>A device account that reaches the counter only. Users have no RLS, so it is found by its email.</summary>
    private static async Task EnsureCounterDeviceAsync(WebApplication app, Guid tenantId, string email, string password)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var device = await users.FindByEmailAsync(email);
        if (device is null)
        {
            device = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, TenantId = tenantId };
            Check(await users.CreateAsync(device, password), "create the counter device");
            app.Logger.LogInformation("Seeded a counter device for tenant {TenantId}", tenantId);
        }

        // Also completes an account whose role was not added, after an interrupted start.
        if (!await users.IsInRoleAsync(device, Roles.Counter))
        {
            Check(await users.AddToRoleAsync(device, Roles.Counter), "assign the counter role");
        }
    }

    private static void Check(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not {action}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }
    }
}
