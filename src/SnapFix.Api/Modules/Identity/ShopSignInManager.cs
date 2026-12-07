using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Identity;

/// <summary>
/// Identity's sign-in manager, with a disabled account refused everywhere (ADR 0019): at sign-in, at the current-password
/// check of a password change, and on every signed-in request, where the security stamp is checked (ADR 0018). Disabling also
/// replaces the stamp, so this is a second, independent check: neither alone may let a disabled account in.
/// An account of an inactive shop is refused the same way (ADR 0021): deactivating replaces every stamp of the shop, and
/// the shop is checked again here, uncached, on every request.
/// </summary>
public sealed class ShopSignInManager(
    UserManager<ApplicationUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<ApplicationUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<ApplicationUser> confirmation,
    IShopStatus shops)
    : SignInManager<ApplicationUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public override async Task<bool> CanSignInAsync(ApplicationUser user) =>
        user.DisabledAt is null && await IsShopActiveAsync(user) && await base.CanSignInAsync(user);

    public override async Task<ApplicationUser?> ValidateSecurityStampAsync(ClaimsPrincipal? principal)
    {
        var user = await base.ValidateSecurityStampAsync(principal);
        return user is { DisabledAt: null } && await IsShopActiveAsync(user) ? user : null;
    }

    private Task<bool> IsShopActiveAsync(ApplicationUser user) =>
        shops.IsActiveAsync(user.TenantId, CancellationToken.None);
}
