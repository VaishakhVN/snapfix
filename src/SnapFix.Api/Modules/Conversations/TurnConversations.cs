using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

internal sealed class TurnConversations(AppDbContext db, ITenantContext tenant, JobEnqueuer jobs, TimeProvider time) : ITurnConversations
{
    public async Task<TurnState> ReadStateAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var conversation = await db.Set<Conversation>().AsNoTracking()
            .SingleAsync(c => c.Id == conversationId, cancellationToken);
        var consent = await db.Set<ConsentEvent>().AsNoTracking()
            .Where(e => e.ContactId == conversation.ContactId)
            .OrderByDescending(e => e.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        var hasAssistantReply = await db.Set<Message>().AnyAsync(
            m => m.ConversationId == conversationId && m.Origin == MessageOrigin.Assistant, cancellationToken);
        return new TurnState(
            conversation.ContactId,
            conversation.HandledBy == ConversationHandler.Staff,
            conversation.HandlingPeriod,
            consent?.Change == ConsentChange.OptedOut,
            consent?.Sequence ?? 0,
            hasAssistantReply);
    }

    public async Task<IReadOnlyList<TurnMessage>> ReadMessagesAsync(Guid messageId, int limit, CancellationToken cancellationToken)
    {
        var source = await db.Set<Message>().AsNoTracking()
            .Where(m => m.Id == messageId)
            .Select(m => new { m.ConversationId, m.Sequence })
            .SingleAsync(cancellationToken);
        var messages = await db.Set<Message>().AsNoTracking()
            .Where(m => m.ConversationId == source.ConversationId && m.Sequence <= source.Sequence)
            .OrderByDescending(m => m.Sequence)
            .Take(limit)
            .Select(m => new TurnMessage(
                m.Direction == MessageDirection.Inbound, m.Text, db.Set<MessagePhoto>().Count(p => p.MessageId == m.Id)))
            .ToListAsync(cancellationToken);
        messages.Reverse();
        return messages;
    }

    public async Task QueueReplyAsync(Guid conversationId, string text, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var tenantId = tenant.TenantId;
        var now = time.GetUtcNow();
        var inserted = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, origin, status, text, received_at)
            SELECT {id}, c.tenant_id, c.id, k.channel, 'Outbound', 'Assistant', 'Queued', {text}, {now}
            FROM conversations c JOIN customer_contacts k ON k.tenant_id = c.tenant_id AND k.id = c.contact_id
            WHERE c.tenant_id = {tenantId} AND c.id = {conversationId}
            """,
            cancellationToken);
        if (inserted != 1)
        {
            throw new InvalidOperationException("This shop has no such conversation.");
        }

        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE conversations SET last_activity_at = GREATEST(last_activity_at, {now})
            WHERE tenant_id = {tenantId} AND id = {conversationId}
            """,
            cancellationToken);
        await jobs.EnqueueAsync(DeliverReply.Kind, id, orderingKey: conversationId, TimeSpan.Zero, cancellationToken);
    }

    public Task HandToStaffAsync(Guid conversationId, CancellationToken cancellationToken) =>
        db.Set<Conversation>().Where(c => c.Id == conversationId).ExecuteUpdateAsync(
            s => s.SetProperty(c => c.HandledBy, ConversationHandler.Staff)
                .SetProperty(c => c.HandlingReason, HandlingReason.Handoff)
                .SetProperty(c => c.NeedsAttention, true),
            cancellationToken);

    public Task ReportHazardAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return db.Set<Conversation>().Where(c => c.Id == conversationId).ExecuteUpdateAsync(
            s => s.SetProperty(c => c.NeedsAttention, true)
                .SetProperty(c => c.HazardNeedsAttention, true)
                .SetProperty(c => c.HazardReportedAt, now),
            cancellationToken);
    }
}
