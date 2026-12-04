using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

internal enum SaveReplyOutcome
{
    Saved,

    /// <summary>The same reply was saved before.</summary>
    Repeated,

    UnknownConversation,

    /// <summary>The client's ID belongs to another reply of this shop.</summary>
    IdReused,

    OptedOut,
}

/// <summary>
/// Saves a reply and its delivery job, and lets staff handle the conversation, in the caller's transaction. Locks: contact, then conversation. The caller must
/// roll back unless it was saved.
/// </summary>
internal sealed class SaveReply(
    AppDbContext db, ITenantContext tenant, ContactConsent consent, JobEnqueuer jobs, TimeProvider time)
{
    public async Task<(SaveReplyOutcome Outcome, Guid? MessageId)> HandleAsync(
        Guid conversationId, Guid clientMessageId, string text, Guid senderId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var contact = await (
            from conversation in db.Set<Conversation>()
            join c in db.Set<CustomerContact>() on conversation.ContactId equals c.Id
            where conversation.Id == conversationId
            select new { c.Id, c.Channel }).SingleOrDefaultAsync(cancellationToken);
        if (contact is null)
        {
            return (SaveReplyOutcome.UnknownConversation, null);
        }

        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM customer_contacts WHERE tenant_id = {tenantId} AND id = {contact.Id} FOR UPDATE", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM conversations WHERE tenant_id = {tenantId} AND id = {conversationId} FOR UPDATE", cancellationToken);

        // Before the opt-out: repeating a reply that was saved is not a new one.
        if (await FindAsync(conversationId, clientMessageId, text, cancellationToken) is { } existing)
        {
            return existing;
        }

        if (await consent.IsOptedOutAsync(contact.Id, cancellationToken))
        {
            return (SaveReplyOutcome.OptedOut, null);
        }

        var id = Guid.CreateVersion7();
        var channel = contact.Channel.ToString();
        var now = time.GetUtcNow();
        var inserted = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messages
              (id, tenant_id, conversation_id, channel, direction, origin, client_message_id, sender_user_id, status, text, received_at)
            VALUES ({id}, {tenantId}, {conversationId}, {channel}, 'Outbound', 'Staff', {clientMessageId}, {senderId}, 'Queued', {text}, {now})
            ON CONFLICT (tenant_id, client_message_id) DO NOTHING
            """,
            cancellationToken);
        if (inserted == 0)
        {
            // Another conversation's request used the ID meanwhile, and has committed.
            return await FindAsync(conversationId, clientMessageId, text, cancellationToken)
                ?? throw new InvalidOperationException("The reply conflicted with one that does not exist.");
        }

        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE conversations
            SET last_activity_at = GREATEST(last_activity_at, {now}),
                handled_by = 'Staff', handling_reason = 'StaffReply', needs_attention = false,
                hazard_needs_attention = false
            WHERE tenant_id = {tenantId} AND id = {conversationId}
            """,
            cancellationToken);
        await jobs.EnqueueAsync(DeliverReply.Kind, id, orderingKey: conversationId, TimeSpan.Zero, cancellationToken);
        return (SaveReplyOutcome.Saved, id);
    }

    private async Task<(SaveReplyOutcome, Guid?)?> FindAsync(
        Guid conversationId, Guid clientMessageId, string text, CancellationToken cancellationToken)
    {
        var existing = await db.Set<Message>().AsNoTracking()
            .Where(m => m.ClientMessageId == clientMessageId)
            .Select(m => new { m.Id, m.ConversationId, m.Text })
            .SingleOrDefaultAsync(cancellationToken);
        return existing is null ? null
            : existing.ConversationId == conversationId && existing.Text == text ? (SaveReplyOutcome.Repeated, existing.Id)
            : (SaveReplyOutcome.IdReused, null);
    }
}
