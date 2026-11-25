using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Identity;

/// <summary>Adds the user's tenant to the auth cookie so each request knows its shop without a lookup.</summary>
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
        return identity;
    }
}
