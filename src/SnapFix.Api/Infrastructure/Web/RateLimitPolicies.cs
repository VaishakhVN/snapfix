using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Web;

public sealed class LoginRateLimitOptions
{
    public const string SectionName = "RateLimiting:Login";

    /// <summary>Sign-in attempts a window across the whole installation (ADR 0023).</summary>
    public int PermitLimit { get; set; } = 60;

    /// <summary>Sign-in attempts a window for one normalised e-mail address (<see cref="AccountSignInLimiter"/>).</summary>
    public int AccountPermitLimit { get; set; } = 5;

    public int WindowSeconds { get; set; } = 60;
}

public sealed class PasswordChangeRateLimitOptions
{
    public const string SectionName = "RateLimiting:PasswordChange";

    public int PermitLimit { get; set; } = 5;

    public int WindowSeconds { get; set; } = 900;
}

public static class RateLimitPolicies
{
    public const string Login = "login";

    /// <summary>
    /// Limits password changes per signed-in account (ADR 0018). The partition is the account's ID from the auth cookie,
    /// which a device cannot forge, not the client address: on Docker Desktop every device shares one address, so an address
    /// limit would let one device use up the whole shop's allowance. Identity's lockout counts wrong current passwords too.
    /// </summary>
    public const string PasswordChange = "password-change";

    /// <summary>
    /// Limits sign-in attempts across the whole installation (ADR 0023), one window for every device: on Docker Desktop every
    /// device arrives from one address (ADR 0016, section 5), and forwarded headers are not trusted, so a client address
    /// would mean nothing more. The login endpoint also limits each account (<see cref="AccountSignInLimiter"/>), and
    /// Identity's lockout stays. Whoever uses up this window blocks every sign-in in the shop until it ends.
    /// </summary>
    public static IServiceCollection AddSnapFixRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LoginRateLimitOptions>(configuration.GetSection(LoginRateLimitOptions.SectionName));
        services.Configure<PasswordChangeRateLimitOptions>(configuration.GetSection(PasswordChangeRateLimitOptions.SectionName));

        services.AddSingleton<AccountSignInLimiter>();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Login, http =>
            {
                var limits = http.RequestServices.GetRequiredService<IOptions<LoginRateLimitOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(
                    "installation",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = limits.PermitLimit,
                        Window = TimeSpan.FromSeconds(limits.WindowSeconds),
                        QueueLimit = 0,
                    });
            });
            options.AddPolicy(PasswordChange, http =>
            {
                var limits = http.RequestServices.GetRequiredService<IOptions<PasswordChangeRateLimitOptions>>().Value;
                // Authorization runs first, so the account is known; "anonymous" is only a fallback that is never reached.
                return RateLimitPartition.GetFixedWindowLimiter(
                    http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = limits.PermitLimit,
                        Window = TimeSpan.FromSeconds(limits.WindowSeconds),
                        QueueLimit = 0,
                    });
            });
        });

        return services;
    }
}
