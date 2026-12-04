namespace SnapFix.Api.Modules.Conversations.Contracts;

/// <summary>Told about every ordinary customer message, in the transaction that stores it.</summary>
public interface IInboundMessageListener
{
    /// <summary>
    /// The contact and the conversation are locked. Not called for STOP, START or a duplicate. Whatever it writes commits
    /// or rolls back with the message.
    /// </summary>
    Task OnStoredAsync(Guid conversationId, Guid messageId, string text, CancellationToken cancellationToken);
}

/// <param name="ContactId">The customer's contact.</param>
/// <param name="IsHandledByStaff">The assistant must not answer.</param>
/// <param name="HandlingPeriod">Increases whenever staff hand the conversation back to the assistant.</param>
/// <param name="IsOptedOut">Nothing may be sent.</param>
/// <param name="ConsentSequence">Changes with every STOP and START that had an effect.</param>
/// <param name="HasAssistantReply">The assistant wrote here before.</param>
public sealed record TurnState(
    Guid ContactId, bool IsHandledByStaff, int HandlingPeriod, bool IsOptedOut, long ConsentSequence, bool HasAssistantReply);

/// <param name="IsFromCustomer">Otherwise it is the shop's.</param>
/// <param name="Text">Null if there are only photos.</param>
/// <param name="Photos">How many.</param>
public sealed record TurnMessage(bool IsFromCustomer, string? Text, int Photos)
{
    /// <summary>Leaves out the text, so that logging a message cannot leak it.</summary>
    public override string ToString() => nameof(TurnMessage);
}

/// <summary>What an assistant's turn needs from conversations. Writes join the caller's transaction.</summary>
public interface ITurnConversations
{
    /// <summary>Conclusive only while the caller holds the conversation's lock.</summary>
    Task<TurnState> ReadStateAsync(Guid conversationId, CancellationToken cancellationToken);

    /// <summary>The message and those before it, oldest first, at most this many.</summary>
    Task<IReadOnlyList<TurnMessage>> ReadMessagesAsync(Guid messageId, int limit, CancellationToken cancellationToken);

    /// <summary>Saves the assistant's message and its delivery job. The caller holds the conversation's lock.</summary>
    Task QueueReplyAsync(Guid conversationId, string text, CancellationToken cancellationToken);

    /// <summary>Lets staff handle the conversation, which then needs attention. The caller holds its lock.</summary>
    Task HandToStaffAsync(Guid conversationId, CancellationToken cancellationToken);

    /// <summary>Makes staff see that a hazard was reported. Who handles it stays as it is. The caller holds its lock.</summary>
    Task ReportHazardAsync(Guid conversationId, CancellationToken cancellationToken);
}
