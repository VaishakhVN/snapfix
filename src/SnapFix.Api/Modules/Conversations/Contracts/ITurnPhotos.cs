namespace SnapFix.Api.Modules.Conversations.Contracts;

/// <summary>A photo chosen for a turn, and the message it must belong to. Server-side only: no ID ever reaches a model.</summary>
public sealed record TurnPhoto(Guid PhotoId, Guid MessageId);

/// <summary>What a prepared image may be at most (ADR 0010).</summary>
/// <param name="LongEdge">Pixels on its longer side.</param>
/// <param name="Pixels">Width times height.</param>
/// <param name="BytesPerImage">Encoded.</param>
/// <param name="BytesPerAttempt">All of an attempt's images together, encoded.</param>
public sealed record ImageLimits(int LongEdge, long Pixels, int BytesPerImage, int BytesPerAttempt);

/// <summary>A photo made ready for a model: smaller, re-encoded as JPEG, and nothing else.</summary>
public sealed record PreparedImage(byte[] Content, string MediaType, int Width, int Height)
{
    /// <summary>Leaves out the content.</summary>
    public override string ToString() => $"{nameof(PreparedImage)} {Width}x{Height}";
}

public enum PreparationFailure
{
    None,

    /// <summary>A photo's row or file is gone, or it no longer belongs to its message and conversation.</summary>
    Missing,

    /// <summary>A photo could not be decoded, or does not fit the limits once prepared.</summary>
    Unusable,
}

/// <summary>Every selected photo, prepared in order, or none at all.</summary>
public sealed record PreparedImages(IReadOnlyList<PreparedImage> Images, PreparationFailure Failure);

/// <summary>A turn's photos (ADR 0010). The shop is the caller's tenant; storage is read only on this side.</summary>
public interface ITurnPhotos
{
    /// <summary>
    /// In the caller's transaction: at most <paramref name="max"/> photos of these customer messages of the conversation. If
    /// more qualify, the newest messages win, and within a message the first photos. Returned oldest first.
    /// </summary>
    Task<IReadOnlyList<TurnPhoto>> SelectAsync(
        Guid conversationId, IReadOnlyCollection<Guid> messageIds, int max, CancellationToken cancellationToken);

    /// <summary>
    /// With no transaction open. Checks, in a short read-only transaction of its own, that each photo still belongs to its
    /// message and conversation, then reads and prepares them one at a time, with nothing open. All or none.
    /// </summary>
    Task<PreparedImages> PrepareAsync(
        Guid conversationId, IReadOnlyList<TurnPhoto> photos, ImageLimits limits, CancellationToken cancellationToken);
}
