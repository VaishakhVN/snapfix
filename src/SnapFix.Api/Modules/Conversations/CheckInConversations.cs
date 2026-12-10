using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

/// <summary>The conversation reads that check-in uses (ADR 0024).</summary>
internal sealed class CheckInConversations(AppDbContext db) : ICheckInConversations
{
    public Task<Guid?> ReadCustomerIdAsync(Guid conversationId, CancellationToken cancellationToken) =>
        db.Set<Conversation>().AsNoTracking()
            .Where(c => c.Id == conversationId)
            .Join(
                db.Set<CustomerContact>().AsNoTracking(),
                c => c.ContactId,
                k => k.Id,
                (c, k) => (Guid?)k.CustomerId)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<PhotoFacts>> ReadPhotosAsync(Guid conversationId, CancellationToken cancellationToken) =>
        await db.Set<MessagePhoto>().AsNoTracking()
            .Join(
                db.Set<Message>().AsNoTracking().Where(m => m.ConversationId == conversationId),
                p => p.MessageId,
                m => m.Id,
                (p, m) => new { p.Id, p.Width, p.Height, p.Position, m.Sequence })
            .OrderBy(x => x.Sequence).ThenBy(x => x.Position)
            .Select(x => new PhotoFacts(x.Id, x.Width, x.Height))
            .ToListAsync(cancellationToken);
}
