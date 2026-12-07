namespace SnapFix.Api.Modules.Shops.Contracts;

/// <summary>
/// Whether a shop is active (ADR 0021). <c>tenants</c> has no row-level security, so callers pass only a trusted tenant ID:
/// the cookie's claim, a job row, or the channel directory. Read fresh every time; never cache it.
/// </summary>
public interface IShopStatus
{
    /// <summary>False for an inactive shop and for one that does not exist.</summary>
    Task<bool> IsActiveAsync(Guid tenantId, CancellationToken cancellationToken);
}
