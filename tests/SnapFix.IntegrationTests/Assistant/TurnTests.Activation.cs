using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Operations;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Assistant;

public sealed partial class TurnTests
{
    /// <summary>An inactive shop calls no model and replies nothing (ADR 0021), even for a message stored before.</summary>
    [Fact]
    public async Task A_turn_of_a_shop_deactivated_since_calls_no_model_and_replies_nothing()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        await turns.ReceiveAsync("My screen is cracked");
        await turns.Shop.SqlAsync($"UPDATE tenants SET is_active = false WHERE id = '{turns.Shop.TenantId}'");

        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Empty(await turns.RepliesAsync());
    }

    /// <summary>Reactivating revives no turn from before the deactivation: the switch's version moved on.</summary>
    [Fact]
    public async Task A_turn_queued_before_a_deactivation_does_nothing_after_the_reactivation()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        await turns.ReceiveAsync("My screen is cracked");
        await SwitchShopAsync(turns, active: false);
        await SwitchShopAsync(turns, active: true);

        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));
        Assert.Empty(await turns.RepliesAsync());
    }

    /// <summary>Not even the handoff for a message that has gone stale meanwhile.</summary>
    [Fact]
    public async Task A_turn_that_went_stale_across_a_deactivation_sends_no_fallback()
    {
        var clock = new ShiftedClock();
        await using var turns = await StartAsync(time: clock);
        turns.Model.Script = (_, _) => throw new InvalidOperationException("no model");
        await turns.ReceiveAsync("Hello");
        await SwitchShopAsync(turns, active: false);
        await SwitchShopAsync(turns, active: true);
        clock.Offset = TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1);

        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));
        Assert.Empty(await turns.RepliesAsync());
    }

    /// <summary>A model that answers only after the shop was deactivated and reactivated: its answer is dropped.</summary>
    [Fact]
    public async Task A_turn_in_flight_across_a_deactivation_queues_nothing()
    {
        await using var turns = await StartAsync();
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        turns.Model.Script = async (_, _) =>
        {
            called.TrySetResult();
            await release.Task;
            return Say("ask-device");
        };
        await turns.ReceiveAsync("My screen is cracked");
        var running = turns.RunOneAsync();
        await called.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        // No transaction is open during the model call, so neither command waits for it.
        await SwitchShopAsync(turns, active: false).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await SwitchShopAsync(turns, active: true).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        release.SetResult();
        await running;
        await turns.RunAllAsync();

        Assert.Equal(1, turns.Model.Calls);
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));
        Assert.Empty(await turns.RepliesAsync());
    }

    /// <summary>
    /// A turn that holds the switch, and queues a reply, finishes before a deactivation goes on, which then withdraws that
    /// reply. The reply's job references the shop while the deactivation holds the shop's row: neither waits for the other
    /// in a cycle.
    /// </summary>
    [Fact]
    public async Task A_deactivation_waits_for_a_turn_holding_the_switch_and_withdraws_its_reply()
    {
        await using var turns = await StartAsync();
        await turns.ReceiveAsync("Hello");
        var conversation = Guid.Parse(await turns.ReadAsync("SELECT id::text FROM conversations"));
        var reply = Guid.NewGuid();
        var held = new TaskCompletionSource<NpgsqlConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var turn = turns.Shop.InScopeAsync(async s =>
        {
            await using var transaction = await s.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);
            Assert.NotNull(await s.GetRequiredService<TurnEndings>().ReadSettingsAsync(Ct));
            var db = s.GetRequiredService<AppDbContext>();
            held.SetResult((NpgsqlConnection)db.Database.GetDbConnection());
            await go.Task;
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, origin, status, text, received_at)
                VALUES ({reply}, {turns.Shop.TenantId}, {conversation}, 'Simulated', 'Outbound', 'Assistant', 'Queued', 'hi', now())
                """, Ct);
            // As a queued reply's delivery: a job references the shop, so it takes a key share of the shop's row.
            await s.GetRequiredService<JobEnqueuer>().EnqueueAsync(
                $"deliver-{Guid.NewGuid():N}", reply, conversation, TimeSpan.Zero, Ct);
            await transaction.CommitAsync(Ct);
            return true;
        });
        var connection = await held.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var deactivation = SwitchShopAsync(turns, active: false);
        await fixture.WaitUntilBlockedByAsync(connection, deactivation, Ct);
        go.SetResult();
        await turn.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await deactivation.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal("true", await turns.ReadAsync($"SELECT (withdrawn_at IS NOT NULL)::text FROM messages WHERE id = '{reply}'"));
    }

    /// <summary>
    /// Ingestion checked the shop, then waited for the contact while the shop was deactivated: its message is stored, but
    /// its turn ends at once, so that nothing answers it after a reactivation.
    /// </summary>
    [Fact]
    public async Task A_message_whose_ingestion_overlaps_a_deactivation_gets_no_turn()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        await turns.ReceiveAsync("Hello");
        await turns.RunAllAsync();

        Task<IngestOutcome> ingestion;
        await using (var blocker = await fixture.OpenTenantTransactionAsync(turns.Shop.TenantId, Ct))
        {
            await blocker.ExecuteAsync($"SELECT 1 FROM customer_contacts WHERE address = '{Customer}' FOR UPDATE", Ct);
            ingestion = turns.IngestAsync("My screen is cracked", "second");
            await fixture.WaitUntilBlockedByAsync(blocker, ingestion, Ct);
            await SwitchShopAsync(turns, active: false).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }

        Assert.Equal(IngestOutcome.Stored, await ingestion.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        await SwitchShopAsync(turns, active: true);
        turns.Model.Reply(Say("ask-device"));
        await turns.RunAllAsync();

        Assert.Equal(1, turns.Model.Calls);
        Assert.Equal("Discarded", await turns.OutcomesAsync(2));
    }

    /// <summary>
    /// Hazards keep their handling (TurnEndings): a stale turn's hazard is still handed to staff, without its text to the
    /// customer, as for any turn that no longer applies.
    /// </summary>
    [Fact]
    public async Task A_hazard_in_a_turn_from_before_a_deactivation_still_reaches_staff()
    {
        await using var turns = await StartAsync();
        await turns.ReceiveUncheckedAsync("it's smoking");
        await SwitchShopAsync(turns, active: false);
        await SwitchShopAsync(turns, active: true);

        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Equal("0", await turns.ReadAsync("SELECT count(*)::text FROM messages WHERE direction = 'Outbound'"));
        Assert.Equal("Staff/Handoff/true", await turns.HandlingAsync());
    }

    private static Task<bool> SwitchShopAsync(Turns turns, bool active) => turns.Shop.InScopeAsync(async s =>
    {
        // A scope of its own, as the admin command has: the command sets the shop itself.
        await using var scope = s.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var activation = ActivatorUtilities.CreateInstance<ShopActivation>(scope.ServiceProvider);
        var outcome = active
            ? await activation.ReactivateAsync(turns.Shop.TenantId, Ct)
            : (await activation.DeactivateAsync(turns.Shop.TenantId, Ct)).Outcome;
        Assert.Equal(ShopActivationOutcome.Done, outcome);
        return true;
    });
}
