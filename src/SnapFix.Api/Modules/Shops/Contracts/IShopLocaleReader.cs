namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>Reads the current tenant's locale for other modules, inside its transaction.</summary>
public interface IShopLocaleReader
{
    Task<string> ReadAsync(CancellationToken cancellationToken);
}
