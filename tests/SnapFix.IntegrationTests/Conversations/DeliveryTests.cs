using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Shops;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Jobs;

namespace SnapFix.IntegrationTests.Conversations;

/// <summary>The delivery handler in the real job runner. Each test has a job kind of its own, so only it runs its jobs.</summary>
public sealed class DeliveryTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_reply_is_handed_over_with_its_ID_and_sent()
    {
        await using var delivery = await Delivery.CreateAsync(fixture);
        var reply = await delivery.QueueAsync("Ready at 5");

        Assert.True(await delivery.RunAsync());

        Assert.Equal("Sent", await delivery.StatusAsync(reply));
        Assert.Equal([new OutboundMessage(reply.Id, Delivery.Customer, "Ready at 5")], delivery.Channel.HandedOver);
    }

    [Fact]
    public async Task The_simulator_delivers_a_repeated_message_once()
    {
        await using var delivery = await Delivery.CreateAsync(fixture, simulator: true);
        var reply = await delivery.QueueAsync("Hi");
        await delivery.RunAsync();

        var first = await delivery.ReadAsync("SELECT min(delivered_at)::text FROM simulated_deliveries");
        await delivery.Jobs.InTenantAsync(delivery.Jobs.TenantId, async services =>
        {
            var channel = services.GetRequiredService<IOutboundChannel>();
            await channel.HandOverAsync(new OutboundMessage(reply.Id, Delivery.Customer, "Hi"), Ct);
            Assert.True(await channel.WasHandedOverAsync(reply.Id, Ct));
            Assert.False(await channel.WasHandedOverAsync(Guid.NewGuid(), Ct));
            return 0;
        });

        Assert.Equal($"1 {first}", await delivery.ReadAsync("SELECT count(*) || ' ' || min(delivered_at) FROM simulated_deliveries"));
    }

    [Fact]
    public async Task A_queued_reply_is_blocked_by_STOP_and_allowed_again_by_START()
    {
        await using var delivery = await Delivery.CreateAsync(fixture);
        var blocked = await delivery.QueueAsync("a");
        await delivery.ReceiveAsync("STOP");
        await delivery.RunAsync();
        await delivery.ReceiveAsync("START");
        var sent = await delivery.QueueAsync("b");
        await delivery.RunAsync();

        Assert.Equal("Blocked", await delivery.StatusAsync(blocked));
        Assert.Equal("Sent", await delivery.StatusAsync(sent));
        Assert.Equal([sent.Id], delivery.Channel.HandedOver.Select(m => m.Id));
    }

    [Fact]
    public async Task A_reply_handed_over_before_STOP_stays_sent_when_its_attempt_is_repeated()
    {
        await using var delivery = await Delivery.CreateAsync(fixture);
        var reply = await delivery.QueueAsync("a");
        delivery.Channel.AfterHandOver = _ => throw new InvalidOperationException("the answer was lost");
        await delivery.RunAsync();
        Assert.Equal("Queued", await delivery.StatusAsync(reply));
        await delivery.ReceiveAsync("STOP");

        await delivery.RetryAsync(reply);

        Assert.Equal("Sent", await delivery.StatusAsync(reply));
        Assert.Single(delivery.Channel.HandedOver);
    }

    [Theory]
    [InlineData(false, "Failed")]
    [InlineData(true, "Sent")] // the hand-over worked, but every answer was lost
    public async Task A_reply_that_uses_every_attempt_gets_its_real_outcome(bool handsOver, string expected)
    {
        await using var delivery = await Delivery.CreateAsync(fixture);
        var reply = await delivery.QueueAsync("a");
        var next = await delivery.QueueAsync("b");
        void Break(OutboundMessage message)
        {
            if (message.Id == reply.Id)
            {
                throw new InvalidOperationException("broken");
            }
        }

        if (handsOver)
        {
            delivery.Channel.AfterHandOver = Break;
        }
        else
        {
            delivery.Channel.BeforeHandOver = (m, _) =>
            {
                Break(m);
                return Task.CompletedTask;
            };
        }

        await delivery.RunAsync();
        for (var attempt = 2; attempt <= JobPolicy.MaxAttempts; attempt++)
        {
            Assert.Equal("Queued", await delivery.StatusAsync(reply));
            Assert.Equal("Queued", await delivery.StatusAsync(next)); // held back, to keep the order
            await delivery.RetryAsync(reply);
        }

        await delivery.RetryAsync(reply); // the dead-letter step

        Assert.Equal(expected, await delivery.StatusAsync(reply));
        Assert.Equal("Dead", (await delivery.Jobs.ReadAsync(reply.JobId)).Status);
        Assert.True(await delivery.RunAsync());
        Assert.Equal("Sent", await delivery.StatusAsync(next)); // released
    }

    [Fact]
    public async Task Another_conversation_is_not_held_back()
    {
        await using var delivery = await Delivery.CreateAsync(fixture);
        var broken = await delivery.QueueAsync("a");
        delivery.Channel.BeforeHandOver = (m, _) =>
            m.Id == broken.Id ? throw new InvalidOperationException("broken") : Task.CompletedTask;
        await delivery.RunAsync();

        var other = await delivery.QueueAsync("b", "+15550199");
        Assert.True(await delivery.RunAsync());

        Assert.Equal("Sent", await delivery.StatusAsync(other));
        Assert.Equal("Queued", await delivery.StatusAsync(broken));
    }

    /// <summary>The lease runs out while the handler waits to read the contact, just before the check.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_handler_that_lost_its_lease_hands_nothing_over(bool isTakenOver)
    {
        await using var delivery = await Delivery.CreateAsync(fixture);
        var reply = await delivery.QueueAsync("a");
        await using var blocker = await fixture.OpenTenantTransactionAsync(delivery.Jobs.TenantId, Ct);
        // The attempt updates the reply's own row, before the lease check. A table lock would also stall other shops' tests.
        await blocker.ExecuteAsync($"SELECT 1 FROM messages WHERE id = '{reply.Id}' FOR UPDATE", Ct);

        var running = delivery.RunAsync();
        await fixture.WaitUntilBlockedByAsync(blocker, running, Ct);
        await delivery.Jobs.ExpireLeaseAsync(reply.JobId);
        if (isTakenOver)
        {
            Assert.NotNull(await delivery.Jobs.ClaimAsync());
        }

        await blocker.ExecuteAsync("ROLLBACK", Ct);
        await running;

        Assert.Empty(delivery.Channel.HandedOver);
        Assert.Equal("Queued", await delivery.StatusAsync(reply));
        Assert.Equal(isTakenOver ? "Running" : "Pending", (await delivery.Jobs.ReadAsync(reply.JobId)).Status);
    }

    [Fact]
    public async Task A_channel_that_does_not_answer_fails_the_attempt()
    {
        await using var delivery = await Delivery.CreateAsync(fixture);
        var reply = await delivery.QueueAsync("a");
        delivery.Channel.BeforeHandOver = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await delivery.RunAsync();

        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(20));
        Assert.Equal("Queued", await delivery.StatusAsync(reply));
        Assert.Equal(("Pending", 1), ((await delivery.Jobs.ReadAsync(reply.JobId)).Status, (await delivery.Jobs.ReadAsync(reply.JobId)).Attempts));
    }

    /// <summary>The handler and the channel share a scope, so this is the connection the handler would hold.</summary>
    [Fact]
    public async Task The_channel_is_called_with_no_transaction_and_no_connection_open()
    {
        var calls = new List<string>();
        await using var delivery = await Delivery.CreateAsync(fixture, addChannel: services =>
            services.AddScoped<IOutboundChannel>(p => new ProbingChannel(p.GetRequiredService<AppDbContext>(), calls)));
        var reply = await delivery.QueueAsync("a");
        await delivery.RunAsync(); // hands over

        await delivery.ReceiveAsync("STOP");
        await delivery.QueueAsync("b");
        await delivery.RunAsync(); // asks, before Blocked

        Assert.Equal("Sent", await delivery.StatusAsync(reply));
        Assert.Equal(["HandOver: none, Closed", "WasHandedOver: none, Closed"], calls);
    }

    [Fact]
    public async Task Deliveries_are_isolated_by_row_level_security_and_keys()
    {
        await using var a = await Delivery.CreateAsync(fixture, simulator: true);
        await using var b = await Delivery.CreateAsync(fixture, simulator: true);
        var reply = await a.QueueAsync("a");
        await a.RunAsync();

        Assert.Equal("1", await a.ReadAsync("SELECT count(*)::text FROM simulated_deliveries"));
        Assert.Equal("0", await b.ReadAsync("SELECT count(*)::text FROM simulated_deliveries"));
        await using var connection = await fixture.OpenTenantTransactionAsync(b.Jobs.TenantId, Ct);
        var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(
            $"INSERT INTO simulated_deliveries VALUES ('{b.Jobs.TenantId}', '{reply.Id}', now())", Ct));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    internal sealed record Queued(Guid Id, Guid JobId);

    private sealed class ProbingChannel(AppDbContext db, List<string> calls) : IOutboundChannel
    {
        public ChannelType Channel => ChannelType.Simulated;

        public ChannelCapabilities Capabilities { get; } = new(false, 2000, false);

        public Task HandOverAsync(OutboundMessage message, CancellationToken cancellationToken)
        {
            Record("HandOver");
            return Task.CompletedTask;
        }

        public Task<bool> WasHandedOverAsync(Guid messageId, CancellationToken cancellationToken)
        {
            Record("WasHandedOver");
            return Task.FromResult(false);
        }

        private void Record(string call) =>
            calls.Add($"{call}: {(db.Database.CurrentTransaction is null ? "none" : "open")}, {db.Database.GetDbConnection().State}");
    }

    internal sealed class ScriptedChannel : IOutboundChannel
    {
        private readonly ConcurrentQueue<OutboundMessage> _handedOver = new();

        public IReadOnlyCollection<OutboundMessage> HandedOver => _handedOver;

        public Func<OutboundMessage, CancellationToken, Task> BeforeHandOver { get; set; } = (_, _) => Task.CompletedTask;

        public Action<OutboundMessage> AfterHandOver { get; set; } = _ => { };

        public ChannelType Channel => ChannelType.Simulated;

        public ChannelCapabilities Capabilities { get; } = new(false, 2000, false);

        public async Task HandOverAsync(OutboundMessage message, CancellationToken cancellationToken)
        {
            await BeforeHandOver(message, cancellationToken);
            if (_handedOver.All(m => m.Id != message.Id))
            {
                _handedOver.Enqueue(message);
            }

            AfterHandOver(message);
        }

        public Task<bool> WasHandedOverAsync(Guid messageId, CancellationToken cancellationToken) =>
            Task.FromResult(_handedOver.Any(m => m.Id == messageId));
    }

    internal sealed class Delivery(IntegrationFixture fixture, JobHarness jobs, ScriptedChannel channel) : IAsyncDisposable
    {
        public const string Customer = "+15550100";

        public JobHarness Jobs => jobs;

        public ScriptedChannel Channel => channel;

        public static async Task<Delivery> CreateAsync(
            IntegrationFixture fixture, bool simulator = false, Action<IServiceCollection>? addChannel = null)
        {
            var channel = new ScriptedChannel();
            var jobs = await JobHarness.CreateAsync(fixture, addHandler: (services, kind) =>
            {
                services.AddScoped<ContactConsent>();
                services.AddScoped<IShopStatus, ShopStatus>();
                if (addChannel is not null)
                {
                    addChannel(services);
                }
                else if (simulator)
                {
                    services.AddScoped<IOutboundChannel, SimulatedChannel>();
                }
                else
                {
                    services.AddSingleton<IOutboundChannel>(channel);
                }

                services.AddJobHandler<DeliverReply>(kind);
            });
            return new Delivery(fixture, jobs, channel);
        }

        public async Task ReceiveAsync(string text, string from = Customer)
        {
            await using var scope = fixture.Api.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SnapFix.Api.Infrastructure.Tenancy.TenantContext>().Set(jobs.TenantId);
            var result = await scope.ServiceProvider.GetRequiredService<IngestInboundMessage>().HandleAsync(
                new InboundMessage(
                    ChannelType.Simulated, $"{Guid.NewGuid()}", from, $"sim-{jobs.TenantId}", text, DateTimeOffset.UtcNow, []),
                Ct);
            Assert.Equal(IngestOutcome.Stored, result.Outcome);
        }

        /// <summary>As saving a reply does, but with a job that only this test's runner takes.</summary>
        public async Task<Queued> QueueAsync(string text, string to = Customer)
        {
            await ReceiveAsync("Hi", to);
            var id = Guid.NewGuid();
            var conversation = Guid.Parse(await ReadAsync(
                $"SELECT c.id::text FROM conversations c JOIN customer_contacts k ON k.id = c.contact_id WHERE k.address = '{to}'"));
            await using (var connection = await fixture.OpenTenantTransactionAsync(jobs.TenantId, Ct))
            {
                await connection.ExecuteAsync(
                    $"""
                    INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, origin, client_message_id, sender_user_id, status, text, received_at)
                    VALUES ('{id}', '{jobs.TenantId}', '{conversation}', 'Simulated', 'Outbound', 'Staff', gen_random_uuid(), gen_random_uuid(), 'Queued', '{text}', now())
                    """,
                    Ct);
                await connection.ExecuteAsync("COMMIT", Ct);
            }

            return new Queued(id, await jobs.EnqueueAsync(orderingKey: conversation, subjectId: id));
        }

        public Task<bool> RunAsync() => jobs.Runner.RunNextAsync(Ct);

        public async Task RetryAsync(Queued reply)
        {
            await jobs.MakeDueAsync(reply.JobId);
            Assert.True(await RunAsync());
        }

        public Task<string> StatusAsync(Queued reply) => ReadAsync($"SELECT status FROM messages WHERE id = '{reply.Id}'");

        public Task<string> ReadAsync(string sql) => fixture.ReadAsTenantAsync(jobs.TenantId, sql, Ct);

        public ValueTask DisposeAsync() => jobs.DisposeAsync();
    }
}
