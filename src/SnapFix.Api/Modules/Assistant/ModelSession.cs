using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Conversations.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>The limits of one turn's attempt (ADR 0008). Not configuration: tests replace the whole object.</summary>
internal sealed record TurnLimits
{
    /// <summary>Model calls per attempt, retries included.</summary>
    public int MaxInvocations { get; init; } = 8;

    public int MaxCallsPerRound { get; init; } = 8;

    /// <summary>Messages read for the history, before the character budget.</summary>
    public int MaxMessages { get; init; } = 30;

    /// <summary>
    /// All work of an attempt from its start: preparing photos, model calls and retry delays. Below the assistant lane's 75 s
    /// handler timeout.
    /// </summary>
    public TimeSpan ModelWork { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>No call starts with less time than this before the deadline.</summary>
    public TimeSpan MinCallWindow { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Before a retry without the provider's hint.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>No model is called for a message stored longer ago than this, in any attempt.</summary>
    public TimeSpan Freshness { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The history's text, the turn's own message included. Older messages are left out whole.</summary>
    public int HistoryCharacters { get; init; } = 24_000;

    /// <summary>Of one tool's answer, in UTF-8.</summary>
    public int ToolResultBytes { get; init; } = 8 * 1024;

    /// <summary>The complete model input: history, date, every round's calls, arguments and results. Images are apart.</summary>
    public int InputCharacters { get; init; } = 64_000;

    /// <summary>Photos of the customer's current exchange sent with each call (ADR 0010).</summary>
    public int MaxImages { get; init; } = 3;

    /// <summary>
    /// Each prepared image: at most 1568 pixels on its longer side and 1.15 megapixels, at most 1 MiB as JPEG; all of an
    /// attempt's images together at most 3 MiB (ADR 0010).
    /// </summary>
    public ImageLimits Images { get; init; } = new(LongEdge: 1568, Pixels: 1_150_000, BytesPerImage: 1024 * 1024, BytesPerAttempt: 3 * 1024 * 1024);
}

/// <summary>What the session gives the turn: the model's answer, or the reason the turn ends without one.</summary>
internal abstract record SessionStep
{
    public sealed record Answered(AssistantModelOutput Output) : SessionStep;

    public sealed record Ended(HandoffReason Reason) : SessionStep;
}

/// <summary>
/// One attempt of one turn with the model (ADR 0008). It owns the transcript, which only grows: the history, then each round's
/// calls and their results. It is never stored; a retry of the job starts a new session. Nothing here logs or throws text.
/// </summary>
internal sealed class ModelSession
{
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(5);

    private readonly IAssistantModel _model;
    private readonly IInvocationLedger _ledger;
    private readonly TimeProvider _time;
    private readonly TurnLimits _limits;
    private readonly DateTimeOffset _messageStoredAt;
    private readonly DateTimeOffset _deadline;
    private readonly IReadOnlyList<AssistantMessage> _messages;
    private readonly IReadOnlyList<ModelImage> _images;
    private readonly DateOnly _shopDate;
    private readonly List<ModelRound> _rounds = [];
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);

    public ModelSession(
        IAssistantModel model,
        IInvocationLedger ledger,
        TimeProvider time,
        TurnLimits limits,
        DateTimeOffset messageStoredAt,
        IReadOnlyList<AssistantMessage> messages,
        DateOnly shopDate,
        IReadOnlyList<ModelImage>? images = null,
        DateTimeOffset? attemptStarted = null)
    {
        (_model, _ledger, _time, _limits, _messageStoredAt) = (model, ledger, time, limits, messageStoredAt);
        _deadline = (attemptStarted ?? time.GetUtcNow()) + limits.ModelWork;
        _messages = History(messages, limits.HistoryCharacters);
        _shopDate = shopDate;
        _images = images ?? [];
        if (_images.Count > limits.MaxImages || _images.Sum(i => (long)i.Content.Length) > limits.Images.BytesPerAttempt)
        {
            throw new ArgumentException("The images exceed the turn's limits.", nameof(images));
        }
    }

    /// <summary>
    /// Whether every call of this attempt includes images. Prepared once, they are sent unchanged in every round and retry,
    /// and are released with the session.
    /// </summary>
    public bool HasImages => _images.Count > 0;

    /// <summary>Model calls so far, retries included.</summary>
    public int Invocations { get; private set; }

    /// <summary>Whether a model may still be called for a message stored at that time.</summary>
    public static bool IsFresh(DateTimeOffset storedAt, DateTimeOffset now, TurnLimits limits) => now - storedAt <= limits.Freshness;

    /// <summary>
    /// The newest messages whose text fits the budget, oldest first. The turn's own message, the last, is always whole: the
    /// inbound limit (4,000 characters) is far below the budget.
    /// </summary>
    public static IReadOnlyList<AssistantMessage> History(IReadOnlyList<AssistantMessage> messages, int characters)
    {
        var kept = new List<AssistantMessage>();
        var used = 0;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            used += messages[i].Text?.Length ?? 0;
            if (used > characters && kept.Count > 0)
            {
                break;
            }

            kept.Add(messages[i]);
        }

        kept.Reverse();
        return kept;
    }

    /// <summary>What a model would receive, in characters.</summary>
    public static int Measure(AssistantModelRequest request) =>
        request.Messages.Sum(m => m.Text?.Length ?? 0)
        + "yyyy-MM-dd".Length
        + request.Rounds.Sum(r =>
            r.Calls.Sum(c => c.Id.Length + c.Name.Length + c.Arguments.Sum(a => a.Key.Length + a.Value.Length))
            + r.Results.Sum(x => x.Json.Length));

    /// <summary>
    /// Whether the round may run at all: 1 to <see cref="TurnLimits.MaxCallsPerRound"/> calls, each with an ID that is present,
    /// short enough and new in this attempt. Checked before any of its tools runs.
    /// </summary>
    public bool Accepts(IReadOnlyList<ToolCall> calls)
    {
        if (calls.Count < 1 || calls.Count > _limits.MaxCallsPerRound)
        {
            return false;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        return calls.All(c => !string.IsNullOrWhiteSpace(c.Id) && c.Id.Length <= ToolCall.MaxIdLength
            && ids.Add(c.Id) && !_ids.Contains(c.Id));
    }

    /// <summary>Adds an accepted round with exactly one result per call, by ID and in order.</summary>
    public void Record(ModelRound round)
    {
        if (round.Calls.Count != round.Results.Count
            || round.Calls.Where((c, i) => !ReferenceEquals(round.Results[i].Call, c)).Any()
            || !Accepts(round.Calls))
        {
            throw new InvalidOperationException("A round must have exactly one result for each of its accepted calls.");
        }

        _ids.UnionWith(round.Calls.Select(c => c.Id));
        _rounds.Add(round);
    }

    /// <summary>
    /// Asks the model for its next step with the whole transcript. A transient failure is retried with the very same request,
    /// so no tool runs and no result is recorded twice, while the call cap, the deadline and the message's freshness allow.
    /// Otherwise the attempt fails (it throws) and the job's own retries apply. Cancellation by <paramref name="cancellationToken"/>
    /// (shutdown, the handler's timeout) and a lost lease end the attempt with nothing written.
    /// </summary>
    public async Task<SessionStep> NextAsync(Func<CancellationToken, Task<bool>> leaseHeld, CancellationToken cancellationToken)
    {
        var request = new AssistantModelRequest(_messages, _shopDate, [.. _rounds], _images);
        if (Measure(request) > _limits.InputCharacters)
        {
            return new SessionStep.Ended(HandoffReason.Limit);
        }

        while (true)
        {
            if (Invocations >= _limits.MaxInvocations)
            {
                return new SessionStep.Ended(HandoffReason.Limit);
            }

            var now = _time.GetUtcNow();
            if (!IsFresh(_messageStoredAt, now, _limits))
            {
                return new SessionStep.Ended(HandoffReason.Expired);
            }

            var remaining = _deadline - now;
            if (remaining < _limits.MinCallWindow)
            {
                throw new AssistantModelException(ModelFailure.Transient, "The turn's deadline leaves no time for a model call.");
            }

            if (Invocations > 0 && !await leaseHeld(cancellationToken))
            {
                throw new OperationCanceledException("The job's lease was lost.");
            }

            // Every actual call, a retry too, is reserved first (ADR 0009), images included (ADR 0010). A denied one is not
            // made and costs nothing.
            if (await _ledger.ReserveAsync(Invocations + 1, _model.Bound(request), InvocationImages.Of(request), cancellationToken)
                is not { } reservation)
            {
                return new SessionStep.Ended(HandoffReason.Budget);
            }

            Invocations++;
            var started = _time.GetTimestamp();
            ModelAnswer? answer = null;
            (InvocationOutcome Outcome, ModelUsageReport? Usage, TimeSpan? RetryAfter) failure;
            using (var call = new CancellationTokenSource(Min(_limits.CallTimeout, remaining), _time))
            using (var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, call.Token))
            {
                // Only the call itself: a failure to settle must not be taken for the call's own.
                try
                {
                    answer = await _model.NextAsync(request, either.Token);
                    failure = default;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && call.IsCancellationRequested)
                {
                    failure = (InvocationOutcome.TimedOut, null, null); // this call's own timeout
                }
                catch (AssistantModelException e)
                {
                    failure = (e.Failure == ModelFailure.Transient ? InvocationOutcome.Transient : InvocationOutcome.Permanent, e.Usage, e.RetryAfter);
                }
                catch (Exception e)
                {
                    // Shutdown, the handler's timeout, or a failure nobody classified: the attempt ends. Settled if
                    // possible; otherwise recovery finds the call once its lease is over, and it stays charged in full.
                    await TrySettleAsync(
                        reservation,
                        e is OperationCanceledException ? InvocationOutcome.Cancelled : InvocationOutcome.Transient,
                        started);
                    throw;
                }
            }

            if (answer is not null)
            {
                await SettleAsync(reservation, InvocationOutcome.Answered, answer.Usage, started, answer.Output, cancellationToken);
                return new SessionStep.Answered(answer.Output);
            }

            await SettleAsync(reservation, failure.Outcome, failure.Usage, started, null, cancellationToken);
            if (failure.Outcome == InvocationOutcome.Permanent)
            {
                return new SessionStep.Ended(HandoffReason.Failed);
            }

            var retryAfter = failure.RetryAfter;
            var delay = retryAfter is { } hint && hint > TimeSpan.Zero ? hint : _limits.RetryDelay;
            // Compared with what is left, so that no hint, however large, can overflow a date.
            if (Invocations >= _limits.MaxInvocations || delay > _deadline - _time.GetUtcNow() - _limits.MinCallWindow)
            {
                throw new AssistantModelException(
                    ModelFailure.Transient, "The model call failed, and the turn's attempt leaves no room to try again.");
            }

            await Task.Delay(delay, _time, cancellationToken);
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private Task SettleAsync(
        Reservation reservation,
        InvocationOutcome outcome,
        ModelUsageReport? usage,
        long started,
        AssistantModelOutput? output,
        CancellationToken cancellationToken) =>
        _ledger.SettleAsync(
            reservation,
            new InvocationSettlement(
                outcome,
                usage,
                output switch
                {
                    AssistantModelOutput.Reply => "Reply",
                    AssistantModelOutput.CallTools => "CallTools",
                    AssistantModelOutput.HandOff => "HandOff",
                    AssistantModelOutput.Rejected => "Rejected",
                    _ => null,
                },
                output is AssistantModelOutput.CallTools { Calls: var calls } ? ModelLedger.ToolCounts(calls) : null,
                (int)Math.Min(int.MaxValue, _time.GetElapsedTime(started).TotalMilliseconds)),
            cancellationToken);

    /// <summary>When the attempt is being cancelled: a few seconds of its own, and never an error of its own.</summary>
    private async Task TrySettleAsync(Reservation reservation, InvocationOutcome outcome, long started)
    {
        try
        {
            using var timeout = new CancellationTokenSource(SettleTimeout);
            await SettleAsync(reservation, outcome, null, started, null, timeout.Token);
        }
#pragma warning disable CA1031 // The call stays charged in full, and recovery resolves it.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
