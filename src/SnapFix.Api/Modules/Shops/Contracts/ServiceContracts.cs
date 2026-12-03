using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>A repair service. Both prices null means price on request; "0" to "0" means genuinely free.</summary>
public sealed record ServiceResponse(
    Guid Id,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Version,
    string Name,
    [property: Description("Minutes one bench is occupied, 1-1440.")]
    [property: JsonNumberHandling(JsonNumberHandling.Strict)]
    int DurationMinutes,
    [property: Description("Decimal string at the currency's precision, or null for price on request.")] string? PriceMin,
    [property: Description("Decimal string at the currency's precision, or null for price on request.")] string? PriceMax,
    [property: Description("ISO 4217 code of the prices, or null for price on request.")] string? Currency);

/// <summary>
/// A new service. Both prices must be present: null for price on request, "0" for free. Leaving them out
/// by mistake must not change what the service costs.
/// </summary>
public sealed record CreateServiceRequest(
    [property: Description("One line of 1-200 characters, without control characters. Surrounding spaces are removed.")]
    [property: JsonRequired]
    string Name,
    [property: Description("Minutes one bench is occupied, 1-1440.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int DurationMinutes,
    [property: Description("Must be sent. Null for price on request, or a decimal string such as \"49.90\" from 0 up: digits with an optional period, no sign, exponent, separators or leading zeros, at most 9 whole digits and no more decimals than the currency has. Never rounded.")]
    [property: JsonRequired]
    string? PriceMin,
    [property: Description("Must be sent. Null exactly when priceMin is null; otherwise in the same format and at least priceMin. Equal to priceMin for a fixed price.")]
    [property: JsonRequired]
    string? PriceMax,
    [property: Description("The shop currency the owner saw when entering the prices. Required with prices; omitted or null without them. It is checked against the shop, never used to choose a currency.")]
    string? Currency = null);

/// <summary>A complete replacement. Version is the one the edit was based on; a stale one is refused.</summary>
public sealed record UpdateServiceRequest(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Version,
    [property: Description("One line of 1-200 characters, without control characters. Surrounding spaces are removed.")]
    [property: JsonRequired]
    string Name,
    [property: Description("Minutes one bench is occupied, 1-1440.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int DurationMinutes,
    [property: Description("Must be sent. Null for price on request, or a decimal string such as \"49.90\" from 0 up: digits with an optional period, no sign, exponent, separators or leading zeros, at most 9 whole digits and no more decimals than the currency has. Never rounded.")]
    [property: JsonRequired]
    string? PriceMin,
    [property: Description("Must be sent. Null exactly when priceMin is null; otherwise in the same format and at least priceMin. Equal to priceMin for a fixed price.")]
    [property: JsonRequired]
    string? PriceMax,
    [property: Description("The shop currency the owner saw when entering the prices. Required with prices; omitted or null without them. It is checked against the shop, never used to choose a currency.")]
    string? Currency = null);
