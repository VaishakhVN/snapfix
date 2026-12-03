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

    private sealed class Marker;
}
