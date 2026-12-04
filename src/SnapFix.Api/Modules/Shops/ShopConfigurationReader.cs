using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Modules.Shops;

internal sealed class ShopConfigurationReader(AppDbContext db, ITenantContext tenant) : IShopConfigurationReader
{
    public Task<string?> ReadTimeZoneAsync(CancellationToken cancellationToken) =>
        db.ShopProfiles.AsNoTracking().Select(p => (string?)p.TimeZone).SingleOrDefaultAsync(cancellationToken);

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

        var service = await db.ShopServices.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == serviceId && s.ArchivedAt == null, cancellationToken);
        return new ShopConfiguration(profile, hasSchedule ? hours : null, closures, service is null ? null : ToTerms(service));
    }

    public async Task<ShopConfiguration> ReadForBookingAsync(
        Guid serviceId, DateOnly closuresFrom, CancellationToken cancellationToken)
    {
        // At Repeatable Read the snapshot would predate the lock, and a booking committed meanwhile would be missed.
        if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
        {
            throw new InvalidOperationException("Booking needs a Read Committed transaction.");
        }

        var tenantId = tenant.TenantId;

        // Excludes other bookings, hours saves (they update this row) and closure saves (they share-lock it).
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM shop_schedules WHERE tenant_id = {tenantId} FOR UPDATE", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM shop_profiles WHERE tenant_id = {tenantId} FOR SHARE", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM services WHERE tenant_id = {tenantId} AND id = {serviceId} FOR SHARE", cancellationToken);

        return await ReadAsync(serviceId, closuresFrom, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, ServiceTerms>> ReadServicesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        (await db.ShopServices.AsNoTracking()
            .Where(s => ids.Contains(s.Id) && s.ArchivedAt == null)
            .ToListAsync(cancellationToken)).ToDictionary(s => s.Id, ToTerms);

    public async Task<IReadOnlyDictionary<Guid, ServiceTerms>> ListServicesAsync(CancellationToken cancellationToken) =>
        (await db.ShopServices.AsNoTracking()
            .Where(s => s.ArchivedAt == null)
            .ToListAsync(cancellationToken)).ToDictionary(s => s.Id, ToTerms);

    private static ServiceTerms ToTerms(ShopService service) => new(
        service.Name,
        service.DurationMinutes,
        service is { PriceMin: { } min, PriceMax: { } max, PriceCurrency: { } currency }
            ? ServiceEstimate.Priced(min, max, currency)
            : ServiceEstimate.Unpriced);
}
