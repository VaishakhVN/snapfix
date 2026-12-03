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
    [property: JsonRequired] string Name,
    [property: Description("Minutes one bench is occupied, 1-1440.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int DurationMinutes,
    [property: Description("Decimal string such as \"49.90\" with no more decimals than the currency has, or null for price on request.")]
    [property: JsonRequired]
    string? PriceMin,
    [property: Description("Decimal string, at least priceMin, or null for price on request. Equal to priceMin for a fixed price.")]
    [property: JsonRequired]
    string? PriceMax,
    [property: Description("The shop currency the owner saw when entering the prices. Required with prices; omitted or null without them. It is checked against the shop, never used to choose a currency.")]
    string? Currency = null);

/// <summary>A complete replacement. Version is the one the edit was based on; a stale one is refused.</summary>
public sealed record UpdateServiceRequest(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Version,
    [property: JsonRequired] string Name,
    [property: Description("Minutes one bench is occupied, 1-1440.")]
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)]
    int DurationMinutes,
    [property: Description("Decimal string such as \"49.90\" with no more decimals than the currency has, or null for price on request.")]
    [property: JsonRequired]
    string? PriceMin,
    [property: Description("Decimal string, at least priceMin, or null for price on request. Equal to priceMin for a fixed price.")]
    [property: JsonRequired]
    string? PriceMax,
    [property: Description("The shop currency the owner saw when entering the prices. Required with prices; omitted or null without them. It is checked against the shop, never used to choose a currency.")]
    string? Currency = null);
