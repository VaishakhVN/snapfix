using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Storage;

namespace SnapFix.Api.Infrastructure.Web;

/// <summary>Baseline browser security headers for the API and the SPA it serves.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, IOptions<StorageOptions> storage)
{
    // Photos are shown from the storage account's own origin.
    private readonly string _contentSecurityPolicy =
        $"default-src 'self'; img-src 'self' {storage.Value.PublicOrigin}; frame-ancestors 'none'; object-src 'none'; base-uri 'self'; form-action 'self'";

    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers.ContentSecurityPolicy = _contentSecurityPolicy;
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        return next(context);
    }
}
