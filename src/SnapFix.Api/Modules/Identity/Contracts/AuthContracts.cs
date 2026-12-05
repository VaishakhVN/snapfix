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
public sealed record SessionResponse(
    Guid UserId, string Email, Guid TenantId, IReadOnlyList<string> Roles, bool SimulatorEnabled);

public sealed record AntiforgeryTokenResponse(string Token, string HeaderName);
