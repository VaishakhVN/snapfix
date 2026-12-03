using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Conversations.Domain;

public enum ConsentChange
{
    OptedOut,
    OptedIn,
}

/// <summary>
/// One change of a contact's opt-out state, with the message that asked for it. The newest by
/// <see cref="Sequence"/> is the current state. With no events the contact is <b>not opted out</b>: the shop may
/// reply. That is no record of consent to anything else.
/// </summary>
/// <remarks>
/// Append-only: a database trigger refuses updates and deletes. Erasure (Milestone 8) must provide an audited way
/// around it.
/// </remarks>
public sealed class ConsentEvent : ITenantOwned
{
    private ConsentEvent()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ContactId { get; private set; }

    public Guid MessageId { get; private set; }

    public long Sequence { get; private set; }

    public ConsentChange Change { get; private set; }

    /// <summary>The shop's locale at the time.</summary>
    public string Locale { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; private set; }
}
