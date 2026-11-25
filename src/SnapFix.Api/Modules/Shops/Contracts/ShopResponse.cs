namespace SnapFix.Api.Modules.Shops.Contracts;

public sealed record ShopResponse(Guid Id, string Name, string TimeZone, string Currency, string Locale);
