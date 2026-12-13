using Microsoft.AspNetCore.Identity;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Operations;

public sealed record ShopDefinition(string Name, string OwnerEmail, string TimeZone, string Currency, string Locale);

/// <summary>
/// Creates a shop (tenant + profile) and its owner account in one transaction: a failure leaves neither. Used by the
/// production account setup (<see cref="AdminCommands"/>), the development seeder and tests. Self-service onboarding (W9)
/// will replace it with a proper module once it exists; it lives here because it spans the Shops, Identity and
/// Conversations modules.
/// </summary>
public static class ShopProvisioner
{
    public static async Task<Guid> ProvisionAsync(
        IServiceProvider services, ShopDefinition shop, string ownerPassword, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var db = provider.GetRequiredService<AppDbContext>();
        var users = provider.GetRequiredService<UserManager<ApplicationUser>>();
        var timeProvider = provider.GetRequiredService<TimeProvider>();

        var tenant = Tenant.Create(timeProvider.GetUtcNow());
        provider.GetRequiredService<TenantContext>().Set(tenant.Id);

        // One transaction for tenant, profile and owner: a failure leaves no half-created shop.
        await using var transaction = await provider.GetRequiredService<TenantUnitOfWork>().BeginAsync(cancellationToken);

        db.Tenants.Add(tenant);
        db.ShopProfiles.Add(ShopProfile.Create(tenant.Id, shop.Name, shop.TimeZone, shop.Currency, shop.Locale));
        db.ShopSchedules.Add(ShopSchedule.Create(tenant.Id));
        db.Add(ChannelEndpoint.CreateSimulated(tenant.Id));
        await db.SaveChangesAsync(cancellationToken);

        var owner = new ApplicationUser
        {
            UserName = shop.OwnerEmail,
            Email = shop.OwnerEmail,
            EmailConfirmed = true,
            TenantId = tenant.Id,
        };
        EnsureSucceeded(await users.CreateAsync(owner, ownerPassword), "create owner");
        EnsureSucceeded(await users.AddToRoleAsync(owner, Roles.Owner), "assign owner role");

        await transaction.CommitAsync(cancellationToken);
        return tenant.Id;
    }

    public static async Task EnsureRolesAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role))
            {
                EnsureSucceeded(await roles.CreateAsync(new IdentityRole<Guid>(role)), $"create role {role}");
            }
        }
    }

    private static void EnsureSucceeded(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Failed to {action}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }
    }
}
