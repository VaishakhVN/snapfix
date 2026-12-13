using Microsoft.AspNetCore.Identity;

namespace SnapFix.Api.Modules.Identity;

/// <summary>A shop's account: a staff member, or a counter device (ADR 0013). Each belongs to exactly one shop.</summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
    public Guid TenantId { get; set; }

    /// <summary>
    /// When the shop's owner disabled the account, or null (ADR 0019). A disabled account cannot sign in, and its sign-ins end
    /// at once. Independent of Identity's lockout, which expires by itself and which an unlock clears.
    /// </summary>
    public DateTimeOffset? DisabledAt { get; set; }

    /// <summary>
    /// The password is a temporary one the owner set (ADR 0019): until the person changes it, the account reaches only its
    /// session and the password change. Never set for a counter device.
    /// </summary>
    public bool MustChangePassword { get; set; }
}
