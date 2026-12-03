using System.Globalization;
using System.Text.RegularExpressions;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>A price range. Minimum and maximum are equal for a fixed price and both zero when free.</summary>
public sealed record ServicePrice(decimal Min, decimal Max, string Currency);

/// <summary>What a service may contain. Nothing is rounded or corrected silently.</summary>
public static partial class ServiceRules
{
    public const int NameMaxLength = 200;

    /// <summary>A Milestone 2 product limit, deliberate even on a 25-hour local date (ADR 0004).</summary>
    public const int MaxDurationMinutes = 1440;

    /// <summary>
    /// The problems with each field, or an empty dictionary. <paramref name="price"/> is null for price on
    /// request, which is different from a price of zero.
    /// </summary>
    public static Dictionary<string, string[]> Validate(
        string? name, int durationMinutes, string? priceMin, string? priceMax, string? currency, out ServicePrice? price)
    {
        price = null;
        var errors = new Dictionary<string, string[]>();

        if (name?.Trim().Length is not (> 0 and <= NameMaxLength) || name.Trim().Any(char.IsControl))
        {
            errors["name"] = [$"Enter a service name of 1-{NameMaxLength} characters on one line."];
        }

        if (durationMinutes is < 1 or > MaxDurationMinutes)
        {
            errors["durationMinutes"] = [$"The duration must be 1-{MaxDurationMinutes} whole minutes."];
        }

        if (priceMin is null && priceMax is null)
        {
            if (currency is not null)
            {
                errors["currency"] = ["Leave the currency out when the price is on request."];
            }

            return errors;
        }

        if (priceMin is null || priceMax is null)
        {
            errors[priceMin is null ? "priceMin" : "priceMax"] =
                ["Give both a minimum and a maximum, or neither for price on request."];
            return errors;
        }

        if (SupportedCurrencies.DecimalPlaces(currency) is not { } decimals)
        {
            errors["currency"] = ["Send the shop currency the prices were entered in."];
            return errors;
        }

        var min = ParseAmount(priceMin, decimals);
        var max = ParseAmount(priceMax, decimals);
        if (min is null)
        {
            errors["priceMin"] = [AmountMessage(currency!, decimals)];
        }

        if (max is null)
        {
            errors["priceMax"] = [AmountMessage(currency!, decimals)];
        }

        if (min > max)
        {
            errors["priceMax"] = ["The maximum must not be below the minimum."];
        }

        if (errors.Count == 0)
        {
            price = new ServicePrice(min!.Value, max!.Value, currency!);
        }

        return errors;
    }

    /// <summary>An amount at its currency's display precision, always with a period.</summary>
    public static string Format(decimal amount, string currency) =>
        amount.ToString($"F{SupportedCurrencies.DecimalPlaces(currency) ?? 3}", CultureInfo.InvariantCulture);

    /// <summary>Reads the original text strictly, so precision is checked before any conversion.</summary>
    private static decimal? ParseAmount(string text, int decimals)
    {
        var match = Amount().Match(text);
        return match.Success && match.Groups["fraction"].Length <= decimals
            ? decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
            : null;
    }

    private static string AmountMessage(string currency, int decimals) =>
        $"Enter an amount from 0 to 999999999 with a period and at most {decimals} decimals for {currency}.";

    // Nine whole digits is what numeric(12,3) holds. No sign, exponent, spaces, commas or leading zeros.
    [GeneratedRegex(@"\A(?:0|[1-9][0-9]{0,8})(?:\.(?<fraction>[0-9]+))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Amount();
}
