namespace SnapFix.Api.Modules.Identity.Contracts;

/// <summary>Named authorization policies that other modules' endpoints may require.</summary>
public static class AuthorizationPolicies
{
    /// <summary>Changing a shop's configuration. Held by owners; staff may only read (ADR 0004).</summary>
    public const string ManageShopConfiguration = "ManageShopConfiguration";

    /// <summary>
    /// Anyone signed in, a counter device too: only for the session itself (who am I, sign out). Every other route uses the
    /// default policy, which admits owners and staff only, or <see cref="CounterDevice"/> (ADR 0013).
    /// </summary>
    public const string SignedIn = "SignedIn";

    /// <summary>
    /// Owners and staff, including one whose password is a temporary one that must be changed first: only for changing one's
    /// own password (ADR 0019). The default policy and <see cref="ManageShopConfiguration"/> refuse such an account.
    /// </summary>
    public const string OwnPassword = "OwnPassword";

    /// <summary>A counter device, and nothing else: the counter's routes (ADR 0013).</summary>
    public const string CounterDevice = "CounterDevice";
}
