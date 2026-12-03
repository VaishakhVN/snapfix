using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

/// <summary>
/// The only code that reads <c>channel_endpoints</c>, and only by exact address. After the cookie claim and the
/// job row, this is the third trusted source of a tenant.
/// </summary>
internal sealed class ChannelEndpointDirectory(AppDbContext db)
{
    public Task<Guid?> FindTenantAsync(ChannelType channel, string address, CancellationToken cancellationToken) =>
        db.Set<ChannelEndpoint>().AsNoTracking()
            .Where(e => e.Channel == channel && e.Address == address)
            .Select(e => (Guid?)e.TenantId)
            .SingleOrDefaultAsync(cancellationToken);
}
