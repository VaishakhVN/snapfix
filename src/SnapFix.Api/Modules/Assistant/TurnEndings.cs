using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Conversations.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>
/// How a turn ends, shared by the turn's job and by the ingestion of a hazard (ADR 0007). The caller holds the locks:
/// contact, then conversation.
/// </summary>
internal sealed class TurnEndings(AppDbContext db, ITenantContext tenant, ITurnConversations conversations, TimeProvider time)
{
    /// <summary>
    /// A newer message does not stop a hazard. Anything else that would stop a reply stops the text, but staff still see it,
    /// once, unless the shop's switch is off. Who handles the conversation changes only in the period of the message: staff
    /// who handle it, or handed it back since, keep their decision.
    /// </summary>
    public async Task EndWithHazardAsync(AssistantTurn turn, Handoff hazard, CancellationToken cancellationToken)
    {
        if (turn.EndedAt is not null)
        {
            return; // recorded before, and perhaps acknowledged since
        }

        if (await ReadSettingsAsync(cancellationToken) is not { Enabled: true } settings)
        {
            await EndAsync(turn, TurnOutcome.Discarded, null, cancellationToken);
            return;
        }

        if (await IsInItsStateAsync(turn, settings, cancellationToken))
        {
            await conversations.ReportHazardAsync(turn.ConversationId, cancellationToken);
            await HandOffAsync(turn, hazard, cancellationToken);
            return;
        }

        var state = await conversations.ReadStateAsync(turn.ConversationId, cancellationToken);
        await conversations.ReportHazardAsync(turn.ConversationId, cancellationToken);
        if (!state.IsHandledByStaff && state.HandlingPeriod == turn.HandlingPeriod)
        {
            await conversations.HandToStaffAsync(turn.ConversationId, cancellationToken);
        }

        await EndAsync(turn, TurnOutcome.HandedOff, hazard.Reason, cancellationToken);
    }

    /// <summary>Queues the handoff's approved text through the ordered outbox, then hands the conversation to staff.</summary>
    public async Task HandOffAsync(AssistantTurn turn, Handoff handoff, CancellationToken cancellationToken)
    {
        await conversations.QueueReplyAsync(turn.ConversationId, handoff.Text, cancellationToken);
        await conversations.HandToStaffAsync(turn.ConversationId, cancellationToken);
        await EndAsync(turn, TurnOutcome.HandedOff, handoff.Reason, cancellationToken);
    }

    public async Task EndAsync(AssistantTurn turn, TurnOutcome outcome, HandoffReason? reason, CancellationToken cancellationToken)
    {
        turn.End(outcome, reason, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The same handling period, consent and switch as when the message was stored, not just equal ones again.</summary>
    public async Task<bool> IsInItsStateAsync(AssistantTurn turn, AssistantSettings settings, CancellationToken cancellationToken)
    {
        var state = await conversations.ReadStateAsync(turn.ConversationId, cancellationToken);
        return settings.Version == turn.SettingsVersion
            && !state.IsHandledByStaff && state.HandlingPeriod == turn.HandlingPeriod
            && !state.IsOptedOut && state.ConsentSequence == turn.ConsentSequence;
    }

    /// <summary>
    /// The switch, held until the transaction ends: deactivating a shop changes its version (ADR 0021), and waits for a
    /// turn that read it, so that a reply the turn queues is withdrawn with the others. Read after the lock, so it is fresh.
    /// </summary>
    public async Task<AssistantSettings?> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM assistant_settings WHERE tenant_id = {tenant.TenantId} FOR SHARE", cancellationToken);
        return await db.Set<AssistantSettings>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);
    }
}
