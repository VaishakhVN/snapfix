using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

internal sealed class BookingConversations(
    AppDbContext db, ITenantContext tenant, ContactConsent consent, JobEnqueuer jobs, TimeProvider time) : IBookingConversations
{
    public async Task<bool> IsOptedOutAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var contactId = await db.Set<Conversation>()
            .Where(c => c.Id == conversationId)
            .Select(c => c.ContactId)
            .SingleAsync(cancellationToken);
        return await consent.IsOptedOutAsync(contactId, cancellationToken);
    }

    public async Task QueueConfirmationAsync(
        Guid conversationId, Guid appointmentId, Guid staffUserId, string text, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var tenantId = tenant.TenantId;
        var now = time.GetUtcNow();

        // A second confirmation of the appointment would violate its unique key and roll the booking back.
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messages
              (id, tenant_id, conversation_id, channel, direction, origin, appointment_id, sender_user_id, status, text, received_at)
            SELECT {id}, c.tenant_id, c.id, k.channel, 'Outbound', 'Confirmation', {appointmentId}, {staffUserId}, 'Queued', {text}, {now}
            FROM conversations c JOIN customer_contacts k ON k.tenant_id = c.tenant_id AND k.id = c.contact_id
            WHERE c.tenant_id = {tenantId} AND c.id = {conversationId}
            """,
            cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE conversations SET last_activity_at = GREATEST(last_activity_at, {now})
            WHERE tenant_id = {tenantId} AND id = {conversationId}
            """,
            cancellationToken);
        await jobs.EnqueueAsync(DeliverReply.Kind, id, orderingKey: conversationId, TimeSpan.Zero, cancellationToken);
    }

    public async Task WithdrawConfirmationAsync(Guid appointmentId, CancellationToken cancellationToken)
    {
        // The delivery handler updates the same row before it hands anything over.
        var now = time.GetUtcNow();
        await db.Set<Message>()
            .Where(m => m.AppointmentId == appointmentId && m.Status == DeliveryStatus.Queued && m.WithdrawnAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.WithdrawnAt, now), cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, ConfirmationDelivery>> ReadConfirmationsAsync(
        IReadOnlyCollection<Guid> appointmentIds, CancellationToken cancellationToken)
    {
        var messages = await db.Set<Message>().AsNoTracking()
            .Where(m => m.AppointmentId != null && appointmentIds.Contains(m.AppointmentId.Value))
            .Select(m => new { m.AppointmentId, m.Status, m.DeliveryAttemptedAt, m.WithdrawnAt })
            .ToListAsync(cancellationToken);
        return messages.ToDictionary(m => m.AppointmentId!.Value, m => m.Status switch
        {
            DeliveryStatus.Sent => ConfirmationDelivery.Sent,
            DeliveryStatus.Queued when m.DeliveryAttemptedAt is not null => ConfirmationDelivery.MayBeDelivered,
            DeliveryStatus.Queued when m.WithdrawnAt is null => ConfirmationDelivery.Queued,
            _ => ConfirmationDelivery.NotSent,
        });
    }

    public Task HandToStaffAsync(Guid conversationId, HandlingReason reason, CancellationToken cancellationToken) =>
        db.Set<Conversation>().Where(c => c.Id == conversationId).ExecuteUpdateAsync(
            s => s.SetProperty(c => c.HandledBy, ConversationHandler.Staff)
                .SetProperty(c => c.HandlingReason, reason)
                .SetProperty(c => c.NeedsAttention, true),
            cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, BookingContact>> ReadContactsAsync(
        IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken) =>
        await (
            from conversation in db.Set<Conversation>()
            join contact in db.Set<CustomerContact>() on conversation.ContactId equals contact.Id
            where conversationIds.Contains(conversation.Id)
            select new
            {
                conversation.Id,
                contact.Address,
                Consent = db.Set<ConsentEvent>().Where(e => e.ContactId == contact.Id)
                    .OrderByDescending(e => e.Sequence).Select(e => (ConsentChange?)e.Change).FirstOrDefault(),
            }).ToDictionaryAsync(
                c => c.Id, c => new BookingContact(c.Address, c.Consent == ConsentChange.OptedOut), cancellationToken);
}
