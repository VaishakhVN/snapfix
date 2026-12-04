namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>
/// Reads the current tenant's saved configuration for other modules. Call it inside a tenant GET, whose
/// single snapshot makes the parts consistent with each other.
/// </summary>
public interface IShopConfigurationReader
{
    /// <param name="serviceId">The service whose duration is wanted.</param>
    /// <param name="closuresFrom">Closures that end before this date are left out.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<ShopConfiguration> ReadAsync(Guid serviceId, DateOnly closuresFrom, CancellationToken cancellationToken);

    /// <summary>
    /// The same, after taking the shop's booking lock and stopping every edit of what it reads until the caller's
    /// transaction ends. Locks: schedule header, profile, service. Needs a Read Committed transaction, in which each
    /// later statement sees what the previous holder committed (ADR 0006).
    /// </summary>
    Task<ShopConfiguration> ReadForBookingAsync(Guid serviceId, DateOnly closuresFrom, CancellationToken cancellationToken);

    /// <summary>The current terms of those of these services that exist and are not archived.</summary>
    Task<IReadOnlyDictionary<Guid, ServiceTerms>> ReadServicesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The shop's IANA time zone. Null when the profile is missing, which is a data fault.</summary>
    Task<string?> ReadTimeZoneAsync(CancellationToken cancellationToken);

    /// <summary>The terms of every service that is not archived.</summary>
    Task<IReadOnlyDictionary<Guid, ServiceTerms>> ListServicesAsync(CancellationToken cancellationToken);
}

/// <summary>A shop's saved configuration, exactly as stored. Null means the part does not exist.</summary>
/// <param name="Profile">Null when the profile is missing, which is a data fault.</param>
/// <param name="Hours">Null when the schedule header is missing, which is a data fault; empty when closed all week.</param>
/// <param name="Closures">Independent records; their union is closed.</param>
/// <param name="Service">Null when this shop has no such service, or archived it.</param>
public sealed record ShopConfiguration(
    ShopRegion? Profile,
    IReadOnlyList<WeeklyPeriod>? Hours,
    IReadOnlyList<ClosurePeriod> Closures,
    ServiceTerms? Service);

public sealed record ShopRegion(string TimeZone, int Capacity);

/// <summary>When a closure applies. It has no reason, so the internal note cannot leave the Shops module here.</summary>
public sealed record ClosurePeriod(DateOnly FirstDate, DateOnly LastDate, int? StartMinute, int? EndMinute);
