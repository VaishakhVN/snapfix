namespace SnapFix.Api.Modules.Conversations.Contracts;

/// <param name="Items">Newest activity first. A conversation can move while pages are read, so it may repeat.</param>
/// <param name="NextCursor">For the next page. Null on the last one.</param>
public sealed record ConversationPage(IReadOnlyList<ConversationSummary> Items, string? NextCursor);

/// <param name="Id">The conversation.</param>
/// <param name="ContactAddress">The customer's address, E.164.</param>
/// <param name="IsOptedOut">Whether the shop may not reply.</param>
/// <param name="LastActivityAt">When the newest message arrived or was written.</param>
/// <param name="LatestMessage">The newest message.</param>
/// <param name="Handling">Who answers the customer.</param>
public sealed record ConversationSummary(
    Guid Id, string ContactAddress, bool IsOptedOut, DateTimeOffset LastActivityAt, MessagePreview? LatestMessage,
    ConversationHandling Handling);

/// <param name="HandledBy">Assistant or Staff. The assistant answers nothing while the shop's switch is off.</param>
/// <param name="Reason">Why staff do: StaffReply, Handoff or ProposalRejected. Null for the assistant.</param>
/// <param name="NeedsAttention">The customer is waiting for staff, or a hazard is. A staff reply or resuming clears it.</param>
/// <param name="HazardReportedAt">When a hazard was last reported. Null if never. It stays after staff dealt with it.</param>
/// <param name="HazardNeedsAttention">That hazard still needs attention.</param>
public sealed record ConversationHandling(
    string HandledBy, string? Reason, bool NeedsAttention, DateTimeOffset? HazardReportedAt, bool HazardNeedsAttention);

/// <param name="Direction">Inbound or Outbound.</param>
/// <param name="Text">Its first 100 characters. Null if it has only photos.</param>
/// <param name="PhotoCount">How many photos it has.</param>
/// <param name="Status">Of a reply: Queued, Sent, Failed, Blocked or Cancelled.</param>
public sealed record MessagePreview(string Direction, string? Text, int PhotoCount, string? Status);

/// <param name="ContactAddress">The customer's address, E.164.</param>
/// <param name="IsOptedOut">Whether the shop may not reply.</param>
/// <param name="Handling">Who answers the customer.</param>
/// <param name="Items">Newest first.</param>
/// <param name="NextCursor">For the next, older page. Null on the last one.</param>
public sealed record MessagePage(
    string ContactAddress, bool IsOptedOut, ConversationHandling Handling, IReadOnlyList<MessageResponse> Items, string? NextCursor);

/// <param name="Id">The message.</param>
/// <param name="Direction">Inbound or Outbound.</param>
/// <param name="Text">Plain text. Null if it has only photos.</param>
/// <param name="At">When it arrived or was written.</param>
/// <param name="Status">Of a reply: Queued, Sent, Failed, Blocked or Cancelled.</param>
/// <param name="ClientMessageId">Of a staff reply: the ID its client chose.</param>
/// <param name="Origin">Of an outbound message: Staff, Assistant or Confirmation.</param>
/// <param name="Photos">In the order sent.</param>
public sealed record MessageResponse(
    Guid Id, string Direction, string? Text, DateTimeOffset At, string? Status, Guid? ClientMessageId, string? Origin,
    IReadOnlyList<PhotoResponse> Photos);

/// <summary>Its link comes from a separate route.</summary>
public sealed record PhotoResponse(Guid Id, int Width, int Height);

/// <param name="ClientMessageId">Chosen by the client and kept when the reply is sent again after a failure.</param>
/// <param name="Text">Up to 2,000 characters.</param>
public sealed record ReplyRequest(Guid ClientMessageId, string? Text)
{
    /// <summary>Leaves out the text, so that logging a request cannot leak it.</summary>
    public override string ToString() => $"{nameof(ReplyRequest)} {ClientMessageId}";
}

public sealed record ReplyResponse(Guid MessageId);
