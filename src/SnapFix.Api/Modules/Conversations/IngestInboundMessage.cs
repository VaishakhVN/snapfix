using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Conversations.Photos;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Conversations;

/// <summary>
/// The only way a customer's message enters. Idempotent by tenant, channel and provider ID. It opens its own
/// transaction, because losing to a simultaneous duplicate must undo everything. Locks: contact, then conversation.
/// </summary>
/// <remarks>
/// The shop must already be known from the sign-in and must match the endpoint. Taking it from the endpoint alone
/// needs the provider's authentication first (Milestone 8).
/// </remarks>
internal sealed class IngestInboundMessage(
    AppDbContext db,
    TenantUnitOfWork unitOfWork,
    ITenantContext tenant,
    ChannelEndpointDirectory endpoints,
    IShopLocaleReader locales,
    IShopStatus shops,
    ContactConsent consent,
    PhotoProcessor processor,
    BlobStore blobs,
    JobEnqueuer jobs,
    IEnumerable<IInboundMessageListener> listeners,
    ILogger<IngestInboundMessage> logger)
{
    public async Task<IngestResult> HandleAsync(InboundMessage message, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        if (db.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException("Ingestion needs its own transaction, so that it can roll all of it back.");
        }

        var errors = InboundMessageRules.Validate(
            message.Channel, message.ProviderMessageId, message.From, message.Text, message.Photos.Count,
            message.ReceivedAt);
        if (errors.Count > 0)
        {
            return new IngestResult(IngestOutcome.Invalid, Errors: errors);
        }

        if (!InboundMessageRules.IsStorable(message.To)
            || await endpoints.FindTenantAsync(message.Channel, message.To, cancellationToken) != tenantId)
        {
            return new IngestResult(IngestOutcome.UnknownEndpoint);
        }

        // An inactive shop keeps nothing but an opt-out, so that it still applies if the shop is reactivated (ADR 0021).
        // A deactivation after this check is caught later: an inactive shop's turns call no model and its replies are
        // withdrawn before any hand-over.
        if (!await shops.IsActiveAsync(tenantId, cancellationToken))
        {
            if (OptOutKeywords.Parse(message.Text) is null)
            {
                return new IngestResult(IngestOutcome.ShopInactive);
            }

            message = message with { Photos = [] };
        }

        var photos = new List<StoredPhoto>();
        if (message.Photos.Count > 0)
        {
            // Before any work that a repeated message would only waste.
            await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
            {
                if (await FindDuplicateAsync(message, cancellationToken) is { } duplicate)
                {
                    return duplicate;
                }
            }

            // No transaction is open while photos are decoded or uploaded.
            if (await PreparePhotosAsync(tenantId, message.Photos, photos, cancellationToken) is { } failure)
            {
                return failure;
            }
        }

        await using (var transaction = await unitOfWork.BeginAsync(cancellationToken))
        {
            if (await FindDuplicateAsync(message, cancellationToken) is { } duplicate)
            {
                return duplicate;
            }

            if (await TryStoreAsync(tenantId, message, cancellationToken) is { } messageId)
            {
                if (!await TryAddPhotosAsync(tenantId, messageId, photos, cancellationToken))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return new IngestResult(IngestOutcome.StorageUnavailable);
                }

                await NotifyAsync(messageId, message.Text, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new IngestResult(IngestOutcome.Stored, messageId);
            }

            await transaction.RollbackAsync(cancellationToken);
        }

        // The insert waited for the winner to commit, so a new transaction can see it.
        await using (await unitOfWork.BeginAsync(cancellationToken))
        {
            return await FindDuplicateAsync(message, cancellationToken)
                ?? throw new InvalidOperationException("The message conflicted with one that does not exist.");
        }
    }

    /// <summary>
    /// Cleans every photo, commits a cleanup job for each, then uploads them. Files are deleted only by those jobs,
    /// so a request that fails or loses to a duplicate cannot touch another's files. Null on success.
    /// </summary>
    private async Task<IngestResult?> PreparePhotosAsync(
        Guid tenantId, IReadOnlyList<byte[]> inputs, List<StoredPhoto> photos, CancellationToken cancellationToken)
    {
        foreach (var input in inputs)
        {
            var result = await processor.ProcessAsync(input, cancellationToken);
            if (result.Photo is null)
            {
                return new IngestResult(IngestOutcome.Invalid, Errors: new Dictionary<string, string[]>
                {
                    [$"photos[{photos.Count}]"] = [result.Error.Describe()],
                });
            }

            photos.Add(new StoredPhoto(Guid.NewGuid(), result.Photo));
        }

        await using (var transaction = await unitOfWork.BeginAsync(cancellationToken))
        {
            foreach (var photo in photos)
            {
                photo.CleanupJobId = await jobs.EnqueueAsync(
                    DeleteUnreferencedPhoto.Kind, photo.Id, orderingKey: null, DeleteUnreferencedPhoto.Delay, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        try
        {
            foreach (var photo in photos)
            {
                await blobs.UploadAsync(
                    MessagePhoto.BlobName(tenantId, photo.Id), photo.Photo.Content, photo.Photo.ContentType, cancellationToken);
            }

            return null;
        }
        catch (StorageException exception)
        {
            logger.LogError(exception, "Photos of an inbound message could not be stored");
            return new IngestResult(IngestOutcome.StorageUnavailable);
        }
    }

    /// <summary>False if a cleanup job has been due, so that its file may be gone. The caller must then roll back.</summary>
    private async Task<bool> TryAddPhotosAsync(
        Guid tenantId, Guid messageId, List<StoredPhoto> photos, CancellationToken cancellationToken)
    {
        if (photos.Count == 0)
        {
            return true;
        }

        if (!await jobs.TryHoldBackAsync([.. photos.Select(p => p.CleanupJobId)], cancellationToken))
        {
            logger.LogError("Storing an inbound message took so long that its photos are being cleaned up");
            return false;
        }

        for (var position = 0; position < photos.Count; position++)
        {
            var (id, photo) = (photos[position].Id, photos[position].Photo);
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO message_photos (id, tenant_id, message_id, position, content_type, width, height)
                VALUES ({id}, {tenantId}, {messageId}, {position}, {photo.ContentType}, {photo.Width}, {photo.Height})
                """,
                cancellationToken);
        }

        return true;
    }

    private async Task<IngestResult?> FindDuplicateAsync(InboundMessage message, CancellationToken cancellationToken)
    {
        var existing = await (
            from stored in db.Set<Message>()
            join conversation in db.Set<Conversation>() on stored.ConversationId equals conversation.Id
            join contact in db.Set<CustomerContact>() on conversation.ContactId equals contact.Id
            where stored.Channel == message.Channel && stored.ProviderMessageId == message.ProviderMessageId
            select new { stored.Id, IsSameContact = contact.Channel == message.Channel && contact.Address == message.From })
            .SingleOrDefaultAsync(cancellationToken);
        return existing is null
            ? null
            : new IngestResult(IngestOutcome.Duplicate, existing.IsSameContact ? existing.Id : null);
    }

    /// <summary>Null if a simultaneous duplicate won; the caller must then roll back.</summary>
    private async Task<Guid?> TryStoreAsync(Guid tenantId, InboundMessage message, CancellationToken cancellationToken)
    {
        var channel = message.Channel.ToString();
        var receivedAt = message.ReceivedAt.ToUniversalTime();
        var contactId = await LockContactAsync(tenantId, channel, message.From, cancellationToken)
            ?? await AddContactAsync(tenantId, channel, message.From, receivedAt, cancellationToken);

        var conversationIds = await db.Database.SqlQuery<Guid>(
            $"""
            INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {contactId}, {receivedAt})
            ON CONFLICT (tenant_id, contact_id) DO UPDATE
              SET last_activity_at = GREATEST(conversations.last_activity_at, excluded.last_activity_at)
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);
        var conversationId = conversationIds.Single();

        var messageId = Guid.CreateVersion7();
        var text = string.IsNullOrWhiteSpace(message.Text) ? null : message.Text;
        var inserted = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, text, received_at)
            VALUES ({messageId}, {tenantId}, {conversationId}, {channel}, 'Inbound', {message.ProviderMessageId}, {text}, {receivedAt})
            ON CONFLICT (tenant_id, channel, provider_message_id) DO NOTHING
            """,
            cancellationToken);
        if (inserted == 0)
        {
            return null;
        }

        await RecordConsentAsync(tenantId, contactId, messageId, message.Text, receivedAt, cancellationToken);
        return messageId;
    }

    /// <summary>The contact and conversation are still locked.</summary>
    private async Task NotifyAsync(Guid messageId, string text, CancellationToken cancellationToken)
    {
        if (OptOutKeywords.Parse(text) is not null)
        {
            return;
        }

        foreach (var listener in listeners)
        {
            var conversationId = await db.Set<Message>()
                .Where(m => m.Id == messageId).Select(m => m.ConversationId).SingleAsync(cancellationToken);
            await listener.OnStoredAsync(conversationId, messageId, text, cancellationToken);
        }
    }

    private async Task<Guid?> LockContactAsync(
        Guid tenantId, string channel, string address, CancellationToken cancellationToken)
    {
        var ids = await db.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM customer_contacts
            WHERE tenant_id = {tenantId} AND channel = {channel} AND address = {address}
            FOR UPDATE
            """).ToListAsync(cancellationToken);
        return ids.Count == 0 ? null : ids.Single();
    }

    private async Task<Guid> AddContactAsync(
        Guid tenantId, string channel, string address, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var customerId = Guid.CreateVersion7();
        var contactId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO customers (id, tenant_id, created_at) VALUES ({customerId}, {tenantId}, {now})", cancellationToken);
        var inserted = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
            VALUES ({contactId}, {tenantId}, {customerId}, {channel}, {address})
            ON CONFLICT (tenant_id, channel, address) DO NOTHING
            """,
            cancellationToken);
        if (inserted == 1)
        {
            return contactId;
        }

        // Another first message from this contact won, so this customer has no contact.
        await db.Database.ExecuteSqlAsync(
            $"DELETE FROM customers WHERE tenant_id = {tenantId} AND id = {customerId}", cancellationToken);
        return await LockContactAsync(tenantId, channel, address, cancellationToken)
            ?? throw new InvalidOperationException("The contact conflicted with one that does not exist.");
    }

    /// <summary>Records a change only. The contact's lock keeps the current state from changing meanwhile.</summary>
    private async Task RecordConsentAsync(
        Guid tenantId, Guid contactId, Guid messageId, string text, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (OptOutKeywords.Parse(text) is not { } change)
        {
            return;
        }

        if (change == await consent.ReadAsync(contactId, cancellationToken))
        {
            return;
        }

        var changeName = change.ToString();
        var locale = await locales.ReadAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO consent_events (id, tenant_id, contact_id, message_id, change, locale, occurred_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {contactId}, {messageId}, {changeName}, {locale}, {now})
            """,
            cancellationToken);
    }

    private sealed class StoredPhoto(Guid id, CleanPhoto photo)
    {
        public Guid Id { get; } = id;

        public CleanPhoto Photo { get; } = photo;

        public Guid CleanupJobId { get; set; }
    }
}
