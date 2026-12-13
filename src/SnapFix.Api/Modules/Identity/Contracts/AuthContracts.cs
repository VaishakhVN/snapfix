namespace SnapFix.Api.Modules.Identity.Contracts;

public sealed record LoginRequest(string Email, string Password);

/// <param name="CurrentPassword">The account's password now: checked like a sign-in, so wrong entries count toward lockout.</param>
/// <param name="NewPassword">The password from now on. The same rules as at account setup.</param>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <param name="UserId">Who is signed in.</param>
/// <param name="Email">Their email.</param>
/// <param name="TenantId">Their shop.</param>
/// <param name="Roles">Their roles.</param>
/// <param name="SimulatorEnabled">Whether the customer simulator exists, so that its screen can be hidden.</param>
/// <param name="MustChangePassword">
/// The password is a temporary one the owner set: until it is changed, only the session and the password change are allowed
/// (ADR 0019).
/// </param>
public sealed record SessionResponse(
    Guid UserId, string Email, Guid TenantId, IReadOnlyList<string> Roles, bool SimulatorEnabled, bool MustChangePassword);

public sealed record AntiforgeryTokenResponse(string Token, string HeaderName);

/// <summary>A staff or counter device account of the owner's shop (ADR 0019). Owners are not listed: the shop's computer manages them.</summary>
/// <param name="Id">The account.</param>
/// <param name="Email">What it signs in with.</param>
/// <param name="Role">"Staff" or "Counter".</param>
/// <param name="Disabled">Whether the owner disabled it: it cannot sign in.</param>
/// <param name="MustChangePassword">Whether its password is a temporary one the owner set (staff only).</param>
/// <param name="LockedOut">Whether failed sign-ins locked it for a while. Independent of <paramref name="Disabled"/>.</param>
public sealed record AccountResponse(Guid Id, string Email, string Role, bool Disabled, bool MustChangePassword, bool LockedOut);

/// <summary>The shop's counter devices, which an owner or staff member chooses from to start a counter session (ADR 0026).</summary>
/// <param name="Items">The devices, ordered by login email. Each holds only the account ID and the login email.</param>
public sealed record CounterDeviceList(IReadOnlyList<CounterDeviceAccount> Items);

/// <param name="Email">What the account signs in with. Unique across SnapFix.</param>
/// <param name="Role">"Staff" or "Counter". Never "Owner".</param>
/// <param name="Password">
/// The first password. A staff member must change it at their first sign-in; a counter device keeps it.
/// </param>
public sealed record CreateAccountRequest(string Email, string Role, string Password);

/// <param name="Password">
/// The new password. A staff member must change it at their next sign-in; a counter device keeps it.
/// </param>
public sealed record ResetAccountPasswordRequest(string Password);
