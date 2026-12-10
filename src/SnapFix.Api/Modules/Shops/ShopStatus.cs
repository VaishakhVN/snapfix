using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Shops;

internal sealed class ShopStatus(AppDbContext db) : IShopStatus
{
    public Task<bool> IsActiveAsync(Guid tenantId, CancellationToken cancellationToken) =>
        db.Tenants.AnyAsync(t => t.Id == tenantId && t.IsActive, cancellationToken);
}
