namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>
/// The shop's currency, for the Estimates module. An estimate takes its currency from the shop profile when it is confirmed
/// (ADR 0026, section 3); the pricing terms do not carry one.
/// </summary>
public interface IShopCurrencyReader
{
    /// <summary>The shop's ISO 4217 currency code. Null when the profile is missing, which is a data fault.</summary>
    Task<string?> ReadCurrencyAsync(CancellationToken cancellationToken);
}
