using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Shops;

internal sealed class ShopCurrencyReader(AppDbContext db) : IShopCurrencyReader
{
    public Task<string?> ReadCurrencyAsync(CancellationToken cancellationToken) =>
        db.ShopProfiles.AsNoTracking().Select(p => (string?)p.Currency).SingleOrDefaultAsync(cancellationToken);
}
