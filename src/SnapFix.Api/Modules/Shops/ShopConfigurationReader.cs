using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Shops;

internal sealed class ShopConfigurationReader(AppDbContext db) : IShopConfigurationReader
{
    public async Task<ShopConfiguration> ReadAsync(
        Guid serviceId, DateOnly closuresFrom, CancellationToken cancellationToken)
    {
        var profile = await db.ShopProfiles.AsNoTracking()
            .Select(p => new ShopRegion(p.TimeZone, p.Capacity))
            .SingleOrDefaultAsync(cancellationToken);

        var hasSchedule = await db.ShopSchedules.AnyAsync(cancellationToken);
        var hours = await db.OpeningPeriods.AsNoTracking()
            .Select(p => new WeeklyPeriod(p.Weekday, p.OpensMinute, p.ClosesMinute))
            .ToListAsync(cancellationToken);

        var closures = await db.ShopClosures.AsNoTracking()
            .Where(c => c.LastDate >= closuresFrom)
            .Select(c => new ClosurePeriod(c.FirstDate, c.LastDate, c.StartMinute, c.EndMinute))
            .ToListAsync(cancellationToken);

        var serviceMinutes = await db.ShopServices.AsNoTracking()
            .Where(s => s.Id == serviceId)
            .Select(s => (int?)s.DurationMinutes)
            .SingleOrDefaultAsync(cancellationToken);

        return new ShopConfiguration(profile, hasSchedule ? hours : null, closures, serviceMinutes);
    }
}
