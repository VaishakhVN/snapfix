namespace SnapFix.Api.Modules.Identity.Contracts;

/// <summary>Named authorization policies that other modules' endpoints may require.</summary>
public static class AuthorizationPolicies
{
    /// <summary>Changing a shop's configuration. Held by owners; staff may only read (ADR 0004).</summary>
    public const string ManageShopConfiguration = "ManageShopConfiguration";
}
