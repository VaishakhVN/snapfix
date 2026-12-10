using System.Text.RegularExpressions;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Conversations.Contracts;

using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>
/// Adds a turn with each customer message while the shop's switch is on. Also while staff handle the conversation,
/// because a hazard must still reach their attention. Registered only if there is a model.
/// <para>
/// A hazard is dealt with here, in the transaction that stores the message (ADR 0007): staff are flagged at once, even
/// while an older turn waits for a model or a retry, and the approved warning, if it may be sent, joins the ordered
/// outbox. Such a message gets no turn job. Anything else gets one.
/// </para>
/// </summary>
internal sealed class TurnTrigger(
    AppDbContext db,
    ITenantContext tenant,
    ITurnConversations conversations,
    TurnEndings endings,
    IShopStatus shops,
    IHazardCheck hazards,
    JobEnqueuer jobs,
    TimeProvider time,
    ILogger<TurnTrigger> logger) : IInboundMessageListener
{
    public async Task OnStoredAsync(Guid conversationId, Guid messageId, string text, CancellationToken cancellationToken)
    {
        if (await endings.ReadSettingsAsync(cancellationToken) is not { Enabled: true } settings)
        {
            return;
        }

        var state = await conversations.ReadStateAsync(conversationId, cancellationToken);
        var turn = new AssistantTurn(
            tenant.TenantId, conversationId, messageId, state.HandlingPeriod, state.ConsentSequence, settings.Version,
            time.GetUtcNow());
        db.Add(turn);
        await db.SaveChangesAsync(cancellationToken);

        if (Classify(messageId, text) is { } hazard)
        {
            // The caller holds the contact and the conversation, in that order.
            await endings.EndWithHazardAsync(turn, hazard, cancellationToken);
            return;
        }

        // A shop deactivated since ingestion checked it (ADR 0021). After the switch is held and the hazard checked, so that
        // the turn is either seen by the deactivation, as stale, or sees it.
        if (!await shops.IsActiveAsync(tenant.TenantId, cancellationToken))
        {
            await endings.EndAsync(turn, TurnOutcome.Discarded, null, cancellationToken);
            return;
        }

        // Not the conversation, whose key orders deliveries: a stuck delivery must not hold back a turn.
        await jobs.EnqueueAsync(TurnRunner.Kind, messageId, orderingKey: state.ContactId, TimeSpan.Zero, cancellationToken);
    }

    /// <summary>
    /// The hazard in the text, or null. A detector that runs out of time must not lose the message: the turn's job
    /// checks again, before any model, and calls staff if that runs out of time too.
    /// </summary>
    private Handoff? Classify(Guid messageId, string text)
    {
        try
        {
            return hazards.BeforeModel(text);
        }
        catch (RegexMatchTimeoutException)
        {
            // Never the text: it is the customer's.
            logger.LogWarning("Message {MessageId} could not be checked for hazards at ingestion; its turn will check it", messageId);
            return null;
        }
    }
}
