using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Shops;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Conversations;

/// <summary>Ingestion against real PostgreSQL, as the app role. Each test has shops of its own.</summary>
public sealed class IngestInboundMessageTests(IntegrationFixture fixture)
{
    private const string Alice = "+15550100";
    private const string Bob = "+15550101";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_first_message_creates_everything_and_a_second_joins_the_conversation()
    {
        var shop = await NewShopAsync();

        var first = await IngestAsync(shop, "1", "  My screen is cracked\n");
        var second = await IngestAsync(shop, "2", "Hello?");

        Assert.Equal(IngestOutcome.Stored, first.Outcome);
        Assert.NotEqual(first.MessageId, second.MessageId);
        Assert.Equal("1/1/1/2", await CountsAsync(shop));
        Assert.Equal(
            "  My screen is cracked\n|Hello?",
            await ReadAsync(shop, "SELECT string_agg(text, '|' ORDER BY sequence) FROM messages"));
    }

    [Fact]
    public async Task Last_activity_never_moves_back()
    {
        var shop = await NewShopAsync();
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.FromHours(2));

        await IngestAsync(shop, "1", "b", at: now);
        await IngestAsync(shop, "2", "a", at: now.AddHours(-1));
        Assert.Equal("2026-12-03 10:00", await LastActivityAsync());

        await IngestAsync(shop, "3", "c", at: now.AddHours(1));
        Assert.Equal("2026-12-03 11:00", await LastActivityAsync());

        Task<string> LastActivityAsync() => ReadAsync(
            shop, "SELECT to_char(last_activity_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI') FROM conversations");
    }

    [Fact]
    public async Task A_repeated_message_returns_the_first_and_changes_nothing()
    {
        var shop = await NewShopAsync();
        var first = await IngestAsync(shop, "1", "original");

        var again = await IngestAsync(shop, "1", "different");

        Assert.Equal(new IngestResult(IngestOutcome.Duplicate, first.MessageId), again);
        Assert.Equal("original", await ReadAsync(shop, "SELECT string_agg(text, '|') FROM messages"));
    }

    [Fact]
    public async Task A_reused_provider_ID_does_not_lead_to_another_contacts_message()
    {
        var shop = await NewShopAsync();
        await IngestAsync(shop, "1", "Alice's private text");

        var bob = await IngestAsync(shop, "1", "STOP", Bob);

        Assert.Equal(new IngestResult(IngestOutcome.Duplicate), bob); // no ID, and a result has no content
        Assert.Equal("1/1/1/1", await CountsAsync(shop));
        Assert.Equal("", await ConsentAsync(shop));
    }

    [Fact]
    public async Task Provider_IDs_are_case_sensitive_and_belong_to_one_shop()
    {
        var a = await NewShopAsync();
        var b = await NewShopAsync();

        Assert.Equal(IngestOutcome.Stored, (await IngestAsync(a, "id", "x")).Outcome);
        Assert.Equal(IngestOutcome.Stored, (await IngestAsync(a, "ID", "x")).Outcome);
        Assert.Equal(IngestOutcome.Stored, (await IngestAsync(b, "id", "x")).Outcome);
        Assert.Equal("1/1/1/2", await CountsAsync(a));
        Assert.Equal("1/1/1/1", await CountsAsync(b));
    }

    [Theory]
    [InlineData(Alice)]
    [InlineData(Bob)]
    public async Task The_loser_of_a_simultaneous_duplicate_leaves_nothing_and_returns_the_winner(string loser)
    {
        var shop = await NewShopAsync();
        await IngestAsync(shop, "earlier", "hi");

        // Alice's winning message, not yet committed. Her contact is not locked, so the loser reaches the insert.
        await using var winner = await fixture.OpenTenantTransactionAsync(shop, Ct);
        var winnerId = Guid.CreateVersion7();
        await winner.ExecuteAsync(
            $"""
            INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, text, received_at)
            SELECT '{winnerId}', tenant_id, id, 'Simulated', 'Inbound', 'same', 'winner', now() FROM conversations
            """, Ct);
        var losing = IngestAsync(shop, "same", "STOP", loser, at: DateTimeOffset.UtcNow.AddDays(1));
        await fixture.WaitUntilBlockedByAsync(winner, losing, Ct);
        await winner.ExecuteAsync("COMMIT", Ct);

        Assert.Equal(new IngestResult(IngestOutcome.Duplicate, loser == Alice ? winnerId : null), await losing);
        Assert.Equal("1/1/1/2", await CountsAsync(shop));
        Assert.Equal("", await ConsentAsync(shop));
        Assert.Equal("true", await ReadAsync(shop, "SELECT (last_activity_at < now() + interval '1 hour')::text FROM conversations"));
    }

    [Fact]
    public async Task Simultaneous_first_messages_leave_one_customer_and_contact()
    {
        for (var round = 0; round < 5; round++)
        {
            var shop = await NewShopAsync();

            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => IngestAsync(shop, $"{i}", "hi")));

            Assert.All(results, r => Assert.Equal(IngestOutcome.Stored, r.Outcome));
            Assert.Equal("1/1/1/8", await CountsAsync(shop));
        }
    }

    [Fact]
    public async Task Simultaneous_duplicates_give_one_message()
    {
        var shop = await NewShopAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => IngestAsync(shop, "same", "hi")));

        Assert.Single(results, r => r.Outcome == IngestOutcome.Stored);
        Assert.Single(results.Select(r => r.MessageId).Distinct());
        Assert.Equal("1/1/1/1", await CountsAsync(shop));
    }

    [Fact]
    public async Task A_message_waits_for_its_contact_before_touching_the_conversation()
    {
        var shop = await NewShopAsync();
        await IngestAsync(shop, "1", "hi");
        await using var holder = await fixture.OpenTenantTransactionAsync(shop, Ct);
        await holder.ExecuteAsync("SELECT 1 FROM customer_contacts FOR UPDATE", Ct);

        // If they did not take turns, both would see "not opted out".
        var waiting = Task.WhenAll(IngestAsync(shop, "2", "STOP"), IngestAsync(shop, "3", "STOP"));
        await fixture.WaitUntilBlockedByAsync(holder, waiting, Ct);
        await using (var other = await fixture.OpenTenantTransactionAsync(shop, Ct))
        {
            await other.ExecuteAsync("SELECT 1 FROM conversations FOR UPDATE NOWAIT", Ct);
        }

        await holder.ExecuteAsync("ROLLBACK", Ct);
        await waiting;

        Assert.Equal("1/1/1/3", await CountsAsync(shop));
        Assert.Equal("OptedOut", await ConsentAsync(shop));
    }

    [Fact]
    public async Task Unknown_and_other_shops_endpoints_look_the_same_and_store_nothing()
    {
        var a = await NewShopAsync();
        var b = await NewShopAsync();
        string[] addresses = [$"sim-{Guid.NewGuid()}", $"sim-{b}", $"SIM-{a}", $"sim-{a} ", "", "sim-\0"];

        foreach (var to in addresses)
        {
            Assert.Equal(new IngestResult(IngestOutcome.UnknownEndpoint), await IngestAsync(a, "1", "hi", to: to));
        }

        Assert.Equal("0/0/0/0", await CountsAsync(a));
        Assert.Equal("0/0/0/0", await CountsAsync(b));
    }

    [Fact]
    public async Task Without_a_tenant_nothing_is_ingested()
    {
        var shop = await NewShopAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => IngestAsync(null, "1", "hi", to: $"sim-{shop}"));

        Assert.Equal("0/0/0/0", await CountsAsync(shop));
    }

    [Fact]
    public async Task An_open_transaction_is_refused()
    {
        var shop = await NewShopAsync();
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(shop);
        await using var transaction = await scope.ServiceProvider.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IngestInboundMessage>()
                .HandleAsync(NewMessage("1", "hi", Alice, $"sim-{shop}"), Ct));
    }

    [Fact]
    public async Task An_invalid_message_stores_nothing()
    {
        var shop = await NewShopAsync();

        var result = await IngestAsync(shop, "", " ", "555");

        Assert.Equal(IngestOutcome.Invalid, result.Outcome);
        Assert.Equal(["from", "providerMessageId", "text"], result.Errors!.Keys.Order());
        Assert.Equal("0/0/0/0", await CountsAsync(shop));
    }

    [Fact]
    public async Task Consent_records_changes_only_and_a_replay_changes_nothing()
    {
        var shop = await NewShopAsync();

        await IngestAsync(shop, "1", "START"); // with no events a contact is not opted out, so nothing changes
        Assert.Equal("", await ConsentAsync(shop));
        await IngestAsync(shop, "2", " stop ");
        await IngestAsync(shop, "3", "UNSUBSCRIBE");
        Assert.Equal("OptedOut", await ConsentAsync(shop));
        await IngestAsync(shop, "4", "Start");
        await IngestAsync(shop, "2", "STOP");
        Assert.Equal("OptedOut,OptedIn", await ConsentAsync(shop));
        await IngestAsync(shop, "5", "STOPALL");

        Assert.Equal("OptedOut,OptedIn,OptedOut", await ConsentAsync(shop));
        Assert.Equal("1/1/1/5", await CountsAsync(shop)); // keyword messages are stored like any other
        Assert.Equal("2,4,5", await ReadAsync(shop, """
            SELECT string_agg(m.provider_message_id, ',' ORDER BY e.sequence)
            FROM consent_events e JOIN messages m ON m.id = e.message_id WHERE e.locale = 'de-DE'
            """));
    }

    [Fact]
    public async Task One_contacts_opt_out_does_not_affect_another()
    {
        var shop = await NewShopAsync();

        await IngestAsync(shop, "1", "STOP", Alice);
        await IngestAsync(shop, "2", "START", Bob);
        await IngestAsync(shop, "3", "STOP", Bob);

        Assert.Equal($"{Alice} OptedOut,{Bob} OptedOut", await ReadAsync(shop, """
            SELECT string_agg(c.address || ' ' || e.change, ',' ORDER BY e.sequence)
            FROM consent_events e JOIN customer_contacts c ON c.id = e.contact_id
            """));
    }

    [Theory]
    [InlineData("UPDATE consent_events SET change = 'OptedIn'")]
    [InlineData("DELETE FROM consent_events")]
    public async Task Consent_events_are_append_only(string sql)
    {
        var shop = await NewShopAsync();
        await IngestAsync(shop, "1", "STOP");

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(shop, sql));

        Assert.Contains("append-only", error.MessageText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("customers")]
    [InlineData("customer_contacts")]
    [InlineData("conversations")]
    [InlineData("messages")]
    [InlineData("consent_events")]
    public async Task Another_shop_sees_nothing(string table)
    {
        var a = await NewShopAsync();
        var b = await NewShopAsync();
        await IngestAsync(a, "1", "STOP");

        Assert.Equal("1", await ReadAsync(a, $"SELECT count(*)::text FROM {table}"));
        Assert.Equal("0", await ReadAsync(b, $"SELECT count(*)::text FROM {table}"));
    }

    [Theory]
    [InlineData("INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address) VALUES (gen_random_uuid(), '{b}', '{customer}', 'Simulated', '+15550109')")]
    [InlineData("INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at) VALUES (gen_random_uuid(), '{b}', '{contact}', now())")]
    [InlineData("INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, text, received_at) VALUES (gen_random_uuid(), '{b}', '{conversation}', 'Simulated', 'Inbound', 'x', 'x', now())")]
    [InlineData("INSERT INTO consent_events (id, tenant_id, contact_id, message_id, change, locale, occurred_at) VALUES (gen_random_uuid(), '{b}', '{contact}', '{message}', 'OptedOut', 'en', now())")]
    public async Task References_to_another_shops_rows_are_refused(string sql)
    {
        var a = await NewShopAsync();
        var b = await NewShopAsync();
        await IngestAsync(a, "1", "hi");
        var ids = (await ReadAsync(a, """
            SELECT cu.id || ',' || cc.id || ',' || co.id || ',' || m.id
            FROM customers cu, customer_contacts cc, conversations co, messages m
            """)).Split(',');

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(b, sql
            .Replace("{b}", $"{b}", StringComparison.Ordinal)
            .Replace("{customer}", ids[0], StringComparison.Ordinal)
            .Replace("{contact}", ids[1], StringComparison.Ordinal)
            .Replace("{conversation}", ids[2], StringComparison.Ordinal)
            .Replace("{message}", ids[3], StringComparison.Ordinal)));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    [Theory]
    [InlineData("INSERT INTO channel_endpoints (id, tenant_id, channel, address) VALUES (gen_random_uuid(), '{0}', 'Sms', 'x-{0}')", "ck_channel_endpoints_channel")]
    [InlineData("UPDATE messages SET channel = 'Sms'", "ck_messages_channel")]
    [InlineData("UPDATE customer_contacts SET channel = 'Sms'", "ck_customer_contacts_channel")]
    [InlineData("UPDATE customer_contacts SET address = '+0123'", "ck_customer_contacts_address")]
    [InlineData("UPDATE customer_contacts SET address = E'+123\\n'", "ck_customer_contacts_address")]
    public async Task The_database_refuses_other_channels_and_malformed_addresses(string sql, string constraint)
    {
        var shop = await NewShopAsync();
        await IngestAsync(shop, "1", "hi");

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(shop, sql.Replace("{0}", $"{shop}", StringComparison.Ordinal)));

        Assert.Equal(constraint, error.ConstraintName);
    }

    [Fact]
    public async Task Text_and_addresses_reach_neither_the_logs_nor_the_jobs()
    {
        var logs = new RecordingLogs();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(IntegrationFixture.StorageSettings).Build();
        var services = new ServiceCollection();
        services.AddJobs(configuration);
        services.AddBlobStorage(configuration);
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddDbContext<AppDbContext>(o => AppDbContext.Configure(o, fixture.AppConnectionString()));
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<TenantUnitOfWork>();
        services.AddScoped<IShopLocaleReader, ShopLocaleReader>();
        services.AddScoped<IShopStatus, ShopStatus>();
        services.AddConversationsModule();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var shop = await NewShopAsync();

        await IngestAsync(shop, "1", "secret-text", services: provider);
        await IngestAsync(shop, "1", "secret-text", services: provider);
        await IngestAsync(shop, "2", "secret-text", "secret-sender", services: provider);

        Assert.Contains(logs.Lines, l => l.Contains("INSERT INTO messages", StringComparison.Ordinal)); // it does record
        Assert.DoesNotContain(logs.Lines, l =>
            l.Contains("secret", StringComparison.Ordinal) || l.Contains(Alice, StringComparison.Ordinal));
        Assert.Equal("0", await ReadAsync(shop, $"SELECT count(*)::text FROM jobs WHERE tenant_id = '{shop}'"));
    }

    private async Task<Guid> NewShopAsync() => (await TestShop.CreateAsync(fixture.Api.Services, Ct)).TenantId;

    private async Task<IngestResult> IngestAsync(
        Guid? tenant, string id, string text, string from = Alice, string? to = null, DateTimeOffset? at = null,
        IServiceProvider? services = null)
    {
        await using var scope = (services ?? fixture.Api.Services).CreateAsyncScope();
        if (tenant is { } tenantId)
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
        }

        return await scope.ServiceProvider.GetRequiredService<IngestInboundMessage>()
            .HandleAsync(NewMessage(id, text, from, to ?? $"sim-{tenant}", at), Ct);
    }

    private static InboundMessage NewMessage(string id, string text, string from, string to, DateTimeOffset? at = null) =>
        new(ChannelType.Simulated, id, from, to, text, at ?? DateTimeOffset.UtcNow, Photos: []);

    private Task<string> ReadAsync(Guid shop, string sql) => fixture.ReadAsTenantAsync(shop, sql, Ct);

    private Task<string> CountsAsync(Guid shop) => ReadAsync(shop, """
        SELECT (SELECT count(*) FROM customers) || '/' || (SELECT count(*) FROM customer_contacts)
          || '/' || (SELECT count(*) FROM conversations) || '/' || (SELECT count(*) FROM messages)
        """);

    private Task<string> ConsentAsync(Guid shop) =>
        ReadAsync(shop, "SELECT COALESCE(string_agg(change, ',' ORDER BY sequence), '') FROM consent_events");

    private async Task ExecuteAsync(Guid shop, string sql)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(shop, Ct);
        await connection.ExecuteAsync(sql, Ct);
    }

    private sealed class RecordingLogs : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
