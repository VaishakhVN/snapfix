using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

/// <summary>A contact's current opt-out state: the newest event's, and not opted out without one.</summary>
internal sealed class ContactConsent(AppDbContext db)
{
    public async Task<ConsentChange> ReadAsync(Guid contactId, CancellationToken cancellationToken) =>
        await db.Set<ConsentEvent>()
            .Where(e => e.ContactId == contactId)
            .OrderByDescending(e => e.Sequence)
            .Select(e => (ConsentChange?)e.Change)
            .FirstOrDefaultAsync(cancellationToken) ?? ConsentChange.OptedIn;

    public async Task<bool> IsOptedOutAsync(Guid contactId, CancellationToken cancellationToken) =>
        await ReadAsync(contactId, cancellationToken) == ConsentChange.OptedOut;
}
