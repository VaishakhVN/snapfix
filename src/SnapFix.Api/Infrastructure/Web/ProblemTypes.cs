namespace SnapFix.Api.Infrastructure.Web;

/// <summary>Stable problem types that clients use to choose a recovery.</summary>
public static class ProblemTypes
{
    /// <summary>The edit was based on an older version of an existing resource.</summary>
    public const string StaleEdit = "urn:snapfix:problem:stale-edit";

    /// <summary>The shop's stored configuration is faulty. A server-side data problem, never "closed".</summary>
    public const string ShopConfiguration = "urn:snapfix:problem:shop-configuration";
}
