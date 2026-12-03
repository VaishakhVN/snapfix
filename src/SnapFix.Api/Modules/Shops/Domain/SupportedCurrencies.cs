using System.Collections.Frozen;

namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>
/// Currencies a shop may use. Source: ISO 4217 list one, published 2026-09-17 by SIX. Fund codes,
/// precious metals, testing codes and codes without a minor unit are left out. Grouped by the number
/// of decimal places, as in the standard. To update, compare with a newer edition and change the date.
/// </summary>
public static class SupportedCurrencies
{
    private const string NoDecimals =
        "BIF CLP DJF GNF ISK JPY KMF KRW PYG RWF UGX VND VUV XAF XOF XPF";

    private const string TwoDecimals =
        "AED AFN ALL AMD AOA ARS AUD AWG AZN BAM BBD BDT BMD BND BOB BRL BSD BTN BWP BYN BZD CAD CDF CHF CNY COP " +
        "CRC CUP CVE CZK DKK DOP DZD EGP ERN ETB EUR FJD FKP GBP GEL GHS GIP GMD GTQ GYD HKD HNL HTG HUF IDR ILS " +
        "INR IRR JMD KES KGS KHR KPW KYD KZT LAK LBP LKR LRD LSL MAD MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN " +
        "MYR MZN NAD NGN NIO NOK NPR NZD PAB PEN PGK PHP PKR PLN QAR RON RSD RUB SAR SBD SCR SDG SEK SGD SHP SLE " +
        "SOS SRD SSP STN SVC SYP SZL THB TJS TMT TOP TRY TTD TWD TZS UAH USD UYU UZS VED VES WST XCD XCG YER ZAR " +
        "ZMW ZWG";

    private const string ThreeDecimals = "BHD IQD JOD KWD LYD OMR TND";

    private static readonly FrozenDictionary<string, int> Decimals =
        new[] { (NoDecimals, 0), (TwoDecimals, 2), (ThreeDecimals, 3) }
            .SelectMany(group => group.Item1.Split(' ').Select(code => (code, group.Item2)))
            .ToFrozenDictionary(c => c.code, c => c.Item2, StringComparer.Ordinal);

    public static bool IsSupported(string? code) => DecimalPlaces(code) is not null;

    /// <summary>How many decimals the currency has, or null when it is not supported.</summary>
    public static int? DecimalPlaces(string? code) =>
        code is not null && Decimals.TryGetValue(code, out var decimals) ? decimals : null;
}
