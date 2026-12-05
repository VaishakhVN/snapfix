using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Web;

public sealed class LoginRateLimitOptions
{
    public const string SectionName = "RateLimiting:Login";

    public int PermitLimit { get; set; } = 10;

    public int WindowSeconds { get; set; } = 60;
}

public static class RateLimitPolicies
{
    public const string Login = "login";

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
        });

        return services;
    }
}
