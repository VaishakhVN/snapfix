namespace SnapFix.Api.Infrastructure.Tenancy;

/// <summary>
/// Sets the scoped <see cref="TenantContext"/> from the authenticated user's tenant claim.
/// The tenant is never taken from request input (route, query, body or headers).
/// </summary>
public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public const string TenantClaimType = "snapfix:tenant_id";

    public Task InvokeAsync(HttpContext context, TenantContext tenantContext)
    {
        if (context.User.Identity?.IsAuthenticated == true
            && Guid.TryParse(context.User.FindFirst(TenantClaimType)?.Value, out var tenantId)
            && tenantId != Guid.Empty)
        {
            tenantContext.Set(tenantId);
        }

        return next(context);
    }
}
