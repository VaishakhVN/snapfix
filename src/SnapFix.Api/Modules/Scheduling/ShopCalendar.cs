using Microsoft.EntityFrameworkCore;
using NodaTime;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling;

/// <summary>A shop's saved configuration cannot be scheduled with. The message has no customer data.</summary>
internal sealed class ShopConfigurationFaultException(string reason) : Exception(reason);

/// <summary>One moment's configuration and bookings, from which slots are calculated.</summary>
internal record ShopView(
    DateTimeZone Zone, WeeklyHours Hours, IReadOnlyCollection<Closure> Closures, int Capacity,
    IReadOnlyCollection<Interval> Occupied, Instant Now);

/// <summary>The same, for one service.</summary>
internal sealed record CalendarView(ShopView Shop, ServiceTerms Service) : ShopView(Shop)
{
    public IReadOnlyList<Slot> Slots(LocalDate from, LocalDate to)
    {
        try
        {
            return SlotGenerator.Generate(new SlotRequest
            {
                Zone = Zone,
                Hours = Hours,
                Closures = Closures,
                ServiceMinutes = Service.DurationMinutes,
                Capacity = Capacity,
                Occupied = Occupied,
                Now = Now,
                From = from,
                To = to,
                Policy = SlotPolicy.Default,
            });
        }
        catch (ArgumentException error)
        {
            throw new ShopConfigurationFaultException(error.Message);
        }
    }

    /// <summary>The slot with exactly this interval, or null if it is not available now.</summary>
    public Slot? Find(DateTimeOffset startsAt, DateTimeOffset endsAt)
    {
        var (start, end) = (Instant.FromDateTimeOffset(startsAt), Instant.FromDateTimeOffset(endsAt));
        var date = start.InZone(Zone).Date;
        foreach (var slot in Slots(date, date))
        {
            if (slot.Start.ToInstant() == start && slot.End.ToInstant() == end)
            {
                return slot;
            }
        }

        return null;
    }
}

/// <summary>Reads what slots are calculated from. Capacity is shared by every service of the shop.</summary>
internal sealed class ShopCalendar(AppDbContext db, IShopConfigurationReader shops, IClock clock)
{
    /// <summary>Null if the shop has no such service. Call it in a tenant read, whose snapshot is consistent.</summary>
    public async Task<CalendarView?> ReadAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        // Read once, so the whole answer is about one moment.
        var now = clock.GetCurrentInstant();
        var shop = await shops.ReadAsync(serviceId, ClosuresFrom(now), cancellationToken);
        return await ToViewAsync(shop, now, cancellationToken);
    }

    /// <summary>For no service in particular.</summary>
    public async Task<ShopView> ReadShopAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetCurrentInstant();
        return await ToShopViewAsync(
            await shops.ReadAsync(Guid.Empty, ClosuresFrom(now), cancellationToken), now, cancellationToken);
    }

    /// <summary>The same, holding the shop's booking lock until the caller's transaction ends.</summary>
    public async Task<CalendarView?> ReadForBookingAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        var shop = await shops.ReadForBookingAsync(serviceId, ClosuresFrom(clock.GetCurrentInstant()), cancellationToken);

        // After waiting for the lock, so that the notice is judged at the time of booking.
        return await ToViewAsync(shop, clock.GetCurrentInstant(), cancellationToken);
    }

    private async Task<CalendarView?> ToViewAsync(ShopConfiguration shop, Instant now, CancellationToken cancellationToken) =>
        shop.Service is { } service
            ? new CalendarView(await ToShopViewAsync(shop, now, cancellationToken), service)
            : null;

    private async Task<ShopView> ToShopViewAsync(ShopConfiguration shop, Instant now, CancellationToken cancellationToken)
    {
        if (shop is not { Profile: { } profile, Hours: { } hours })
        {
            throw new ShopConfigurationFaultException("the profile or schedule header is missing");
        }

        // Never falls back to another zone: that would invent availability.
        if (!DateTimeZoneProviders.Tzdb.Ids.Contains(profile.TimeZone))
        {
            throw new ShopConfigurationFaultException($"the time zone '{profile.TimeZone}' is unknown");
        }

        // A statement of its own, after any lock: at Read Committed it sees every booking committed before the lock.
        var from = now.ToDateTimeOffset();
        var booked = await db.Set<Appointment>().AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Confirmed && a.Time.EndsAt > from)
            .Select(a => new { a.Time.StartsAt, a.Time.EndsAt })
            .ToListAsync(cancellationToken);

        try
        {
            return new ShopView(
                DateTimeZoneProviders.Tzdb[profile.TimeZone],
                WeeklyHours.Create(hours.Select(
                    p => new OpeningPeriod((IsoDayOfWeek)p.Weekday, p.OpensMinute, p.ClosesMinute))),
                [.. shop.Closures.Select(ToClosure)],
                profile.Capacity,
                [.. booked.Select(b => new Interval(
                    Instant.FromDateTimeOffset(b.StartsAt), Instant.FromDateTimeOffset(b.EndsAt)))],
                now);
        }
        catch (ArgumentException error)
        {
            throw new ShopConfigurationFaultException(error.Message);
        }
    }

    /// <summary>Today in any zone is at most a day behind UTC, so nothing that ends earlier can matter.</summary>
    private static DateOnly ClosuresFrom(Instant now) => now.InUtc().Date.PlusDays(-1).ToDateOnly();

    private static Closure ToClosure(ClosurePeriod closure) =>
        closure is { StartMinute: { } start, EndMinute: { } end }
            ? Closure.Partial(LocalDate.FromDateOnly(closure.FirstDate), start, end)
            : Closure.AllDay(LocalDate.FromDateOnly(closure.FirstDate), LocalDate.FromDateOnly(closure.LastDate));
}
