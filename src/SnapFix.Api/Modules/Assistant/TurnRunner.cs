using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>
/// Answers one customer message, through one model session per attempt (ADR 0008). The model runs with no transaction open
/// and its effects are only gathered. The job's completion, which holds the job's lease, checks that the turn still applies
/// and then writes everything or nothing.
/// Locks there: job, contact, conversation.
/// </summary>
internal sealed class TurnRunner(
    AppDbContext db,
    TenantUnitOfWork unitOfWork,
    ITenantContext tenant,
    IConversationLock conversationLock,
    ITurnConversations conversations,
    ITurnPhotos photos,
    IAssistantModel model,
    ModelLedger ledger,
    TurnTools tools,
    ISlotDrafts slots,
    IntakeLog intake,
    ReplyComposer composer,
    TurnEndings endings,
    IHazardCheck hazards,
    IShopConfigurationReader shops,
    IShopStatus shopStatus,
    JobLease lease,
    TurnLimits limits,
    IClock clock,
    TimeProvider time) : IJobHandler
{
    public const string Kind = "assistant.turn";

    public async Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var messageId = job.SubjectId;
        var started = time.GetUtcNow();
        Guid conversationId;
        DateTimeOffset storedAt;
        DateOnly shopDate;
        IReadOnlyList<TurnMessage> messages;
        IReadOnlyList<TurnPhoto> selected;
        await using (var transaction = await unitOfWork.BeginAsync(cancellationToken))
        {
            var turn = await LockAsync(messageId, cancellationToken);
            conversationId = turn.ConversationId;
            storedAt = turn.CreatedAt;
            messages = await conversations.ReadMessagesAsync(messageId, limits.MaxMessages, cancellationToken);

            // Before anything can discard the turn, and before any model. Ingestion has normally recorded a hazard
            // already (ADR 0007); this remains for a message it could not classify in time, and is harmless otherwise.
            if (Classify(messages[^1].Text) is { } hazard)
            {
                return ct => EndWithHazardAsync(messageId, hazard, ct);
            }

            // An inactive shop calls no model and replies nothing (ADR 0021). After the hazard check, which must come first.
            if (!await shopStatus.IsActiveAsync(job.TenantId, cancellationToken) || !await AppliesAsync(turn, cancellationToken))
            {
                return ct => DiscardAsync(messageId, ct);
            }

            // Every attempt, a retry too, checks again before any model (ADR 0008). The handoff checks the binding first.
            if (!ModelSession.IsFresh(storedAt, time.GetUtcNow(), limits))
            {
                return ct => EndWithHandoffAsync(messageId, HandoffReason.Expired, ct);
            }

            // One logical turn per message, whatever its rounds and attempts.
            if (turn.StartedAt is null && await db.Set<AssistantTurn>().CountAsync(
                t => t.ConversationId == conversationId && t.HandlingPeriod == turn.HandlingPeriod && t.StartedAt != null,
                cancellationToken) >= AssistantTurn.MaxPerPeriod)
            {
                return ct => EndWithHandoffAsync(messageId, HandoffReason.Limit, ct);
            }

            // No call to a model that cannot take one: staff answer instead (ADR 0011). Hazards were dealt with above.
            if (!model.IsAvailable)
            {
                return ct => EndWithHandoffAsync(messageId, HandoffReason.ProviderUnavailable, ct);
            }

            // A message of only photos cannot be answered without them, and nothing may claim they were seen.
            if (!model.AcceptsImages && messages[^1].Photos > 0 && string.IsNullOrWhiteSpace(messages[^1].Text))
            {
                return ct => EndWithHandoffAsync(messageId, HandoffReason.PhotosWithheld, ct);
            }

            var zone = await shops.ReadTimeZoneAsync(cancellationToken)
                ?? throw new InvalidOperationException("The shop has no profile.");
            // The clock that the slot tools use, so that "today" means the same to the model and to the times it is shown.
            shopDate = clock.GetCurrentInstant().InZone(DateTimeZoneProviders.Tzdb[zone]).Date.ToDateOnly();
            selected = model.AcceptsImages
                ? await photos.SelectAsync(
                    conversationId, await ExchangeAsync(turn, cancellationToken), limits.MaxImages, cancellationToken)
                : [];

            turn.Start(time.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();

        // With nothing open (ADR 0010). Every selected photo, or no model call at all: a turn never sees part of them.
        var prepared = await photos.PrepareAsync(conversationId, selected, limits.Images, cancellationToken);
        if (prepared.Failure != PreparationFailure.None)
        {
            return ct => EndWithHandoffAsync(messageId, HandoffReason.PhotoUnavailable, ct);
        }

        var draft = new TurnDraft();

        // The session alone holds the images, and nothing that the completion keeps refers to it: they are released when
        // the attempt ends.
        var session = new ModelSession(
            model,
            ledger.For(new InvocationContext(messageId, job.JobId, job.Attempt, lease.Token, model.Identity)),
            time,
            limits,
            storedAt,
            [.. messages.Select(m => new AssistantMessage(m.IsFromCustomer ? AssistantRole.Customer : AssistantRole.Shop, m.Text, m.Photos))],
            shopDate,
            [.. prepared.Images.Select(i => new ModelImage(i.Content, i.MediaType))],
            attemptStarted: started); // preparing the photos, and waiting for the decode slot, count against the deadline
        prepared = null;
        while (true)
        {
            switch (await session.NextAsync(lease.IsHeldAsync, cancellationToken))
            {
                case SessionStep.Ended { Reason: var reason }:
                    return ct => EndWithHandoffAsync(messageId, reason, ct);

                case SessionStep.Answered { Output: AssistantModelOutput.Reply reply }:
                    return ct => EndWithReplyAsync(messageId, reply.Value, draft, ct);

                // A hazard the check before the model could not see: the approved text, and staff alerted (ADR 0012).
                case SessionStep.Answered { Output: AssistantModelOutput.HandOff { Hazard: { } seen } }:
                    return ct => EndWithReportedHazardAsync(messageId, Handoffs.For(seen), draft, ct);

                case SessionStep.Answered { Output: AssistantModelOutput.HandOff }:
                    return ct => EndWithHandoffAsync(messageId, HandoffReason.Requested, ct, draft);

                // The whole round is judged before any of it runs. A rejected round ends the turn, and everything the turn
                // gathered is dropped with it: no later answer can build on it.
                case SessionStep.Answered { Output: AssistantModelOutput.CallTools { Calls: var calls } asked }
                    when session.Accepts(calls) && calls.All(c => TurnTools.IsValid(c, session.HasImages)):
                    var results = new List<ToolResult>(calls.Count);
                    foreach (var call in calls)
                    {
                        var json = await tools.CallAsync(conversationId, draft, call, cancellationToken);
                        if (Encoding.UTF8.GetByteCount(json) > limits.ToolResultBytes)
                        {
                            return ct => EndWithHandoffAsync(messageId, HandoffReason.Limit, ct);
                        }

                        results.Add(new ToolResult(call, json));
                    }

                    session.Record(new ModelRound(calls, results) { ProviderState = asked.ProviderState });
                    break;

                default:
                    return ct => EndWithHandoffAsync(messageId, HandoffReason.Policy, ct);
            }
        }
    }

    public async Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken)
    {
        var messageId = job.SubjectId;
        IReadOnlyList<TurnMessage> messages;
        await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
        {
            messages = await conversations.ReadMessagesAsync(messageId, 1, cancellationToken);
        }

        return Classify(messages[^1].Text) is { } hazard
            ? ct => EndWithHazardAsync(messageId, hazard, ct)
            : ct => EndWithHandoffAsync(messageId, HandoffReason.Failed, ct);
    }

    /// <summary>
    /// The hazard that the message needs, or null. A check that runs out of time here too is treated as a hazard of unknown
    /// kind: retrying would most likely time out again, and the message must reach neither a model nor an endless retry.
    /// </summary>
    private Handoff? Classify(string? text)
    {
        try
        {
            return hazards.BeforeModel(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return Handoffs.Unchecked;
        }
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
    /// As a hazard found before the model: a newer message does not stop it. What the turn noted is kept only while the turn
    /// still applies, as with any handoff; a request is dropped.
    /// </summary>
    private async Task EndWithReportedHazardAsync(
        Guid messageId, Handoff hazard, TurnDraft draft, CancellationToken cancellationToken)
    {
        var turn = await LockAsync(messageId, cancellationToken);
        if (await AppliesAsync(turn, cancellationToken))
        {
            await RecordIntakeAsync(turn.ConversationId, draft, cancellationToken);
        }

        await endings.EndWithHazardAsync(turn, hazard, cancellationToken);
    }

    private async Task EndWithHazardAsync(Guid messageId, Handoff hazard, CancellationToken cancellationToken) =>
        await endings.EndWithHazardAsync(await LockAsync(messageId, cancellationToken), hazard, cancellationToken);

    private Task HandOffAsync(AssistantTurn turn, Handoff handoff, CancellationToken cancellationToken) =>
        endings.HandOffAsync(turn, handoff, cancellationToken);

    private async Task DiscardAsync(Guid messageId, CancellationToken cancellationToken) =>
        await EndAsync(await ReadAsync(messageId, cancellationToken), TurnOutcome.Discarded, null, cancellationToken);

    private Task EndAsync(AssistantTurn turn, TurnOutcome outcome, HandoffReason? reason, CancellationToken cancellationToken) =>
        endings.EndAsync(turn, outcome, reason, cancellationToken);

    private async Task RecordIntakeAsync(Guid conversationId, TurnDraft draft, CancellationToken cancellationToken)
    {
        foreach (var (field, value) in draft.Intake)
        {
            await intake.RecordAsync(conversationId, field, value, cancellationToken);
        }
    }

    /// <summary>
    /// The customer messages whose photos the turn may see (ADR 0010): those of the turn's own handling and consent period,
    /// up to and including its own message, after the last turn that replied. A replied turn presented the photos before it,
    /// so they are not sent again; a discarded or waiting turn did not, so its photos carry over to the turn that survives.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> ExchangeAsync(AssistantTurn turn, CancellationToken cancellationToken)
    {
        var turns = db.Set<AssistantTurn>().AsNoTracking().Where(t => t.ConversationId == turn.ConversationId);
        var replied = await turns
            .Where(t => t.Sequence < turn.Sequence && t.Outcome == TurnOutcome.Replied)
            .MaxAsync(t => (long?)t.Sequence, cancellationToken) ?? 0;
        return await turns
            .Where(t => t.HandlingPeriod == turn.HandlingPeriod && t.ConsentSequence == turn.ConsentSequence
                && t.Sequence > replied && t.Sequence <= turn.Sequence)
            .Select(t => t.MessageId)
            .ToListAsync(cancellationToken);
    }

    // --- Whether it still applies ---

    private async Task<bool> AppliesAsync(AssistantTurn turn, CancellationToken cancellationToken) =>
        await ReadSettingsAsync(cancellationToken) is { Enabled: true } settings
        && await IsInItsStateAsync(turn, settings, cancellationToken)
        && !await db.Set<AssistantTurn>().AnyAsync(
            t => t.ConversationId == turn.ConversationId && t.Sequence > turn.Sequence, cancellationToken);

    private Task<bool> IsInItsStateAsync(AssistantTurn turn, AssistantSettings settings, CancellationToken cancellationToken) =>
        endings.IsInItsStateAsync(turn, settings, cancellationToken);

    private Task<AssistantSettings?> ReadSettingsAsync(CancellationToken cancellationToken) =>
        endings.ReadSettingsAsync(cancellationToken);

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
