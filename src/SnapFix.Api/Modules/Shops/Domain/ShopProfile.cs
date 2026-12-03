using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>
/// A shop's identity, regional settings and capacity. SnapFix is not tied to one country, so every
/// time, price and message is interpreted through the shop's time zone, currency and locale.
/// </summary>
public sealed class ShopProfile : ITenantOwned
{
    private ShopProfile(
        Guid id, Guid tenantId, string name, string timeZone, string currency, string locale, int capacity, int version)
    {
        Id = id;
        TenantId = tenantId;
        Name = name;
        TimeZone = timeZone;
        Currency = currency;
        Locale = locale;
        Capacity = capacity;
        Version = version;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; }

    /// <summary>IANA time zone id, e.g. <c>Europe/London</c>.</summary>
    public string TimeZone { get; private set; }

    /// <summary>ISO 4217 currency code, e.g. <c>GBP</c>.</summary>
    public string Currency { get; private set; }

    /// <summary>BCP 47 culture name, e.g. <c>en-GB</c>.</summary>
    public string Locale { get; private set; }

    /// <summary>How many benches can be occupied at the same time.</summary>
    public int Capacity { get; private set; }

    /// <summary>Increases with every save, so an edit based on older data can be refused.</summary>
    public int Version { get; private set; }

    public static ShopProfile Create(Guid tenantId, string name, string timeZone, string currency, string locale)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id is required.", nameof(tenantId));
        }

        var profile = new ShopProfile(
            Guid.CreateVersion7(), tenantId, name, timeZone, currency, locale, ShopProfileRules.DefaultCapacity, version: 0);
        profile.Update(name, timeZone, currency, locale, ShopProfileRules.DefaultCapacity);
        return profile;
    }

    /// <summary>Replaces the settings. Callers report invalid input first; this is the last line of defence.</summary>
    public void Update(string name, string timeZone, string currency, string locale, int capacity)
    {
        var errors = ShopProfileRules.Validate(name, timeZone, currency, locale, capacity);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors.SelectMany(e => e.Value)));
        }

        Name = name.Trim();
        TimeZone = timeZone;
        Currency = currency;
        Locale = ShopProfileRules.NormalizeLocale(locale)!;
        Capacity = capacity;
        Version++;
    }
}
