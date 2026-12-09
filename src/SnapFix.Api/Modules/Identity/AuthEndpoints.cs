using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Modules.Identity;

public static class AuthEndpoints
{
    // Hashing a throwaway password when the email is unknown keeps the response time similar
    // for "no such user" and "wrong password", so timing does not reveal which emails exist.
    private static readonly Lazy<string> TimingEqualizerHash =
        new(() => new PasswordHasher<ApplicationUser>().HashPassword(new ApplicationUser(), Guid.NewGuid().ToString()));

    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Auth");

        auth.MapGet("/antiforgery", GetAntiforgeryToken).AllowAnonymous().WithName("GetAntiforgeryToken");
        auth.MapPost("/login", Login)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Login)
            .WithName("Login")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        auth.MapPost("/logout", Logout)
            .RequireAuthorization(AuthorizationPolicies.SignedIn)
            .WithName("Logout")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        // Owners and staff, not counter devices: a customer stands at the counter's tablet (ADR 0018). Also a person who must
        // first change a temporary password, for whom this is the only route besides the session itself (ADR 0019).
        auth.MapPost("/password", ChangePassword)
            .RequireAuthorization(AuthorizationPolicies.OwnPassword)
            .RequireRateLimiting(RateLimitPolicies.PasswordChange)
            .WithName("ChangePassword")
            .ClassifyWrite(WriteKind.Other)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        auth.MapGet("/me", GetSession)
            .RequireAuthorization(AuthorizationPolicies.SignedIn)
            .WithName("GetSession")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return auth;
    }

    /// <summary>
    /// Issues an antiforgery token bound to the current identity. The SPA must fetch a new one
    /// after logging in or out, because the token is tied to who is signed in.
    /// </summary>
    internal static Ok<AntiforgeryTokenResponse> GetAntiforgeryToken(HttpContext http, IAntiforgery antiforgery)
    {
        var tokens = antiforgery.GetAndStoreTokens(http);
        return TypedResults.Ok(new AntiforgeryTokenResponse(tokens.RequestToken!, tokens.HeaderName!));
    }

    internal static async Task<Results<Ok<SessionResponse>, ProblemHttpResult, StatusCodeHttpResult>> Login(
        LoginRequest request,
        UserManager<ApplicationUser> users,
        SignInManager<ApplicationUser> signIn,
        AccountSignInLimiter accountLimiter,
        IOptions<SimulatorOptions> simulator)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Email and password are required.");
        }

        // Per account, whether or not it exists, before anything is looked up (ADR 0023). The same empty 429 as the
        // installation's limit, which the status code pages turn into the same problem details.
        if (!accountLimiter.TryAcquire(users.NormalizeEmail(request.Email.Trim())))
        {
            return TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            users.PasswordHasher.VerifyHashedPassword(new ApplicationUser(), TimingEqualizerHash.Value, request.Password);
            return InvalidCredentials();
        }

        // lockoutOnFailure: repeated failures lock the account (Identity lockout options).
        // Locked-out and wrong-password responses are deliberately identical.
        var result = await signIn.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            return InvalidCredentials();
        }

        var principal = await signIn.CreateUserPrincipalAsync(user);
        return TypedResults.Ok(ToSession(principal, simulator.Value));
    }

    internal static async Task<NoContent> Logout(SignInManager<ApplicationUser> signIn)
    {
        await signIn.SignOutAsync();
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Changes the signed-in account's own password (ADR 0018). The current password is checked like a sign-in: a wrong one
    /// counts toward the account's lockout, and a locked-out account is refused. The new hash and a new security stamp are
    /// written in one update, which ends every other sign-in of the account; this one is signed in again with the new stamp.
    /// </summary>
    internal static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> ChangePassword(
        ChangePasswordRequest request,
        ClaimsPrincipal principal,
        UserManager<ApplicationUser> users,
        SignInManager<ApplicationUser> signIn,
        ILoggerFactory loggers)
    {
        if (string.IsNullOrEmpty(request.CurrentPassword) || string.IsNullOrEmpty(request.NewPassword))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "The current and the new password are required.");
        }

        // The security stamp was checked for this request, so the account exists and this sign-in is current.
        var user = await users.GetUserAsync(principal);
        if (user is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Sign in again.");
        }

        var log = loggers.Logger();
        var check = await signIn.CheckPasswordSignInAsync(user, request.CurrentPassword, lockoutOnFailure: true);
        if (!check.Succeeded)
        {
            SecurityEvents.PasswordChangeRefusal(log, user.Id, user.TenantId);
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "The current password is not correct, or the account is locked for a while.");
        }

        if (string.Equals(request.CurrentPassword, request.NewPassword, StringComparison.Ordinal))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["newPassword"] = ["The new password must differ from the current one."],
            });
        }

        // In the same update as the new hash: a temporary password is temporary no longer (ADR 0019).
        user.MustChangePassword = false;
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            // Identity's messages describe the rule, never the password. Nothing was written.
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["newPassword"] = result.Errors.Select(e => e.Description).ToArray(),
            });
        }

        await signIn.RefreshSignInAsync(user);
        SecurityEvents.PasswordChange(log, user.Id, user.TenantId);
        return TypedResults.NoContent();
    }

    internal static Ok<SessionResponse> GetSession(ClaimsPrincipal user, IOptions<SimulatorOptions> simulator) =>
        TypedResults.Ok(ToSession(user, simulator.Value));

    private static ProblemHttpResult InvalidCredentials() =>
        TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email or password.");

    private static SessionResponse ToSession(ClaimsPrincipal principal, SimulatorOptions simulator) => new(
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.FindFirstValue(ClaimTypes.Email) ?? principal.Identity?.Name ?? string.Empty,
        Guid.Parse(principal.FindFirstValue(TenantResolutionMiddleware.TenantClaimType)!),
        principal.FindAll(ClaimTypes.Role).Select(c => c.Value).Order(StringComparer.Ordinal).ToList(),
        simulator.Enabled,
        principal.HasClaim(c => c.Type == IdentityModule.MustChangePasswordClaimType));
}
