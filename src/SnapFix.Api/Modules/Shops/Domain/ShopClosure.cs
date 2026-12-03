using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>
/// One closure, stored exactly as entered. Closures are never merged: Scheduling takes their union
/// when it calculates availability, so removing one leaves the others in force.
/// </summary>
public sealed class ShopClosure : ITenantOwned
{
    private ShopClosure(
        Guid id, Guid tenantId, DateOnly firstDate, DateOnly lastDate, int? startMinute, int? endMinute, string? reason, int version)
    {
        Id = id;
        TenantId = tenantId;
        FirstDate = firstDate;
        LastDate = lastDate;
        StartMinute = startMinute;
        EndMinute = endMinute;
        Reason = reason;
        Version = version;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public DateOnly FirstDate { get; private set; }

    /// <summary>Inclusive.</summary>
    public DateOnly LastDate { get; private set; }

    /// <summary>Null for an all-day closure.</summary>
    public int? StartMinute { get; private set; }

    /// <summary>Null for an all-day closure.</summary>
    public int? EndMinute { get; private set; }

    /// <summary>Internal. Must never appear in availability.</summary>
    public string? Reason { get; private set; }

    public int Version { get; private set; }

    public static ShopClosure Create(
        Guid tenantId, DateOnly firstDate, DateOnly lastDate, int? startMinute, int? endMinute, string? reason)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id is required.", nameof(tenantId));
        }

        var errors = ClosureRules.Validate(firstDate, lastDate, startMinute, endMinute, reason);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors.SelectMany(e => e.Value)));
        }

        return new ShopClosure(
            Guid.CreateVersion7(), tenantId, firstDate, lastDate, startMinute, endMinute,
            ClosureRules.NormalizeReason(reason), version: 1);
    }
}
