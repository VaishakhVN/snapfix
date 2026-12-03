using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Shops;

internal sealed class ShopLocaleReader(AppDbContext db) : IShopLocaleReader
{
    public Task<string> ReadAsync(CancellationToken cancellationToken) =>
        db.ShopProfiles.Select(p => p.Locale).SingleAsync(cancellationToken);
}
