using System.Globalization;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>
/// A shop's identity and regional settings. SnapFix is not tied to one country, so every
/// time, price and message is interpreted through the shop's time zone, currency and locale.
/// </summary>
public sealed class ShopProfile : ITenantOwned
{
    public const int NameMaxLength = 200;

    private ShopProfile(Guid id, Guid tenantId, string name, string timeZone, string currency, string locale)
    {
        Id = id;
        TenantId = tenantId;
        Name = name;
        TimeZone = timeZone;
        Currency = currency;
        Locale = locale;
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

    public static ShopProfile Create(Guid tenantId, string name, string timeZone, string currency, string locale)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id is required.", nameof(tenantId));
        }

        name = name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > NameMaxLength)
        {
            throw new ArgumentException($"Shop name must be 1-{NameMaxLength} characters.", nameof(name));
        }

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _) || !TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZone, out _))
        {
            throw new ArgumentException($"'{timeZone}' is not a known IANA time zone.", nameof(timeZone));
        }

        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetterUpper))
        {
            throw new ArgumentException("Currency must be an ISO 4217 code such as 'USD'.", nameof(currency));
        }

        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(locale, predefinedOnly: true);
        }
        catch (CultureNotFoundException ex)
        {
            throw new ArgumentException($"'{locale}' is not a known locale.", nameof(locale), ex);
        }

        return new ShopProfile(Guid.CreateVersion7(), tenantId, name, timeZone, currency, culture.Name);
    }
}
