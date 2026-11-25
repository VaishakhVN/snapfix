using Microsoft.AspNetCore.Identity;
using SnapFix.Api.Modules.Identity;

namespace SnapFix.Api.Development;

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public bool Enabled { get; set; }

    /// <summary>Local-only password shared by the seeded owner accounts.</summary>
    public string? OwnerPassword { get; set; }
}

/// <summary>
/// Seeds two demo shops in different regions so tenant isolation and regional settings are
/// visible from the first run. Runs only in the Development environment, and is idempotent.
/// </summary>
public static class DevSeeder
{
    public static readonly IReadOnlyList<ShopDefinition> Shops =
    [
        new("Northside Phone Repair", "owner@northside.test", "America/Chicago", "USD", "en-US"),
        new("Harbour Device Clinic", "owner@harbour.test", "Europe/London", "GBP", "en-GB"),
    ];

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
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                if (await users.FindByEmailAsync(shop.OwnerEmail) is not null)
                {
                    continue;
                }
            }

            await ShopProvisioner.ProvisionAsync(app.Services, shop, options.OwnerPassword, cancellationToken);
            app.Logger.LogInformation("Seeded development shop {ShopName}", shop.Name);
        }
    }
}
