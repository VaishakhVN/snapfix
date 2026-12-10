namespace SnapFix.Api.Modules.Conversations.Contracts;

/// <summary>A photo that a conversation holds. Its file is never named to a client (ADR 0022).</summary>
/// <param name="Id">The photo's ID.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
public sealed record PhotoFacts(Guid Id, int Width, int Height);

/// <summary>What a check-in links from a conversation (ADR 0024).</summary>
public interface ICheckInConversations
{
    /// <summary>The customer behind a conversation, or null if this shop has no such conversation.</summary>
    Task<Guid?> ReadCustomerIdAsync(Guid conversationId, CancellationToken cancellationToken);

    /// <summary>The conversation's photos, in the order they were sent. Call under the conversation lock.</summary>
    Task<IReadOnlyList<PhotoFacts>> ReadPhotosAsync(Guid conversationId, CancellationToken cancellationToken);
}
