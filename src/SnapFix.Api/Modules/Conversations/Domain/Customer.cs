using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;

namespace SnapFix.Api.Modules.Conversations.Domain;

/// <remarks>The entities here map tables. <see cref="IngestInboundMessage"/> inserts in SQL, to settle races.</remarks>
public sealed class Customer : ITenantOwned
{
    private Customer()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>How a customer writes to the shop. Its row is the lock that puts a contact's messages in order.</summary>
public sealed class CustomerContact : ITenantOwned
{
    private CustomerContact()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid CustomerId { get; private set; }

    public ChannelType Channel { get; private set; }

    /// <summary>E.164; on the counter, the session's display reference (ADR 0013).</summary>
    public string Address { get; private set; } = string.Empty;
}

/// <summary>The one ongoing conversation with a contact.</summary>
public sealed class Conversation : ITenantOwned
{
    private Conversation()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ContactId { get; private set; }

    public DateTimeOffset LastActivityAt { get; private set; }

    public ConversationHandler HandledBy { get; private set; }

    /// <summary>Why staff handle it. Null while the assistant does.</summary>
    public HandlingReason? HandlingReason { get; private set; }

    /// <summary>Increases whenever staff hand it back to the assistant, so that older work can be told apart.</summary>
    public int HandlingPeriod { get; private set; }

    /// <summary>The customer is waiting for staff, or a hazard was reported. A staff reply or resuming clears it.</summary>
    public bool NeedsAttention { get; private set; }

    /// <summary>When a hazard was last reported. It stays, so that staff still see it after they dealt with it.</summary>
    public DateTimeOffset? HazardReportedAt { get; private set; }

    /// <summary>A hazard is among what needs attention. Cleared with it.</summary>
    public bool HazardNeedsAttention { get; private set; }
}

/// <summary>Who answers. The assistant answers nothing while its shop's switch is off (ADR 0006).</summary>
public enum ConversationHandler
{
    Assistant,
    Staff,
}

/// <summary>Who an outbound message is from.</summary>
public enum MessageOrigin
{
    Staff,
    Assistant,

    /// <summary>Written by the server when staff confirm an appointment.</summary>
    Confirmation,
}

public enum MessageDirection
{
    Inbound,
    Outbound,
}

/// <summary>What became of a reply.</summary>
public enum DeliveryStatus
{
    Queued,
    Sent,

    /// <summary>Every attempt failed. It can only be written again.</summary>
    Failed,

    /// <summary>The customer opted out before it was handed over.</summary>
    Blocked,

    /// <summary>Its appointment was cancelled before it was handed over.</summary>
    Cancelled,
}

/// <summary>A customer's message, or the shop's. The database checks which values each has.</summary>
public sealed class Message : ITenantOwned
{
    private Message()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ConversationId { get; private set; }

    /// <summary>Order within the conversation.</summary>
    public long Sequence { get; private set; }

    public ChannelType Channel { get; private set; }

    public MessageDirection Direction { get; private set; }

    /// <summary>Inbound only.</summary>
    public string? ProviderMessageId { get; private set; }

    /// <summary>Outbound only.</summary>
    public MessageOrigin? Origin { get; private set; }

    /// <summary>The appointment that a confirmation is about. Unique, so an appointment has at most one.</summary>
    public Guid? AppointmentId { get; private set; }

    /// <summary>Outbound only. Set before the first hand-over is tried: from then on the customer may have it.</summary>
    public DateTimeOffset? DeliveryAttemptedAt { get; private set; }

    /// <summary>Outbound only. Once set, no further hand-over is tried. It says nothing about earlier ones.</summary>
    public DateTimeOffset? WithdrawnAt { get; private set; }

    /// <summary>Staff replies only. The client's ID for a reply, so that it can be sent again safely. Unique per shop.</summary>
    public Guid? ClientMessageId { get; private set; }

    /// <summary>Who wrote a staff reply, or confirmed the appointment. Null for the assistant.</summary>
    public Guid? SenderUserId { get; private set; }

    /// <summary>Outbound only.</summary>
    public DeliveryStatus? Status { get; private set; }

    /// <summary>As sent. Null if there are only photos.</summary>
    public string? Text { get; private set; }

    /// <summary>When the customer's message arrived, or the reply was saved.</summary>
    public DateTimeOffset ReceivedAt { get; private set; }
}
