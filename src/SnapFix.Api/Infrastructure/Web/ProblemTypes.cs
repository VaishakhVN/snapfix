namespace SnapFix.Api.Infrastructure.Web;

/// <summary>Stable problem types that clients use to choose a recovery.</summary>
public static class ProblemTypes
{
    /// <summary>The edit was based on an older version of an existing resource.</summary>
    public const string StaleEdit = "urn:snapfix:problem:stale-edit";

    /// <summary>The shop's currency cannot change while a service has a price.</summary>
    public const string CurrencyInUse = "urn:snapfix:problem:currency-in-use";

    /// <summary>A price was entered in a currency that is not the shop's current one.</summary>
    public const string CurrencyChanged = "urn:snapfix:problem:currency-changed";

    /// <summary>The customer opted out, so the shop may not reply.</summary>
    public const string ContactOptedOut = "urn:snapfix:problem:contact-opted-out";

    /// <summary>The client's ID for a reply was used for a different one.</summary>
    public const string ReplyIdReused = "urn:snapfix:problem:reply-id-reused";

    /// <summary>The shop's stored configuration is faulty. A server-side data problem, never "closed".</summary>
    public const string ShopConfiguration = "urn:snapfix:problem:shop-configuration";
}
