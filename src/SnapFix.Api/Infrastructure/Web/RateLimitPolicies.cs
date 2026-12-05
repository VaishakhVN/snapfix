using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Web;

public sealed class LoginRateLimitOptions
{
    public const string SectionName = "RateLimiting:Login";

    public int PermitLimit { get; set; } = 10;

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
    /// Limits login attempts per client IP. Together with Identity's per-account lockout this
    /// slows down both password guessing against one account and spraying across many.
    /// </summary>
    /// <remarks>
    /// Behind a reverse proxy the remote IP is the proxy's until forwarded headers are configured
    /// (planned with the Azure deployment in M7). On Docker Desktop every device on the shop's network arrives from the
    /// Docker bridge's gateway, so the whole shop shares one bucket (ADR 0016, section 5). Forwarded headers are not trusted.
    /// </remarks>
    public static IServiceCollection AddSnapFixRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LoginRateLimitOptions>(configuration.GetSection(LoginRateLimitOptions.SectionName));
        services.Configure<PasswordChangeRateLimitOptions>(configuration.GetSection(PasswordChangeRateLimitOptions.SectionName));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Login, http =>
            {
                var limits = http.RequestServices.GetRequiredService<IOptions<LoginRateLimitOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(
                    http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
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
