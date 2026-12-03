using System.Collections.Frozen;
using System.Globalization;
using NodaTime;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>What a shop profile may contain. Used for creating, updating and the stored-data preflight.</summary>
public static class ShopProfileRules
{
    public const int NameMaxLength = 200;
    public const int TimeZoneMaxLength = 64;
    public const int LocaleMaxLength = 16;
    public const int DefaultCapacity = 1;

    /// <summary>A Milestone 2 product limit (ADR 0004).</summary>
    public const int MaxCapacity = 100;

    // Membership, not GetZoneOrNull: that also accepts invented ids such as "UTC+05", which are not IANA zones.
    private static readonly FrozenSet<string> Zones = DateTimeZoneProviders.Tzdb.Ids.ToFrozenSet(StringComparer.Ordinal);

    public static bool IsKnownTimeZone(string? id) => id is { Length: <= TimeZoneMaxLength } && Zones.Contains(id);

    /// <summary>The problems with each field, or an empty dictionary. Nothing is corrected silently.</summary>
    public static Dictionary<string, string[]> Validate(
        string? name, string? timeZone, string? currency, string? locale, int capacity)
    {
        var errors = new Dictionary<string, string[]>();

        // PostgreSQL cannot store U+0000 in text.
        if (name?.Trim().Length is not (> 0 and <= NameMaxLength) || name.Contains('\0', StringComparison.Ordinal))
        {
            errors["name"] = [$"Enter a shop name of 1-{NameMaxLength} characters."];
        }

        if (!IsKnownTimeZone(timeZone))
        {
            errors["timeZone"] = ["Choose a known IANA time zone, such as 'Europe/London'."];
        }

        if (!SupportedCurrencies.IsSupported(currency))
        {
            errors["currency"] = ["Choose a supported ISO 4217 currency, such as 'USD'."];
        }

        if (NormalizeLocale(locale) is not { Length: <= LocaleMaxLength })
        {
            errors["locale"] = ["Choose a known locale, such as 'en-GB'."];
        }

        if (capacity is < 1 or > MaxCapacity)
        {
            errors["capacity"] = [$"Capacity must be a whole number from 1 to {MaxCapacity}."];
        }

        return errors;
    }

    /// <summary>The canonical culture name, or null when the locale is not known.</summary>
    internal static string? NormalizeLocale(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return null;
        }

        try
        {
            return CultureInfo.GetCultureInfo(locale, predefinedOnly: true).Name;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
