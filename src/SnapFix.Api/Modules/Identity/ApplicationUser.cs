using Microsoft.AspNetCore.Identity;

namespace SnapFix.Api.Modules.Identity;

/// <summary>A shop staff member. Each user belongs to exactly one shop in M1.</summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
    public Guid TenantId { get; set; }
}

public static class Roles
{
    public const string Owner = "Owner";
    public const string Staff = "Staff";

    public static readonly IReadOnlyList<string> All = [Owner, Staff];
}
