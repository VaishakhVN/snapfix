using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Identity;

/// <summary>
/// Adds the user's tenant to the auth cookie so each request knows its shop without a lookup, and whether the password is a
/// temporary one that must be changed first (ADR 0019). The principal is rebuilt on every request (ADR 0018), so both are
/// current.
/// </summary>
internal sealed class TenantClaimsPrincipalFactory(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole<Guid>>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(TenantResolutionMiddleware.TenantClaimType, user.TenantId.ToString()));
        if (user.MustChangePassword)
        {
            identity.AddClaim(new Claim(IdentityModule.MustChangePasswordClaimType, "true"));
        }
        return identity;
    }
}
