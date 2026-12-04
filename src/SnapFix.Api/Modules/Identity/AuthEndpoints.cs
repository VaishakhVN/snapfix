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

    internal static async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> Login(
        LoginRequest request,
        UserManager<ApplicationUser> users,
        SignInManager<ApplicationUser> signIn,
        IOptions<SimulatorOptions> simulator)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Email and password are required.");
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

    internal static Ok<SessionResponse> GetSession(ClaimsPrincipal user, IOptions<SimulatorOptions> simulator) =>
        TypedResults.Ok(ToSession(user, simulator.Value));

    private static ProblemHttpResult InvalidCredentials() =>
        TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email or password.");

    private static SessionResponse ToSession(ClaimsPrincipal principal, SimulatorOptions simulator) => new(
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.FindFirstValue(ClaimTypes.Email) ?? principal.Identity?.Name ?? string.Empty,
        Guid.Parse(principal.FindFirstValue(TenantResolutionMiddleware.TenantClaimType)!),
        principal.FindAll(ClaimTypes.Role).Select(c => c.Value).Order(StringComparer.Ordinal).ToList(),
        simulator.Enabled);
}
