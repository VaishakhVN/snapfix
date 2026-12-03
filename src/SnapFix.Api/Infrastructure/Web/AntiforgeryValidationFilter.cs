using Microsoft.AspNetCore.Antiforgery;

namespace SnapFix.Api.Infrastructure.Web;

/// <summary>
/// Requires a valid antiforgery token (header <see cref="HeaderName"/>) on every state-changing
/// API request, including login. The SameSite=Strict auth cookie already blocks classic CSRF;
/// this is defense in depth and also prevents login CSRF.
/// </summary>
public sealed class AntiforgeryValidationFilter : IEndpointFilter
{
    public const string HeaderName = "X-XSRF-TOKEN";
    public const string CookieName = "snapfix.af";

    /// <summary>Stable problem type so clients can refresh a stale token and retry once.</summary>
    public const string ProblemType = "urn:snapfix:problem:antiforgery";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method)
            || HttpMethods.IsHead(http.Request.Method)
            || HttpMethods.IsOptions(http.Request.Method))
        {
            return await next(context);
        }

        var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();

        // Only the header counts. Without it, ASP.NET would look in the form, and so read the whole body first.
        if (string.IsNullOrEmpty(http.Request.Headers[HeaderName]) || !await antiforgery.IsRequestValidAsync(http))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Missing or invalid antiforgery token.",
                type: ProblemType);
        }

        return await next(context);
    }
}
