namespace SnapFix.Api.Infrastructure.Web;

/// <summary>Baseline browser security headers for the API and the SPA it serves.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    // Photos come from the API itself (ADR 0022): no other origin is allowed.
    private const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self'; frame-ancestors 'none'; object-src 'none'; base-uri 'self'; form-action 'self'";

    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        return next(context);
    }
}
