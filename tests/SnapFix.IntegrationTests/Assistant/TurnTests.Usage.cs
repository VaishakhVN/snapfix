using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;

namespace SnapFix.IntegrationTests.Assistant;

/// <summary>The model ledger (ADR 0009): reservations, settlement, recovery, the audit and the usage endpoint.</summary>
public sealed partial class TurnTests
{
    private const string Invocations =
        "SELECT coalesce(string_agg(number || '/' || coalesce(outcome, 'open') || '/' || coalesce(usage_source, '-'), ',' ORDER BY reserved_at, number, reserved_input_tokens), '') FROM model_invocations";

    // --- Reservations ---

    [Fact]
    public async Task Of_two_calls_competing_for_the_last_tokens_exactly_one_is_made()
    {
        await using var turns = await StartAsync();
        var message = await TurnMessageAsync(turns);
        var time = new SetClock(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var options = new UsageOptions { DailyInputTokens = 1_000 };
        var bound = Bound(600, 10);

        for (var round = 0; round < 5; round++)
        {
            time.Now = time.Now.AddDays(1); // a fresh day each round
            var reservations = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => LedgerAsync(
                turns, time, options, l => l.ReserveAsync(Context(message), 1, bound, InvocationImages.None, Ct))));

            Assert.Single(reservations, r => r is not null);
            var day = DateOnly.FromDateTime(time.Now.UtcDateTime);
            Assert.Equal("600", await turns.ReadAsync($"SELECT input_tokens::text FROM model_usage_counters WHERE period = 'Day' AND starts_on = '{day:yyyy-MM-dd}'"));
        }
    }

    [Fact]
    public async Task Two_shops_share_the_platforms_monthly_ceiling()
    {
        await using var first = await StartAsync();
        await using var second = await StartAsync();
        var (a, b) = (await TurnMessageAsync(first), await TurnMessageAsync(second));

        // A month of its own: no other test spends anything in it.
        var month = new DateTimeOffset(2100 + Random.Shared.Next(800), 1 + Random.Shared.Next(12), 1, 0, 0, 0, TimeSpan.Zero);
        var time = new SetClock(month.AddHours(12));
        var options = new UsageOptions { PlatformMonthlyMicros = 100 };
        var bound = Bound(600, 0, inputMicrosPerMillion: 100_000); // 60 micros

        var taken = await LedgerAsync(first, time, options, l => l.ReserveAsync(Context(a), 1, bound, InvocationImages.None, Ct));
        Assert.NotNull(taken);
        Assert.Null(await LedgerAsync(second, time, options, l => l.ReserveAsync(Context(b), 1, bound, InvocationImages.None, Ct)));
        Assert.Equal("", await second.ReadAsync(Invocations)); // denied: nothing recorded

        // The first call used less than it reserved, which leaves room for the second shop.
        await LedgerAsync(first, time, options, async l =>
        {
            await l.SettleAsync(taken, Settled(InvocationOutcome.Answered, 300, 0, UsageSource.Reported), Ct);
            return 0;
        });
        Assert.NotNull(await LedgerAsync(second, time, options, l => l.ReserveAsync(Context(b), 1, bound, InvocationImages.None, Ct)));

        Assert.Equal("90", await PlatformAsync(month));
        Assert.Equal("30", await first.ReadAsync("SELECT micros::text FROM model_usage_counters WHERE period = 'Month'"));
        Assert.Equal("60", await second.ReadAsync("SELECT micros::text FROM model_usage_counters WHERE period = 'Month'"));
    }

    [Fact]
    public async Task Real_spending_is_off_unless_a_ceiling_is_set()
    {
        await using var turns = await StartAsync();
        var message = await TurnMessageAsync(turns);
        var time = new SetClock(DateTimeOffset.UtcNow);

        Assert.Null(await LedgerAsync(turns, time, new UsageOptions(), l => l.ReserveAsync(Context(message), 1, Bound(10, 10, 1), InvocationImages.None, Ct)));
        Assert.Null(await LedgerAsync(turns, time, new UsageOptions(), l => l.ReserveAsync(
            Context(message), 1, Bound(10, 10) with { IsDefensible = false }, InvocationImages.None, Ct)));
        Assert.Equal("", await turns.ReadAsync(Invocations));
    }

    [Fact]
    public async Task A_shop_out_of_tokens_hands_off_without_any_model_call_or_charge()
    {
        await using var turns = await StartAsync(usage: new UsageOptions { DailyInputTokens = 10 });
        turns.Model.Reply(Say("ask-problem"));
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Equal("HandedOff/Budget", await turns.OutcomesAsync(1));
        Assert.Equal([General], await turns.RepliesAsync());
        Assert.Equal("", await turns.ReadAsync(Invocations));
        Assert.Equal("0", await turns.ReadAsync("SELECT count(*)::text FROM model_usage_counters"));
    }

    [Fact]
    public async Task Each_retry_is_reserved_and_settled_as_its_own_call()
    {
        await using var turns = await StartAsync(limits: new TurnLimits { RetryDelay = TimeSpan.FromMilliseconds(1) });
        turns.Model.Script = (_, call) => call switch
        {
            1 => throw new AssistantModelException(ModelFailure.Transient, "busy"),
            _ => Task.FromResult(Say("ask-problem")),
        };
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        Assert.Equal(2, turns.Model.Calls);
        Assert.Equal("1/Transient/Unknown,2/Answered/Estimated", await turns.ReadAsync(Invocations));
        Assert.Equal("2/1", await turns.ReadAsync("SELECT count(DISTINCT id) || '/' || count(DISTINCT job_id) FROM model_invocations"));

        // The unknown call stays charged at its whole reservation; the answered one at what it used.
        Assert.Equal("true", await turns.ReadAsync(
            """
            SELECT (bool_and(charged_input_tokens = reserved_input_tokens AND charged_output_tokens = reserved_output_tokens) FILTER (WHERE number = 1)
                AND bool_and(charged_input_tokens = input_tokens AND charged_output_tokens = output_tokens) FILTER (WHERE number = 2))::text
            FROM model_invocations
            """));
        Assert.Equal("true", await CountersMatchAsync(turns));
    }

    [Fact]
    public async Task Usage_beyond_the_reservation_is_charged_in_full_and_limits_the_next_call()
    {
        await using var turns = await StartAsync(usage: new UsageOptions { DailyInputTokens = 10_000 });
        turns.Model.Reply(Say("ask-problem"));
        turns.Model.Usage = (_, _) => new ModelUsageReport(9_990, 5, UsageSource.Reported);
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();
        Assert.Equal("9990/Reported", await turns.ReadAsync("SELECT charged_input_tokens || '/' || usage_source FROM model_invocations"));
        Assert.Equal("true", await turns.ReadAsync("SELECT (charged_input_tokens > reserved_input_tokens)::text FROM model_invocations"));

        await turns.ReceiveAsync("Are you there?");
        await turns.RunAllAsync();

        Assert.Equal(1, turns.Model.Calls);
        Assert.Equal("HandedOff/Budget", await turns.OutcomesAsync(2));
        Assert.Equal("9990", await turns.ReadAsync("SELECT input_tokens::text FROM model_usage_counters WHERE period = 'Day'"));
    }

    // --- Settlement and recovery ---

    [Fact]
    public async Task Recovery_leaves_a_live_call_alone_charges_nothing_twice_and_a_late_settlement_still_counts()
    {
        await using var turns = await StartAsync();
        var message = await TurnMessageAsync(turns);
        var time = new SetClock(DateTimeOffset.UtcNow);
        var options = new UsageOptions();

        // One call whose attempt is still running, one whose attempt is over (its job's lease is gone).
        var job = Guid.Parse(await turns.ReadAsync($"SELECT id::text FROM jobs WHERE kind = '{turns.Kind}'"));
        var lease = Guid.NewGuid();
        await turns.Shop.SqlAsync($"UPDATE jobs SET status = 'Running', finished_at = NULL, lease_token = '{lease}', lease_expires_at = now() + interval '5 minutes' WHERE id = '{job}'");
        var live = await LedgerAsync(turns, time, options, l => l.ReserveAsync(Context(message, job, lease), 1, Bound(100, 10), InvocationImages.None, Ct));
        var lost = await LedgerAsync(turns, time, options, l => l.ReserveAsync(Context(message), 1, Bound(200, 20), InvocationImages.None, Ct));
        Assert.NotNull(live);
        Assert.NotNull(lost);
        var before = await CountersAsync(turns);
        Assert.Equal("300/30", before);

        Assert.Equal(1, await RecoverAsync(turns, time, options));
        Assert.Equal(0, await RecoverAsync(turns, time, options));
        Assert.Equal("1/open/-,1/Unresolved/Unknown", await turns.ReadAsync(Invocations));
        Assert.Equal(before, await CountersAsync(turns)); // unresolved keeps its full reservation charged

        // The lost call's answer arrives after all, twice.
        for (var i = 0; i < 2; i++)
        {
            await LedgerAsync(turns, time, options, async l =>
            {
                await l.SettleAsync(lost, Settled(InvocationOutcome.Answered, 150, 15, UsageSource.Reported), Ct);
                return 0;
            });
        }

        Assert.Equal("1/open/-,1/Answered/Reported", await turns.ReadAsync(Invocations));
        Assert.Equal("250/25", await CountersAsync(turns));
        Assert.Equal(0, await RecoverAsync(turns, time, options));
        Assert.Equal("true", await CountersMatchAsync(turns));
    }

    [Fact]
    public async Task A_finished_call_cannot_be_changed_or_deleted()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-problem"));
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        foreach (var sql in new[]
        {
            "UPDATE model_invocations SET outcome = 'Permanent'",
            "UPDATE model_invocations SET reserved_input_tokens = 0",
            "DELETE FROM model_invocations",
        })
        {
            await Assert.ThrowsAsync<PostgresException>(() => turns.Shop.SqlAsync(sql));
        }

        await Assert.ThrowsAsync<PostgresException>(() => turns.Shop.SqlAsync(
            "UPDATE model_invocations SET settled_at = NULL, outcome = NULL, usage_source = NULL"));
    }

    [Fact]
    public async Task A_charge_stays_in_the_day_and_month_in_which_it_was_reserved()
    {
        await using var turns = await StartAsync();
        var message = await TurnMessageAsync(turns);
        var time = new SetClock(new DateTimeOffset(2026, 6, 30, 23, 59, 59, TimeSpan.Zero));
        var options = new UsageOptions();
        var reservation = await LedgerAsync(turns, time, options, l => l.ReserveAsync(Context(message), 1, Bound(100, 10), InvocationImages.None, Ct));
        Assert.NotNull(reservation);

        time.Now = time.Now.AddSeconds(2); // past midnight, into July
        await LedgerAsync(turns, time, options, async l =>
        {
            await l.SettleAsync(reservation, Settled(InvocationOutcome.Answered, 70, 7, UsageSource.Reported), Ct);
            return 0;
        });

        Assert.Equal("Day/2026-06-30/70/7,Month/2026-06-01/70/7", await turns.ReadAsync(
            "SELECT string_agg(period || '/' || starts_on || '/' || input_tokens || '/' || output_tokens, ',' ORDER BY period) FROM model_usage_counters"));
        Assert.Equal("2026-06-30/2026-06-01", await turns.ReadAsync("SELECT day || '/' || month FROM model_invocations"));

        // The new day starts empty.
        var july = await LedgerAsync(turns, time, options, l => l.ReserveAsync(Context(message), 2, Bound(5, 1), InvocationImages.None, Ct));
        Assert.Equal(new DateOnly(2026, 7, 1), july!.Day);
        Assert.Equal("5", await turns.ReadAsync("SELECT input_tokens::text FROM model_usage_counters WHERE starts_on = '2026-07-01' AND period = 'Day'"));
    }

    // --- Audit and isolation ---

    [Fact]
    public async Task The_audit_holds_metadata_only()
    {
        await using var turns = await StartAsync();
        await using var other = await StartAsync();
        turns.Model.Reply(new AssistantModelOutput.CallTools(
        [
            new ToolCall(NextId(), "list_services", new Dictionary<string, string>()),
            new ToolCall(NextId(), "list_services", new Dictionary<string, string>()),
            new ToolCall(NextId(), "unheard_of", new Dictionary<string, string> { ["note"] = "Ruth's Pixel at Elm Road" }),
        ]));
        await turns.ReceiveAsync("Hello, Ruth here about my Pixel");
        await turns.RunAllAsync();

        Assert.Equal("HandedOff/Policy", await turns.OutcomesAsync(1)); // the unknown tool loses the turn
        Assert.Equal(
            $"Fake/demo-script/fake-{TurnProtocol.Version}/Answered/Estimated/CallTools/{{\"other\": 1, \"list_services\": 2}}/true",
            await turns.ReadAsync(
                """
                SELECT provider || '/' || model || '/' || prompt_version || '/' || outcome || '/' || usage_source || '/' || output_kind
                    || '/' || tool_counts::text || '/' || (latency_ms >= 0 AND settled_at >= reserved_at)::text
                FROM model_invocations
                """));
        var row = await turns.ReadAsync("SELECT row_to_json(i)::text FROM model_invocations i");
        foreach (var secret in new[] { "Ruth", "Pixel", "Elm", "unheard_of", "Hello" })
        {
            // The row holds random IDs in hex: a marker made only of the letters a to f can turn up in one by chance
            // ("Ada" was found in "...29dada83..."). Each marker needs a letter that hex never has.
            Assert.Matches("[g-zG-Z_]", secret);
            Assert.DoesNotContain(secret, row, StringComparison.OrdinalIgnoreCase);
        }

        // Another shop sees none of it.
        Assert.Equal("0/0", await other.ReadAsync(
            "SELECT (SELECT count(*) FROM model_invocations) || '/' || (SELECT count(*) FROM model_usage_counters)"));
    }

    [Fact]
    public async Task The_owner_sees_the_shops_allowance_and_nothing_of_the_platform()
    {
        await using var turns = await StartAsync(usage: new UsageOptions { DailyInputTokens = 50_000, MonthlyOutputTokens = 90_000 });
        await using var other = await StartAsync();
        turns.Model.Reply(Say("ask-problem"));
        turns.Model.Usage = (_, _) => new ModelUsageReport(1_234, 56, UsageSource.Reported);
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();
        other.Model.Reply(Say("ask-problem"));
        await other.ReceiveAsync("Hello");
        await other.RunAllAsync();

        // An open call of an attempt that is still running.
        var job = Guid.Parse(await turns.ReadAsync($"SELECT id::text FROM jobs WHERE kind = '{turns.Kind}'"));
        var lease = Guid.NewGuid();
        await turns.Shop.SqlAsync($"UPDATE jobs SET status = 'Running', finished_at = NULL, lease_token = '{lease}', lease_expires_at = now() + interval '5 minutes' WHERE id = '{job}'");
        var message = await TurnMessageAsync(turns);
        Assert.NotNull(await LedgerAsync(turns, TimeProvider.System, new UsageOptions(), l => l.ReserveAsync(Context(message, job, lease), 9, Bound(100, 10), InvocationImages.None, Ct)));

        using var owner = await turns.Shop.SignInAsync();
        using var response = await owner.Http.GetAsync("/api/shop/assistant/usage", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("micros", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("platform", body, StringComparison.OrdinalIgnoreCase);

        var usage = (await response.Content.ReadFromJsonAsync<AssistantUsageResponse>(Ct))!;
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), usage.Day.StartsOn);
        Assert.Equal(new TokenAllowanceResponse(50_000, 1_234, 100, 50_000 - 1_334), usage.Day.Input);
        Assert.Equal(new TokenAllowanceResponse(90_000, 56, 10, 90_000 - 66), usage.Month.Output);
        Assert.Equal(1, usage.Day.OutstandingCalls);
    }

    // --- Helpers ---

    private static ModelBound Bound(long input, long output, long inputMicrosPerMillion = 0) =>
        new(input, output, inputMicrosPerMillion, 0, IsDefensible: true);

    private static InvocationSettlement Settled(InvocationOutcome outcome, long input, long output, UsageSource source) =>
        new(outcome, new ModelUsageReport(input, output, source), "Reply", null, 12);

    /// <summary>An attempt whose job does not exist: recovery may resolve its calls at once.</summary>
    private static InvocationContext Context(Guid message, Guid? job = null, Guid? lease = null) =>
        new(message, job ?? Guid.NewGuid(), 1, lease ?? Guid.NewGuid(), FakeAccounting.Identity);

    /// <summary>A stored message with its turn, whose job no runner takes.</summary>
    private static async Task<Guid> TurnMessageAsync(Turns turns)
    {
        if (await turns.ReadAsync("SELECT count(*)::text FROM assistant_turns") == "0")
        {
            await turns.ReceiveAsync("Hello");
        }

        return Guid.Parse(await turns.ReadAsync("SELECT message_id::text FROM assistant_turns ORDER BY sequence DESC LIMIT 1"));
    }

    private static Task<T> LedgerAsync<T>(Turns turns, TimeProvider time, UsageOptions options, Func<ModelLedger, Task<T>> work) =>
        turns.Shop.InScopeAsync(s => work(ActivatorUtilities.CreateInstance<ModelLedger>(s, time, Options.Create(options))));

    private static Task<int> RecoverAsync(Turns turns, TimeProvider time, UsageOptions options) =>
        turns.Shop.InScopeAsync(async s =>
        {
            await using var transaction = await s.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);
            var recovered = await ActivatorUtilities.CreateInstance<ModelLedger>(s, time, Options.Create(options)).RecoverAsync(Ct);
            await transaction.CommitAsync(Ct);
            return recovered;
        });

    private static Task<string> CountersAsync(Turns turns) => turns.ReadAsync(
        "SELECT sum(input_tokens) || '/' || sum(output_tokens) FROM model_usage_counters WHERE period = 'Day'");

    /// <summary>Whether every counter equals the sum of its invocations' charges.</summary>
    private static Task<string> CountersMatchAsync(Turns turns) => turns.ReadAsync(
        """
        SELECT bool_and(c.input_tokens = s.input AND c.output_tokens = s.output AND c.micros = s.micros)::text
        FROM model_usage_counters c
        JOIN LATERAL (
            SELECT coalesce(sum(charged_input_tokens), 0) AS input, coalesce(sum(charged_output_tokens), 0) AS output,
                   coalesce(sum(charged_micros), 0) AS micros
            FROM model_invocations i
            WHERE (c.period = 'Day' AND i.day = c.starts_on) OR (c.period = 'Month' AND i.month = c.starts_on)) s ON true
        """);

    private async Task<string> PlatformAsync(DateTimeOffset month)
    {
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT micros::text FROM platform_model_spend WHERE month = '{month:yyyy-MM-dd}'", connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private sealed class SetClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
