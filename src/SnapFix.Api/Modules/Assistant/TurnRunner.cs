using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Scheduling.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>
/// Answers one customer message. The model runs with no transaction open and its effects are only gathered. The job's
/// completion, which holds the job's lease, checks that the turn still applies and then writes everything or nothing.
/// Locks there: job, contact, conversation.
/// </summary>
internal sealed class TurnRunner(
    AppDbContext db,
    TenantUnitOfWork unitOfWork,
    ITenantContext tenant,
    IConversationLock conversationLock,
    ITurnConversations conversations,
    IAssistantModel model,
    TurnTools tools,
    ISlotDrafts slots,
    IntakeLog intake,
    ReplyComposer composer,
    TimeProvider time) : IJobHandler
{
    public const string Kind = "assistant.turn";

    private const int MaxMessages = 30;
    private const int MaxCallsPerRound = 8;

    public async Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var messageId = job.SubjectId;
        Guid conversationId;
        IReadOnlyList<TurnMessage> messages;
        await using (var transaction = await unitOfWork.BeginAsync(cancellationToken))
        {
            var turn = await LockAsync(messageId, cancellationToken);
            conversationId = turn.ConversationId;
            messages = await conversations.ReadMessagesAsync(messageId, MaxMessages, cancellationToken);

            // Before anything can discard the turn, and before any model.
            if (Handoffs.BeforeModel(messages[^1].Text) is { } hazard)
            {
                return ct => EndWithHazardAsync(messageId, hazard, ct);
            }

            if (!await AppliesAsync(turn, cancellationToken))
            {
                return ct => DiscardAsync(messageId, ct);
            }

            if (turn.StartedAt is null && await db.Set<AssistantTurn>().CountAsync(
                t => t.ConversationId == conversationId && t.HandlingPeriod == turn.HandlingPeriod && t.StartedAt != null,
                cancellationToken) >= AssistantTurn.MaxPerPeriod)
            {
                return ct => EndWithHandoffAsync(messageId, HandoffReason.Limit, ct);
            }

            turn.Start(time.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();
        var draft = new TurnDraft();
        var results = new List<ToolResult>();
        var context = messages
            .Select(m => new AssistantMessage(m.IsFromCustomer ? AssistantRole.Customer : AssistantRole.Shop, m.Text, m.Photos))
            .ToList();
        for (var round = 0; round < AssistantTurn.MaxRounds; round++)
        {
            switch (await model.NextAsync(new AssistantModelRequest(context, [.. results]), cancellationToken))
            {
                case AssistantModelOutput.Reply reply:
                    return ct => EndWithReplyAsync(messageId, reply.Value, draft, ct);

                case AssistantModelOutput.CallTools { Calls: { Count: > 0 and <= MaxCallsPerRound } calls }:
                    foreach (var call in calls)
                    {
                        results.Add(new ToolResult(call, await tools.CallAsync(conversationId, draft, call, cancellationToken)));
                    }

                    break;

                case AssistantModelOutput.HandOff:
                    return ct => EndWithHandoffAsync(messageId, HandoffReason.Requested, ct, draft);

                default:
                    return ct => EndWithHandoffAsync(messageId, HandoffReason.Policy, ct);
            }
        }

        return ct => EndWithHandoffAsync(messageId, HandoffReason.Limit, ct);
    }

    public async Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken)
    {
        var messageId = job.SubjectId;
        IReadOnlyList<TurnMessage> messages;
        await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
        {
            messages = await conversations.ReadMessagesAsync(messageId, 1, cancellationToken);
        }

        return Handoffs.BeforeModel(messages[^1].Text) is { } hazard
            ? ct => EndWithHazardAsync(messageId, hazard, ct)
            : ct => EndWithHandoffAsync(messageId, HandoffReason.Failed, ct);
    }

    // --- Final writes, in the job's completion ---

    private async Task EndWithReplyAsync(Guid messageId, AssistantReply reply, TurnDraft draft, CancellationToken cancellationToken)
    {
        var turn = await LockAsync(messageId, cancellationToken);
        if (!await AppliesAsync(turn, cancellationToken))
        {
            await EndAsync(turn, TurnOutcome.Discarded, null, cancellationToken);
            return;
        }

        const string beforeEffects = "before_effects";
        var transaction = db.Database.CurrentTransaction!;
        await transaction.CreateSavepointAsync(beforeEffects, cancellationToken);
        if (await TryComposeAsync(turn, reply, draft, cancellationToken) is { } text)
        {
            await conversations.QueueReplyAsync(turn.ConversationId, text, cancellationToken);
            await EndAsync(turn, TurnOutcome.Replied, null, cancellationToken);
            return;
        }

        await transaction.RollbackToSavepointAsync(beforeEffects, cancellationToken);
        db.ChangeTracker.Clear();
        await HandOffAsync(await ReadAsync(messageId, cancellationToken), Handoffs.General(HandoffReason.Policy), cancellationToken);
    }

    /// <summary>Applies the turn's effects and renders its reply. Null if either is refused; both must then be undone.</summary>
    private async Task<string?> TryComposeAsync(
        AssistantTurn turn, AssistantReply reply, TurnDraft draft, CancellationToken cancellationToken)
    {
        // The customer is always told about a request, and exactly that one.
        if (draft.Request is { } made && !reply.References.Any(r =>
            r.Kind == ReferenceKind.PendingRequest && Guid.TryParse(r.Id, out var id) && id == made.OfferId))
        {
            return null;
        }

        await RecordIntakeAsync(turn.ConversationId, draft, cancellationToken);

        // Only what this reply presents becomes an offer that a later turn can use.
        var presented = reply.References
            .Where(r => r.Kind is ReferenceKind.Slot or ReferenceKind.PendingRequest)
            .Select(r => Guid.TryParse(r.Id, out var id) ? draft.Slots.GetValueOrDefault(id) : null)
            .OfType<OfferFacts>()
            .DistinctBy(o => o.OfferId)
            .ToList();
        await slots.OfferAsync(turn.ConversationId, presented, cancellationToken);
        if (draft.Request is { } request
            && !await slots.TryRequestAsync(turn.ConversationId, request.ServiceId, request.OfferId, cancellationToken))
        {
            return null;
        }

        var composed = await composer.ComposeAsync(turn.ConversationId, reply, cancellationToken);
        if (composed.Handoff is not null)
        {
            return null;
        }

        var state = await conversations.ReadStateAsync(turn.ConversationId, cancellationToken);
        var text = state.HasAssistantReply || reply.Template == ReplyTemplates.GreetingId
            ? composed.Text
            : $"{ReplyTemplates.Greeting}\n\n{composed.Text}";
        return text.Length <= ReplyPolicy.TextMaxLength ? text : null;
    }

    private async Task EndWithHandoffAsync(
        Guid messageId, HandoffReason reason, CancellationToken cancellationToken, TurnDraft? draft = null)
    {
        var turn = await LockAsync(messageId, cancellationToken);
        if (!await AppliesAsync(turn, cancellationToken))
        {
            await EndAsync(turn, TurnOutcome.Discarded, null, cancellationToken);
            return;
        }

        // What was noted helps staff. A request is dropped: the customer was not told about it.
        if (draft is not null)
        {
            await RecordIntakeAsync(turn.ConversationId, draft, cancellationToken);
        }

        await HandOffAsync(turn, Handoffs.General(reason), cancellationToken);
    }

    /// <summary>
    /// A newer message does not stop a hazard. Anything else that would stop a reply stops the text, but staff still see it,
    /// once, unless the shop's switch is off. Who handles the conversation changes only in the period of the message: staff
    /// who handle it, or handed it back since, keep their decision.
    /// </summary>
    private async Task EndWithHazardAsync(Guid messageId, Handoff hazard, CancellationToken cancellationToken)
    {
        var turn = await LockAsync(messageId, cancellationToken);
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

    private async Task HandOffAsync(AssistantTurn turn, Handoff handoff, CancellationToken cancellationToken)
    {
        await conversations.QueueReplyAsync(turn.ConversationId, handoff.Text, cancellationToken);
        await conversations.HandToStaffAsync(turn.ConversationId, cancellationToken);
        await EndAsync(turn, TurnOutcome.HandedOff, handoff.Reason, cancellationToken);
    }

    private async Task DiscardAsync(Guid messageId, CancellationToken cancellationToken) =>
        await EndAsync(await ReadAsync(messageId, cancellationToken), TurnOutcome.Discarded, null, cancellationToken);

    private async Task EndAsync(AssistantTurn turn, TurnOutcome outcome, HandoffReason? reason, CancellationToken cancellationToken)
    {
        turn.End(outcome, reason, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task RecordIntakeAsync(Guid conversationId, TurnDraft draft, CancellationToken cancellationToken)
    {
        foreach (var (field, value) in draft.Intake)
        {
            await intake.RecordAsync(conversationId, field, value, cancellationToken);
        }
    }

    // --- Whether it still applies ---

    private async Task<bool> AppliesAsync(AssistantTurn turn, CancellationToken cancellationToken) =>
        await ReadSettingsAsync(cancellationToken) is { Enabled: true } settings
        && await IsInItsStateAsync(turn, settings, cancellationToken)
        && !await db.Set<AssistantTurn>().AnyAsync(
            t => t.ConversationId == turn.ConversationId && t.Sequence > turn.Sequence, cancellationToken);

    /// <summary>The same handling period, consent and switch as when the message was stored, not just equal ones again.</summary>
    private async Task<bool> IsInItsStateAsync(AssistantTurn turn, AssistantSettings settings, CancellationToken cancellationToken)
    {
        var state = await conversations.ReadStateAsync(turn.ConversationId, cancellationToken);
        return settings.Version == turn.SettingsVersion
            && !state.IsHandledByStaff && state.HandlingPeriod == turn.HandlingPeriod
            && !state.IsOptedOut && state.ConsentSequence == turn.ConsentSequence;
    }

    private Task<AssistantSettings?> ReadSettingsAsync(CancellationToken cancellationToken) =>
        db.Set<AssistantSettings>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    /// <summary>Reads the turn with its conversation locked, so that messages, STOP and staff come before or after.</summary>
    private async Task<AssistantTurn> LockAsync(Guid messageId, CancellationToken cancellationToken)
    {
        var turn = await ReadAsync(messageId, cancellationToken);
        return await conversationLock.TryLockAsync(turn.ConversationId, cancellationToken)
            ? turn
            : throw new InvalidOperationException("The turn's conversation does not exist.");
    }

    private Task<AssistantTurn> ReadAsync(Guid messageId, CancellationToken cancellationToken) =>
        db.Set<AssistantTurn>().SingleAsync(t => t.TenantId == tenant.TenantId && t.MessageId == messageId, cancellationToken);
}
