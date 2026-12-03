namespace SnapFix.Api.Infrastructure.Tenancy;

/// <summary>
/// The one way to make endpoints tenant-scoped. Endpoint filters cannot be seen on a built endpoint,
/// so the filter and a marker are added together. The marker type is private: nothing else can claim
/// to be tenant-scoped without also getting the filter.
/// </summary>
public static class TenantScopedEndpoints
{
    public static TBuilder RequireTenant<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter<TBuilder, TenantUnitOfWorkFilter>();
        return builder.WithMetadata(new Marker());
    }

    public static bool IsTenantScoped(Endpoint endpoint) => endpoint.Metadata.GetMetadata<Marker>() is not null;

    /// <summary>
    /// For an endpoint whose work must open its own <see cref="TenantUnitOfWork"/>. It needs a shop, but gets no
    /// transaction, so row-level security shows it nothing until it opens one. Each use is named in EndpointGuardTests.
    /// </summary>
    public static TBuilder RequireTenantWithOwnTransaction<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter<TBuilder, TenantRequiredFilter>();
        return builder.WithMetadata(new OwnTransactionMarker());
    }

    public static bool HasOwnTransaction(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<OwnTransactionMarker>() is not null;

    /// <summary>Null if the request has a shop.</summary>
    internal static IResult? RefuseWithoutTenant(HttpContext http) =>
        http.RequestServices.GetRequiredService<ITenantContext>().IsSet
            ? null
            : TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden, title: "This account is not associated with a shop.");

    private sealed class TenantRequiredFilter : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
            RefuseWithoutTenant(context.HttpContext) ?? await next(context);
    }

    private sealed class Marker;

    private sealed class OwnTransactionMarker;
}
