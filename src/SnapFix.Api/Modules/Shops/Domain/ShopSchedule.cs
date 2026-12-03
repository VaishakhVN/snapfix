using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>
/// The header of a shop's weekly schedule. Every shop has exactly one, even with no opening hours, so
/// that a save always has a row to lock and a version to check.
/// </summary>
public sealed class ShopSchedule : ITenantOwned
{
    private ShopSchedule(Guid tenantId, int version)
    {
        TenantId = tenantId;
        Version = version;
    }

    public Guid TenantId { get; private set; }

    public int Version { get; private set; }

    public static ShopSchedule Create(Guid tenantId) => new(tenantId, version: 1);
}

/// <summary>One stored opening period. The week is always replaced as a whole, never edited row by row.</summary>
public sealed class OpeningPeriodRow : ITenantOwned
{
    public OpeningPeriodRow(Guid tenantId, int weekday, int opensMinute, int closesMinute)
    {
        TenantId = tenantId;
        Weekday = weekday;
        OpensMinute = opensMinute;
        ClosesMinute = closesMinute;
    }

    public Guid TenantId { get; private set; }

    /// <summary>ISO weekday: 1 is Monday.</summary>
    public int Weekday { get; private set; }

    public int OpensMinute { get; private set; }

    public int ClosesMinute { get; private set; }
}
