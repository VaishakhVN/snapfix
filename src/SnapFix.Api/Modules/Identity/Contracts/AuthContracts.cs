namespace SnapFix.Api.Modules.Identity.Contracts;

public sealed record LoginRequest(string Email, string Password);

public sealed record SessionResponse(Guid UserId, string Email, Guid TenantId, IReadOnlyList<string> Roles);

public sealed record AntiforgeryTokenResponse(string Token, string HeaderName);
