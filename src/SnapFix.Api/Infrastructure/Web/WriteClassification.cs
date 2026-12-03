namespace SnapFix.Api.Infrastructure.Web;

public enum WriteKind
{
    /// <summary>Changes shop configuration. Must require the ManageShopConfiguration policy.</summary>
    Configuration,

    /// <summary>Any other state change. Also needs a named exemption in the endpoint guard test.</summary>
    Other,
}

/// <summary>
/// Endpoint metadata saying what kind of write an endpoint performs. It grants and denies nothing;
/// the endpoint guard test uses it so that no new write can be added without deciding who may call it.
/// </summary>
public sealed record WriteClassification(WriteKind Kind);

public static class WriteClassificationExtensions
{
    public static TBuilder ClassifyWrite<TBuilder>(this TBuilder builder, WriteKind kind)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new WriteClassification(kind));
}
