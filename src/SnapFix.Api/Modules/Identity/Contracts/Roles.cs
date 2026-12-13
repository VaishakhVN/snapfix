namespace SnapFix.Api.Modules.Identity.Contracts;

/// <summary>
/// The role names of a shop's accounts. Other modules name roles through this contract, never through the module's
/// internals (CLAUDE.md, module boundaries).
/// </summary>
public static class Roles
{
    public const string Owner = "Owner";
    public const string Staff = "Staff";

    /// <summary>
    /// A shop-owned counter device (ADR 0013). It may use the counter's routes only, and is never also staff: neither policy
    /// admits an account that holds this role together with Owner or Staff.
    /// </summary>
    public const string Counter = "Counter";

    public static readonly IReadOnlyList<string> All = [Owner, Staff, Counter];
}
