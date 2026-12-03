using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

/// <summary>
/// The only code that reads <c>channel_endpoints</c>: by exact address, or a known shop's own. After the cookie claim and the
/// job row, this is the third trusted source of a tenant.
/// </summary>
internal sealed class ChannelEndpointDirectory(AppDbContext db)
{
    public Task<Guid?> FindTenantAsync(ChannelType channel, string address, CancellationToken cancellationToken) =>
        db.Set<ChannelEndpoint>().AsNoTracking()
            .Where(e => e.Channel == channel && e.Address == address)
            .Select(e => (Guid?)e.TenantId)
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Addresses of a shop that is already known. The table has no row-level security.</summary>
    public Task<List<string>> ListAsync(Guid tenantId, ChannelType channel, CancellationToken cancellationToken) =>
        db.Set<ChannelEndpoint>().AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.Channel == channel)
            .OrderBy(e => e.Address)
            .Select(e => e.Address)
            .ToListAsync(cancellationToken);
}
