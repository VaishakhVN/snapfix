namespace SnapFix.Api.Modules.Conversations.Contracts;

/// <summary>Why staff, not the assistant, handle a conversation.</summary>
public enum HandlingReason
{
    StaffReply,
    Handoff,
    ProposalRejected,
}

/// <summary>What is known about an appointment's confirmation message.</summary>
public enum ConfirmationDelivery
{
    /// <summary>There is none.</summary>
    None,

    /// <summary>No hand-over was tried yet.</summary>
    Queued,

    /// <summary>A hand-over was tried, and what became of it is not settled.</summary>
    MayBeDelivered,

    Sent,

    /// <summary>It was never handed over and never will be.</summary>
    NotSent,
}

/// <param name="Address">The customer's address, E.164.</param>
/// <param name="IsOptedOut">Whether the shop may not message them.</param>
public sealed record BookingContact(string Address, bool IsOptedOut)
{
    /// <summary>Leaves out the address, so that logging a contact cannot leak it.</summary>
    public override string ToString() => nameof(BookingContact);
}

/// <summary>What booking needs from conversations. Writes join the caller's transaction.</summary>
public interface IBookingConversations
{
    Task<bool> IsOptedOutAsync(Guid conversationId, CancellationToken cancellationToken);

    /// <summary>Saves the confirmation and its delivery job. The caller holds the conversation's lock.</summary>
    Task QueueConfirmationAsync(
        Guid conversationId, Guid appointmentId, Guid staffUserId, string text, CancellationToken cancellationToken);

    /// <summary>Stops every hand-over of the appointment's confirmation that has not begun.</summary>
    Task WithdrawConfirmationAsync(Guid appointmentId, CancellationToken cancellationToken);

    /// <summary>By appointment. One without a confirmation is left out.</summary>
    Task<IReadOnlyDictionary<Guid, ConfirmationDelivery>> ReadConfirmationsAsync(
        IReadOnlyCollection<Guid> appointmentIds, CancellationToken cancellationToken);

    /// <summary>Lets staff handle the conversation, which then needs attention. The caller holds its lock.</summary>
    Task HandToStaffAsync(Guid conversationId, HandlingReason reason, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, BookingContact>> ReadContactsAsync(
        IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken);
}
