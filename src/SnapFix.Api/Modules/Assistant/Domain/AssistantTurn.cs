using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Assistant.Domain;

public enum TurnOutcome
{
    Replied,

    /// <summary>Staff were called, or only asked for attention. The customer was told, unless that was not allowed.</summary>
    HandedOff,

    /// <summary>It no longer applied, so it wrote nothing.</summary>
    Discarded,
}

/// <summary>
/// The one answer, at most, to one customer message. It is bound to the state in which the message was stored: later it
/// cannot come back to life because that state was left and entered again.
/// </summary>
public sealed class AssistantTurn : ITenantOwned
{
    /// <summary>Logical turns that may call a model in one handling period of a conversation.</summary>
    public const int MaxPerPeriod = 20;

    /// <summary>Model calls in one attempt.</summary>
    public const int MaxRounds = 8;

    private AssistantTurn()
    {
    }

    public AssistantTurn(
        Guid tenantId, Guid conversationId, Guid messageId, int handlingPeriod, long consentSequence, int settingsVersion,
        DateTimeOffset createdAt)
    {
        TenantId = tenantId;
        ConversationId = conversationId;
        MessageId = messageId;
        HandlingPeriod = handlingPeriod;
        ConsentSequence = consentSequence;
        SettingsVersion = settingsVersion;
        CreatedAt = createdAt;
    }

    public Guid TenantId { get; private set; }

    /// <summary>The customer message it answers, and its identity.</summary>
    public Guid MessageId { get; private set; }

    public Guid ConversationId { get; private set; }

    /// <summary>Order within the conversation.</summary>
    public long Sequence { get; private set; }

    public int HandlingPeriod { get; private set; }

    public long ConsentSequence { get; private set; }

    public int SettingsVersion { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Before the first model call. Set once, so that retries count once.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    public TurnOutcome? Outcome { get; private set; }

    public HandoffReason? HandoffReason { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    public void Start(DateTimeOffset at) => StartedAt ??= at;

    public void End(TurnOutcome outcome, HandoffReason? reason, DateTimeOffset at) =>
        (Outcome, HandoffReason, EndedAt) = (outcome, reason, at);
}

/// <summary>A shop's switch. A shop without a row has it off.</summary>
public sealed class AssistantSettings : ITenantOwned
{
    private AssistantSettings()
    {
    }

    public Guid TenantId { get; private set; }

    public bool Enabled { get; private set; }

    /// <summary>Increases whenever the switch actually changes.</summary>
    public int Version { get; private set; }
}
