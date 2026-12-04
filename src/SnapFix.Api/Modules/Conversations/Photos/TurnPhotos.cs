using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Photos;

/// <summary>
/// A turn's photos (ADR 0010). Storage has no row-level security, so a blob is read only after its row was found, under the
/// tenant's row-level security, with its message and conversation. Neither a blob's name nor a link ever leaves this class.
/// </summary>
internal sealed class TurnPhotos(
    AppDbContext db, TenantUnitOfWork unitOfWork, ITenantContext tenant, BlobStore blobs, ModelImagePreparer preparer) : ITurnPhotos
{
    public async Task<IReadOnlyList<TurnPhoto>> SelectAsync(
        Guid conversationId, IReadOnlyCollection<Guid> messageIds, int max, CancellationToken cancellationToken)
    {
        if (messageIds.Count == 0 || max <= 0)
        {
            return [];
        }

        var ids = messageIds.ToList();
        var chosen = await Photos(conversationId)
            .Where(x => ids.Contains(x.Message.Id))
            .OrderByDescending(x => x.Message.Sequence).ThenBy(x => x.Photo.Position)
            .Select(x => new { x.Photo.Id, x.Photo.MessageId, x.Message.Sequence, x.Photo.Position })
            .Take(max)
            .ToListAsync(cancellationToken);
        return [.. chosen.OrderBy(x => x.Sequence).ThenBy(x => x.Position).Select(x => new TurnPhoto(x.Id, x.MessageId))];
    }

    public async Task<PreparedImages> PrepareAsync(
        Guid conversationId, IReadOnlyList<TurnPhoto> photos, ImageLimits limits, CancellationToken cancellationToken)
    {
        if (photos.Count == 0)
        {
            return new PreparedImages([], PreparationFailure.None);
        }

        await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
        {
            var ids = photos.Select(p => p.PhotoId).ToList();
            var found = await Photos(conversationId)
                .Where(x => ids.Contains(x.Photo.Id))
                .Select(x => new TurnPhoto(x.Photo.Id, x.Photo.MessageId))
                .ToListAsync(cancellationToken);
            if (!photos.All(found.Contains))
            {
                return new PreparedImages([], PreparationFailure.Missing);
            }
        }

        // Nothing is open from here on. One photo at a time: each stored file is dropped once its image is prepared.
        var images = new List<PreparedImage>(photos.Count);
        long total = 0;
        foreach (var photo in photos)
        {
            var stored = await blobs.DownloadAsync(
                MessagePhoto.BlobName(tenant.TenantId, photo.PhotoId), PhotoRules.MaxStoredBytes, cancellationToken);
            if (stored is null)
            {
                return new PreparedImages([], PreparationFailure.Missing);
            }

            var image = await preparer.PrepareAsync(stored, limits, cancellationToken);
            total += image?.Content.Length ?? 0;
            if (image is null || total > limits.BytesPerAttempt)
            {
                return new PreparedImages([], PreparationFailure.Unusable);
            }

            images.Add(image);
        }

        return new PreparedImages(images, PreparationFailure.None);
    }

    /// <summary>The conversation's customer photos, each with its message. Row-level security adds the shop.</summary>
    private IQueryable<PhotoOfMessage> Photos(Guid conversationId) =>
        from photo in db.Set<MessagePhoto>().AsNoTracking()
        join message in db.Set<Message>().AsNoTracking()
            on new { photo.TenantId, Id = photo.MessageId } equals new { message.TenantId, message.Id }
        where message.ConversationId == conversationId && message.Direction == MessageDirection.Inbound
        select new PhotoOfMessage { Photo = photo, Message = message };

    /// <summary>Built by member initialization, which a query can still filter and order on.</summary>
    private sealed class PhotoOfMessage
    {
        public required MessagePhoto Photo { get; init; }

        public required Message Message { get; init; }
    }
}
