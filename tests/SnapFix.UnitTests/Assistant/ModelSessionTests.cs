using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;

namespace SnapFix.UnitTests.Assistant;

/// <summary>One attempt with the model (ADR 0008), with a clock that only the test moves. Timers still run in real time.</summary>
public sealed class ModelSessionTests
{
    private static readonly DateOnly Today = new(2026, 6, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- History and size ---

    [Fact]
    public void The_turns_message_is_kept_whole_and_older_ones_are_left_out_whole()
    {
        var source = new AssistantMessage(AssistantRole.Customer, new string('s', 4000), 0);
        List<AssistantMessage> messages =
        [
            .. Enumerable.Range(0, 8).Select(i => new AssistantMessage(AssistantRole.Shop, new string((char)('a' + i), 3000), 0)),
            source,
        ];

        var history = ModelSession.History(messages, 24_000);

        Assert.Same(source, history[^1]);
        Assert.Equal(7, history.Count); // 4,000 + 6 × 3,000 = 22,000; a seventh would be 25,000
        Assert.Equal('c', history[0].Text![0]);
        Assert.All(history, m => Assert.Contains(m, messages));
    }

    [Fact]
    public void The_turns_message_is_kept_even_beyond_the_budget()
    {
        var source = new AssistantMessage(AssistantRole.Customer, new string('s', 4000), 0);

        Assert.Equal([source], ModelSession.History([new(AssistantRole.Shop, "earlier", 0), source], 10));
    }

    [Fact]
    public void The_size_counts_everything_the_model_receives()
    {
        var call = new ToolCall("id", "tool", new Dictionary<string, string> { ["key"] = "value" });
        var request = new AssistantModelRequest(
            [new(AssistantRole.Customer, "hello", 2), new(AssistantRole.Shop, null, 1)],
            Today,
            [new ModelRound([call], [new ToolResult(call, "[1,2]")])],
            [new ModelImage(new byte[100], "image/jpeg")]);

        // Images are bounded apart, by count and bytes, and the fake counts its own constant for each.
        Assert.Equal(5 + 10 + (2 + 4 + 3 + 5) + 5, ModelSession.Measure(request));
        Assert.Equal(ModelSession.Measure(request) + FakeAccounting.ImageTokens, new FakeAccounting().Bound(request).InputTokens);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public void A_round_has_one_to_eight_calls(int calls, bool accepted) =>
        Assert.Equal(accepted, Session().Accepts([.. Enumerable.Range(0, calls).Select(i => Call($"c{i}"))]));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void A_call_needs_an_ID(string id) => Assert.False(Session().Accepts([Call(id)]));

    [Fact]
    public void An_ID_is_short_and_used_once_per_attempt()
    {
        var session = Session();

        Assert.True(session.Accepts([Call(new string('x', ToolCall.MaxIdLength))]));
        Assert.False(session.Accepts([Call(new string('x', ToolCall.MaxIdLength + 1))]));
        Assert.False(session.Accepts([Call("a"), Call("a")]));

        var first = Call("a");
        session.Record(new ModelRound([first], [new ToolResult(first, "[]")]));
        Assert.False(session.Accepts([Call("a")]));
        Assert.True(session.Accepts([Call("b")]));
    }

    [Fact]
    public void A_round_is_recorded_only_with_one_result_for_each_call_in_order()
    {
        var (a, b) = (Call("a"), Call("b"));

        Assert.Throws<InvalidOperationException>(() => Session().Record(new ModelRound([a, b], [new ToolResult(a, "[]")])));
        Assert.Throws<InvalidOperationException>(() => Session().Record(
            new ModelRound([a, b], [new ToolResult(b, "[]"), new ToolResult(a, "[]")])));
    }

    [Fact]
    public async Task An_input_over_the_aggregate_limit_ends_the_turn_without_a_call()
    {
        var model = new Model();
        var session = Session(model, limits: new TurnLimits { InputCharacters = 14 }); // "hello" and the date are 15

        Assert.Equal(new SessionStep.Ended(HandoffReason.Limit), await session.NextAsync(Held, Ct));
        Assert.Equal(0, model.Calls);
    }

    // --- The ledger (ADR 0009) ---

    [Fact]
    public async Task A_denied_reservation_ends_the_turn_without_a_call()
    {
        var model = new Model();
        var ledger = new Ledger { Allowed = 0 };

        Assert.Equal(new SessionStep.Ended(HandoffReason.Budget), await Session(model, ledger: ledger).NextAsync(Held, Ct));
        Assert.Equal(0, model.Calls);
        Assert.Empty(ledger.Settled);
    }

    [Fact]
    public async Task Every_call_is_reserved_before_it_is_made_and_settled_after()
    {
        var model = new Model((_, call, _) => call switch
        {
            1 => throw new AssistantModelException(
                ModelFailure.Transient, "busy", TimeSpan.FromMilliseconds(1), new ModelUsageReport(3, 0, UsageSource.Reported)),
            _ => Task.FromResult<AssistantModelOutput>(new AssistantModelOutput.CallTools(
                [new ToolCall("a", "find_times", new Dictionary<string, string>()), new ToolCall("b", "made_up", new Dictionary<string, string>())])),
        });
        var ledger = new Ledger();
        var session = Session(model, ledger: ledger);

        Assert.IsType<SessionStep.Answered>(await session.NextAsync(Held, Ct));

        Assert.Equal([1, 2], ledger.Reserved.Select(r => r.Number));
        Assert.All(ledger.Reserved, r => Assert.Equal(ModelSession.Measure(model.Requests[0]), r.Bound.InputTokens));
        Assert.Equal(
            ["Transient/Reported/-/-", "Answered/Estimated/CallTools/{\"find_times\":1,\"other\":1}"],
            ledger.Settled.Select(s => $"{s.Outcome}/{s.Usage?.Source}/{s.OutputKind ?? "-"}/{s.ToolCounts ?? "-"}"));
    }

    [Fact]
    public async Task The_second_call_of_a_retry_can_be_denied()
    {
        var model = new Model((_, _, _) => throw new AssistantModelException(ModelFailure.Transient, "busy"));
        var ledger = new Ledger { Allowed = 1 };

        Assert.Equal(new SessionStep.Ended(HandoffReason.Budget), await Session(model, limits: Fast(), ledger: ledger).NextAsync(Held, Ct));
        Assert.Equal(1, model.Calls);
        Assert.Equal([InvocationOutcome.Transient], ledger.Settled.Select(s => s.Outcome));
    }

    [Fact]
    public async Task A_timed_out_or_cancelled_call_is_settled_with_unknown_usage()
    {
        using var shutdown = new CancellationTokenSource();
        var model = new Model(async (_, call, ct) =>
        {
            if (call == 2)
            {
                await shutdown.CancelAsync();
            }

            await Task.Delay(Timeout.Infinite, ct);
            return new AssistantModelOutput.HandOff();
        });
        var ledger = new Ledger();
        var session = Session(model, limits: Fast() with { CallTimeout = TimeSpan.FromMilliseconds(100) }, ledger: ledger);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.NextAsync(Held, shutdown.Token));

        Assert.Equal(
            [(InvocationOutcome.TimedOut, (ModelUsageReport?)null), (InvocationOutcome.Cancelled, null)],
            ledger.Settled.Select(s => (s.Outcome, s.Usage)));
    }

    // --- Failures, retries and the deadline ---

    [Fact]
    public async Task A_transient_failure_is_retried_with_the_same_request()
    {
        var model = new Model((_, call, _) => call == 1
            ? throw new AssistantModelException(ModelFailure.Transient, "busy", TimeSpan.FromMilliseconds(1))
            : Task.FromResult<AssistantModelOutput>(new AssistantModelOutput.HandOff()));
        var session = Session(model);

        Assert.IsType<SessionStep.Answered>(await session.NextAsync(Held, Ct));
        Assert.Equal(2, session.Invocations);
        Assert.Same(model.Requests[0], model.Requests[1]);
    }

    [Fact]
    public async Task A_call_that_runs_out_of_its_own_time_is_retried()
    {
        var model = new Model(async (_, call, ct) =>
        {
            if (call == 1)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return new AssistantModelOutput.HandOff();
        });
        var session = Session(model, limits: Fast() with { CallTimeout = TimeSpan.FromMilliseconds(200) });

        Assert.IsType<SessionStep.Answered>(await session.NextAsync(Held, Ct));
        Assert.Equal(2, session.Invocations);
    }

    /// <summary>
    /// The first call takes all but 5.3 s of the 60 s. A retry must leave the 5 s window for the next call after its delay.
    /// </summary>
    [Theory]
    [InlineData(200, true)]
    [InlineData(500, false)]
    public async Task A_retry_near_the_deadline_happens_only_if_its_delay_and_the_next_call_fit(int hintMs, bool retried)
    {
        var clock = new ManualClock();
        var model = new Model((_, call, _) =>
        {
            if (call == 1)
            {
                clock.Advance(TimeSpan.FromSeconds(54.7));
                throw new AssistantModelException(ModelFailure.Transient, "busy", TimeSpan.FromMilliseconds(hintMs));
            }

            return Task.FromResult<AssistantModelOutput>(new AssistantModelOutput.HandOff());
        });
        var session = Session(model, clock);

        if (retried)
        {
            Assert.IsType<SessionStep.Answered>(await session.NextAsync(Held, Ct));
            Assert.Equal(2, model.Calls);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<AssistantModelException>(() => session.NextAsync(Held, Ct));
            Assert.Equal(ModelFailure.Transient, failure.Failure);
            Assert.Equal(1, model.Calls);
        }
    }

    [Fact]
    public async Task A_huge_hint_is_not_honoured()
    {
        var model = new Model((_, _, _) => throw new AssistantModelException(ModelFailure.Transient, "busy", TimeSpan.MaxValue));

        await Assert.ThrowsAsync<AssistantModelException>(() => Session(model).NextAsync(Held, Ct));
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task No_call_starts_without_its_minimum_window()
    {
        var clock = new ManualClock();
        var model = new Model();
        var session = Session(model, clock);
        clock.Advance(TimeSpan.FromSeconds(55.1));

        await Assert.ThrowsAsync<AssistantModelException>(() => session.NextAsync(Held, Ct));
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task Eight_invocations_retries_included_and_no_more()
    {
        var model = new Model((_, _, _) => throw new AssistantModelException(ModelFailure.Transient, "busy"));
        var session = Session(model, limits: Fast());

        await Assert.ThrowsAsync<AssistantModelException>(() => session.NextAsync(Held, Ct));
        Assert.Equal(8, model.Calls);
    }

    [Fact]
    public async Task The_cap_counts_every_round_of_the_attempt()
    {
        var model = new Model((_, call, _) => call == 2
            ? throw new AssistantModelException(ModelFailure.Transient, "busy")
            : Task.FromResult<AssistantModelOutput>(new AssistantModelOutput.CallTools([Call($"c{call}")])));
        var session = Session(model, limits: Fast() with { MaxInvocations = 3 });

        var first = Assert.IsType<SessionStep.Answered>(await session.NextAsync(Held, Ct));
        var call = ((AssistantModelOutput.CallTools)first.Output).Calls[0];
        session.Record(new ModelRound([call], [new ToolResult(call, "[]")]));
        Assert.IsType<SessionStep.Answered>(await session.NextAsync(Held, Ct)); // a failure, then a retry: 3 calls

        Assert.Equal(new SessionStep.Ended(HandoffReason.Limit), await session.NextAsync(Held, Ct));
        Assert.Equal(3, model.Calls);
    }

    [Fact]
    public async Task A_permanent_failure_ends_the_turn_at_once()
    {
        var model = new Model((_, _, _) => throw new AssistantModelException(ModelFailure.Permanent, "refused"));

        Assert.Equal(new SessionStep.Ended(HandoffReason.Failed), await Session(model).NextAsync(Held, Ct));
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task A_message_that_is_too_old_reaches_no_model()
    {
        var clock = new ManualClock();
        var model = new Model();
        var session = Session(model, clock, storedAgo: TimeSpan.FromMinutes(2) + TimeSpan.FromTicks(1));

        Assert.Equal(new SessionStep.Ended(HandoffReason.Expired), await session.NextAsync(Held, Ct));
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task A_retry_checks_the_messages_age_again()
    {
        var clock = new ManualClock();
        var model = new Model((_, _, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(30));
            throw new AssistantModelException(ModelFailure.Transient, "busy", TimeSpan.FromMilliseconds(1));
        });
        var session = Session(model, clock, storedAgo: TimeSpan.FromSeconds(100));

        Assert.Equal(new SessionStep.Ended(HandoffReason.Expired), await session.NextAsync(Held, Ct));
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task A_lost_lease_stops_the_attempt_before_a_retry()
    {
        var model = new Model((_, _, _) => throw new AssistantModelException(ModelFailure.Transient, "busy", TimeSpan.FromMilliseconds(1)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Session(model).NextAsync(_ => Task.FromResult(false), Ct));
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task Shutdown_is_not_retried()
    {
        using var shutdown = new CancellationTokenSource();
        var model = new Model(async (_, _, ct) =>
        {
            await shutdown.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new AssistantModelOutput.HandOff();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Session(model).NextAsync(Held, shutdown.Token));
        Assert.Equal(1, model.Calls);
    }

    // --- Images (ADR 0010) ---

    [Fact]
    public async Task The_same_images_go_with_every_call_and_reservation_retries_included()
    {
        var image = new ModelImage(new byte[300], "image/jpeg");
        var model = new Model((_, n, _) => n switch
        {
            1 => Task.FromResult<AssistantModelOutput>(new AssistantModelOutput.CallTools([Call("a")])),
            2 => throw new AssistantModelException(ModelFailure.Transient, "busy"),
            _ => Task.FromResult<AssistantModelOutput>(new AssistantModelOutput.HandOff()),
        });
        var ledger = new Ledger();
        var session = Session(model, limits: Fast(), ledger: ledger, images: [image]);

        Assert.True(session.HasImages);
        var first = Assert.IsType<SessionStep.Answered>(await session.NextAsync(Held, Ct));
        var calls = ((AssistantModelOutput.CallTools)first.Output).Calls;
        session.Record(new ModelRound(calls, [new ToolResult(calls[0], "[]")]));
        Assert.IsType<SessionStep.Answered>(await session.NextAsync(Held, Ct));

        Assert.Equal(3, model.Calls);
        Assert.All(model.Requests, r => Assert.Same(image, Assert.Single(r.Images)));
        Assert.Equal([1, 2, 3], ledger.Reserved.Select(r => r.Number));
        Assert.All(ledger.Reserved, r => Assert.Equal(new InvocationImages(1, 300), r.Images));
        Assert.All(ledger.Reserved.Zip(model.Requests), x =>
            Assert.Equal(ModelSession.Measure(x.Second) + FakeAccounting.ImageTokens, x.First.Bound.InputTokens));
    }

    [Fact]
    public async Task Preparing_the_photos_counts_against_the_attempts_deadline()
    {
        var model = new Model();

        // 60 s of work from the attempt's start: 56 s spent preparing leaves less than the 5 s a call needs.
        await Assert.ThrowsAsync<AssistantModelException>(() => Session(model, startedAgo: TimeSpan.FromSeconds(56)).NextAsync(Held, Ct));
        Assert.Equal(0, model.Calls);
        Assert.IsType<SessionStep.Answered>(await Session(model, startedAgo: TimeSpan.FromSeconds(54)).NextAsync(Held, Ct));
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public void A_session_refuses_more_images_than_its_limits()
    {
        var limits = new TurnLimits();
        ModelImage Of(int bytes) => new(new byte[bytes], "image/jpeg");

        Assert.False(Session().HasImages);
        Assert.Throws<ArgumentException>(() => Session(images: [Of(1), Of(1), Of(1), Of(1)]));
        Assert.Throws<ArgumentException>(() => Session(
            limits: limits with { Images = limits.Images with { BytesPerAttempt = 10 } }, images: [Of(6), Of(5)]));
    }

    // --- Helpers ---

    private static Task<bool> Held(CancellationToken cancellationToken) => Task.FromResult(true);

    /// <summary>Tiny delays, so that tests about the cap do not wait.</summary>
    private static TurnLimits Fast() => new() { RetryDelay = TimeSpan.FromMilliseconds(1) };

    private static ToolCall Call(string id) => new(id, "list_services", new Dictionary<string, string>());

    private static ModelSession Session(
        Model? model = null,
        ManualClock? clock = null,
        TurnLimits? limits = null,
        TimeSpan storedAgo = default,
        Ledger? ledger = null,
        IReadOnlyList<ModelImage>? images = null,
        TimeSpan startedAgo = default)
    {
        clock ??= new ManualClock();
        return new ModelSession(
            model ?? new Model(),
            ledger ?? new Ledger(),
            clock,
            limits ?? new TurnLimits(),
            clock.GetUtcNow() - storedAgo,
            [new AssistantMessage(AssistantRole.Customer, "hello", 0)],
            Today,
            images,
            clock.GetUtcNow() - startedAgo);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class Model(
        Func<AssistantModelRequest, int, CancellationToken, Task<AssistantModelOutput>>? script = null) : IAssistantModel
    {
        public List<AssistantModelRequest> Requests { get; } = [];

        public int Calls => Requests.Count;

        public ModelIdentity Identity => FakeAccounting.Identity;

        public ModelBound Bound(AssistantModelRequest request) => new FakeAccounting().Bound(request);

        public async Task<ModelAnswer> NextAsync(AssistantModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var output = await (script ?? ((_, _, _) => Task.FromResult<AssistantModelOutput>(new AssistantModelOutput.HandOff())))(
                request, Requests.Count, cancellationToken);
            return new ModelAnswer(output, FakeAccounting.Usage(request, output));
        }
    }

    /// <summary>Records every reservation and settlement. Denies a call once <see cref="Allowed"/> calls were reserved.</summary>
    private sealed class Ledger : IInvocationLedger
    {
        public int Allowed { get; set; } = int.MaxValue;

        public List<(int Number, ModelBound Bound, InvocationImages Images)> Reserved { get; } = [];

        public List<InvocationSettlement> Settled { get; } = [];

        public Task<Reservation?> ReserveAsync(
            int number, ModelBound bound, InvocationImages images, CancellationToken cancellationToken)
        {
            if (Reserved.Count >= Allowed)
            {
                return Task.FromResult<Reservation?>(null);
            }

            Reserved.Add((number, bound, images));
            return Task.FromResult<Reservation?>(new Reservation(Guid.NewGuid(), new(2026, 6, 1), new(2026, 6, 1), bound));
        }

        public Task SettleAsync(Reservation reservation, InvocationSettlement settlement, CancellationToken cancellationToken)
        {
            Settled.Add(settlement);
            return Task.CompletedTask;
        }
    }
}
