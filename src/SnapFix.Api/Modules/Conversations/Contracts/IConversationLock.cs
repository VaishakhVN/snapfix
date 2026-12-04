namespace SnapFix.Api.Modules.Conversations.Contracts;

public interface IConversationLock
{
    /// <summary>
    /// Locks the contact, then the conversation, until the caller's transaction ends. False if this shop has no such
    /// conversation. Take it before any booking lock.
    /// </summary>
    Task<bool> TryLockAsync(Guid conversationId, CancellationToken cancellationToken);
}
