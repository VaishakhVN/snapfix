using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>A repair the shop offers. Without a price it is "price on request", never free.</summary>
public sealed class ShopService : ITenantOwned
{
    private ShopService(
        Guid id, Guid tenantId, string name, int durationMinutes, decimal? priceMin, decimal? priceMax, string? priceCurrency, int version)
    {
        Id = id;
        TenantId = tenantId;
        Name = name;
        DurationMinutes = durationMinutes;
        PriceMin = priceMin;
        PriceMax = priceMax;
        PriceCurrency = priceCurrency;
        Version = version;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }

    /// <summary>How long one bench is occupied.</summary>
    public int DurationMinutes { get; private set; }

    public decimal? PriceMin { get; private set; }

    public decimal? PriceMax { get; private set; }

    /// <summary>Always the shop's currency: a composite foreign key refuses anything else.</summary>
    public string? PriceCurrency { get; private set; }

    public int Version { get; private set; }

    /// <summary>Set once. An archived service has no price, so that it cannot block a currency change (ADR 0006).</summary>
    public DateTimeOffset? ArchivedAt { get; private set; }

    /// <summary>The input must already have passed <see cref="ServiceRules"/>.</summary>
    public static ShopService Create(Guid tenantId, string name, int durationMinutes, ServicePrice? price)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id is required.", nameof(tenantId));
        }

        return new ShopService(
            Guid.CreateVersion7(), tenantId, name.Trim(), durationMinutes, price?.Min, price?.Max, price?.Currency, version: 1);
    }
}
