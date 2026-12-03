using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Shops.Contracts;

public sealed record ShopResponse(
    Guid Id,
    string Name,
    string TimeZone,
    string Currency,
    string Locale,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Capacity,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] int Version);

/// <summary>A whole profile. Version is the one the edit was based on; a stale one is refused.</summary>
public sealed record UpdateShopRequest(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string TimeZone,
    [property: JsonRequired] string Currency,
    [property: JsonRequired] string Locale,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Capacity,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Version);
