using SnapFix.Api.Infrastructure.Tenancy;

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

    /// <summary>E.164.</summary>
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
}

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

    public string ProviderMessageId { get; private set; } = string.Empty;

    /// <summary>As sent. Null if there are only photos.</summary>
    public string? Text { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }
}
