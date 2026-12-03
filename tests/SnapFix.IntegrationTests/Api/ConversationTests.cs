using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>The inbox through the real API, whose own job runner delivers the replies.</summary>
public sealed class ConversationTests(IntegrationFixture fixture)
{
    private const string Alice = "+15550100";
    private const string Bob = "+15550101";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Staff_and_owners_read_the_inbox_and_reply_and_the_customer_receives_it()
    {
        var shop = await NewShopAsync();
        await ReceiveAsync(shop, Alice, "My screen is cracked");
        foreach (var email in new[] { shop.OwnerEmail, await shop.AddStaffAsync(fixture.Api.Services) })
        {
            using var client = fixture.Api.CreateApiClient();
            await client.SignInAsync(email, shop.OwnerPassword, Ct);
            var summary = Assert.Single((await ListAsync(client)).Items);
            Assert.Equal((Alice, false), (summary.ContactAddress, summary.IsOptedOut));

            var sent = await ReplyAsync(client, summary.Id, Guid.NewGuid(), $"Hello from {email}");
            Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
            var id = (await sent.Content.ReadFromJsonAsync<ReplyResponse>(Ct))!.MessageId;
            await WaitForAsync(async () => (await MessagesAsync(client, summary.Id)).Items[0].Status == "Sent");

            var page = await MessagesAsync(client, summary.Id);
            Assert.Equal((id, "Outbound", $"Hello from {email}"), (page.Items[0].Id, page.Items[0].Direction, page.Items[0].Text));
            Assert.Equal(("Inbound", "My screen is cracked", null), (page.Items[^1].Direction, page.Items[^1].Text, page.Items[^1].Status));
            var preview = (await ListAsync(client)).Items[0].LatestMessage!;
            Assert.Equal(("Outbound", "Sent"), (preview.Direction, preview.Status));
            var contact = Assert.Single((await client.Http.GetFromJsonAsync<List<SimulatorContactResponse>>("/api/simulator/contacts", Ct))!);
            var deliveries = (await client.Http.GetFromJsonAsync<List<SimulatorDeliveryResponse>>(
                $"/api/simulator/contacts/{contact.Id}/deliveries", Ct))!;
            Assert.Equal((id, $"Hello from {email}"), (deliveries[0].MessageId, deliveries[0].Text));
        }
    }

    [Fact]
    public async Task Everything_needs_a_sign_in_and_the_right_shop()
    {
        var a = await NewShopAsync();
        var b = await NewShopAsync();
        await ReceiveAsync(a, Alice, "Hi");
        using var owner = await SignInAsync(a);
        using var other = await SignInAsync(b);
        using var anonymous = fixture.Api.CreateApiClient();
        await anonymous.RefreshAntiforgeryTokenAsync(Ct);
        var id = (await ListAsync(owner)).Items[0].Id;
        var contact = (await owner.Http.GetFromJsonAsync<List<SimulatorContactResponse>>("/api/simulator/contacts", Ct))![0].Id;

        Assert.Empty((await ListAsync(other)).Items);
        Assert.Empty((await other.Http.GetFromJsonAsync<List<SimulatorContactResponse>>("/api/simulator/contacts", Ct))!);
        Assert.Equal([$"sim-{b.TenantId}"], (await other.Http.GetFromJsonAsync<List<SimulatorEndpointResponse>>("/api/simulator/endpoints", Ct))!.Select(e => e.Address));
        foreach (var path in new[] { $"/api/conversations/{id}/messages", $"/api/simulator/contacts/{contact}/deliveries" })
        {
            Assert.Equal(HttpStatusCode.OK, await GetAsync(owner, path));
            Assert.Equal(HttpStatusCode.NotFound, await GetAsync(other, path));
        }

        foreach (var path in new[] { "/api/conversations", $"/api/conversations/{id}/messages", "/api/simulator/endpoints", "/api/simulator/contacts", $"/api/simulator/contacts/{contact}/deliveries" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync(anonymous, path));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await ReplyAsync(other, id, Guid.NewGuid(), "x")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReplyAsync(anonymous, id, Guid.NewGuid(), "x")).StatusCode);
        Assert.Equal("0", await fixture.ReadAsTenantAsync(a.TenantId, "SELECT count(*)::text FROM messages WHERE direction = 'Outbound'", Ct));
    }

    [Fact]
    public async Task Repeating_a_reply_sends_it_once_and_its_ID_cannot_mean_another_reply()
    {
        var shop = await NewShopAsync();
        await ReceiveAsync(shop, Alice, "Hi");
        await ReceiveAsync(shop, Bob, "Hi");
        using var client = await SignInAsync(shop);
        var conversations = (await ListAsync(client)).Items;
        var alice = conversations.Single(c => c.ContactAddress == Alice).Id;
        var bob = conversations.Single(c => c.ContactAddress == Bob).Id;
        var id = Guid.NewGuid();

        var first = await ReplyAsync(client, alice, id, "one");
        var simultaneous = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ReplyAsync(client, alice, id, "one")));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.All(simultaneous, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Single((await Task.WhenAll(simultaneous.Append(first).Select(r => r.Content.ReadAsStringAsync(Ct)))).Distinct());
        await AssertProblemAsync(await ReplyAsync(client, alice, id, "two"), ProblemTypes.ReplyIdReused);
        await AssertProblemAsync(await ReplyAsync(client, bob, id, "one"), ProblemTypes.ReplyIdReused);

        // The same ID in another shop is another reply.
        var otherShop = await NewShopAsync();
        await ReceiveAsync(otherShop, Alice, "Hi");
        using var other = await SignInAsync(otherShop);
        Assert.Equal(HttpStatusCode.Created, (await ReplyAsync(other, (await ListAsync(other)).Items[0].Id, id, "one")).StatusCode);

        // Even after an opt-out, because it is not a new reply.
        await ReceiveAsync(shop, Alice, "STOP");
        Assert.Equal(HttpStatusCode.OK, (await ReplyAsync(client, alice, id, "one")).StatusCode);
        Assert.Equal("1", await fixture.ReadAsTenantAsync(shop.TenantId, "SELECT count(*)::text FROM messages WHERE direction = 'Outbound'", Ct));
    }

    [Fact]
    public async Task The_same_ID_at_once_in_two_conversations_is_saved_once()
    {
        var shop = await NewShopAsync();
        await ReceiveAsync(shop, Alice, "Hi");
        await ReceiveAsync(shop, Bob, "Hi");
        using var client = await SignInAsync(shop);
        var conversations = (await ListAsync(client)).Items;
        for (var i = 0; i < 5; i++)
        {
            var id = Guid.NewGuid();
            var results = await Task.WhenAll(conversations.Select(c => ReplyAsync(client, c.Id, id, "x")));
            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        }
    }

    [Fact]
    public async Task Simultaneous_replies_are_delivered_in_the_order_they_were_saved()
    {
        var shop = await NewShopAsync();
        await ReceiveAsync(shop, Alice, "Hi");
        using var client = await SignInAsync(shop);
        var conversation = (await ListAsync(client)).Items[0].Id;

        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => ReplyAsync(client, conversation, Guid.NewGuid(), $"{i}")));
        await WaitForAsync(async () => (await MessagesAsync(client, conversation)).Items.Count(m => m.Status == "Sent") == 8);

        Assert.Equal("true", await fixture.ReadAsTenantAsync(
            shop.TenantId,
            """
            SELECT (array_agg(m.id ORDER BY m.sequence) = array_agg(m.id ORDER BY d.delivered_at)
                AND array_agg(m.id ORDER BY m.sequence) = array_agg(m.id ORDER BY j.sequence))::text
            FROM messages m JOIN simulated_deliveries d ON d.message_id = m.id JOIN jobs j ON j.subject_id = m.id
            """,
            Ct));
    }

    /// <summary>A reply holds the contact's lock until it commits, so a STOP cannot slip between its check and its saving.</summary>
    [Fact]
    public async Task Saving_a_reply_waits_for_a_STOP_that_is_being_stored()
    {
        var shop = await NewShopAsync();
        await ReceiveAsync(shop, Alice, "Hi");
        using var client = await SignInAsync(shop);
        var conversation = (await ListAsync(client)).Items[0].Id;
        await using var storing = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await storing.ExecuteAsync("SELECT 1 FROM customer_contacts FOR UPDATE", Ct);

        var replying = ReplyAsync(client, conversation, Guid.NewGuid(), "x");
        await fixture.WaitUntilBlockedByAsync(storing, replying, Ct);
        await storing.ExecuteAsync(
            """
            INSERT INTO consent_events (id, tenant_id, contact_id, message_id, change, locale, occurred_at)
            SELECT gen_random_uuid(), m.tenant_id, c.contact_id, m.id, 'OptedOut', 'en-US', now()
            FROM messages m JOIN conversations c ON c.id = m.conversation_id
            """,
            Ct);
        await storing.ExecuteAsync("COMMIT", Ct);

        await AssertProblemAsync(await replying, ProblemTypes.ContactOptedOut);
    }

    [Fact]
    public async Task An_opted_out_customer_gets_no_reply_until_they_opt_in()
    {
        var shop = await NewShopAsync();
        await ReceiveAsync(shop, Alice, "Hi");
        await ReceiveAsync(shop, Bob, "Hi");
        await ReceiveAsync(shop, Alice, "stop");
        using var client = await SignInAsync(shop);
        var conversations = (await ListAsync(client)).Items;
        var alice = conversations.Single(c => c.ContactAddress == Alice);
        var bob = conversations.Single(c => c.ContactAddress == Bob);

        Assert.Equal((true, false), (alice.IsOptedOut, bob.IsOptedOut));
        Assert.True((await MessagesAsync(client, alice.Id)).IsOptedOut);
        await AssertProblemAsync(await ReplyAsync(client, alice.Id, Guid.NewGuid(), "x"), ProblemTypes.ContactOptedOut);
        Assert.Equal(HttpStatusCode.Created, (await ReplyAsync(client, bob.Id, Guid.NewGuid(), "x")).StatusCode);

        await ReceiveAsync(shop, Alice, "START");
        Assert.Equal(HttpStatusCode.Created, (await ReplyAsync(client, alice.Id, Guid.NewGuid(), "x")).StatusCode);
    }

    [Fact]
    public async Task Replies_need_an_ID_and_text_within_the_limit()
    {
        var shop = await NewShopAsync();
        await ReceiveAsync(shop, Alice, "Hi");
        using var client = await SignInAsync(shop);
        var conversation = (await ListAsync(client)).Items[0].Id;
        foreach (var text in new[] { null, "", " \n", new string('x', 2001), "a\0" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await ReplyAsync(client, conversation, Guid.NewGuid(), text)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await ReplyAsync(client, conversation, Guid.Empty, "x")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ReplyAsync(client, conversation, Guid.NewGuid(), new string('x', 2000))).StatusCode);
    }

    [Theory]
    [InlineData(29, 1)]
    [InlineData(30, 1)]
    [InlineData(31, 2)]
    [InlineData(61, 3)]
    public async Task Conversations_come_30_to_a_page_newest_first_even_at_the_same_time(int count, int pages)
    {
        var shop = await NewShopAsync();
        for (var i = 0; i < count; i++)
        {
            await ReceiveAsync(shop, $"+1555{i + 1000}", "Hi");
        }

        // Every third activity is at the same time, so the ID must decide.
        await using (var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct))
        {
            await connection.ExecuteAsync(
                "UPDATE conversations SET last_activity_at = '2026-12-03T12:00:00.123456Z'::timestamptz + (hashtext(id::text) % 3) * interval '1 microsecond'", Ct);
            await connection.ExecuteAsync("COMMIT", Ct);
        }

        using var client = await SignInAsync(shop);
        var ids = new List<Guid>();
        string? cursor = null;
        var read = 0;
        do
        {
            var page = await ListAsync(client, cursor);
            Assert.InRange(page.Items.Count, 1, 30);
            ids.AddRange(page.Items.Select(i => i.Id));
            cursor = page.NextCursor;
            read++;
        }
        while (cursor is not null);

        Assert.Equal(pages, read);
        Assert.Equal(
            await fixture.ReadAsTenantAsync(shop.TenantId, "SELECT string_agg(id::text, ',' ORDER BY last_activity_at DESC, id DESC) FROM conversations", Ct),
            string.Join(',', ids));
    }

    [Theory]
    [InlineData(50, 1)]
    [InlineData(51, 2)]
    public async Task Messages_come_50_to_a_page_newest_first(int count, int pages)
    {
        var shop = await NewShopAsync();
        for (var i = 1; i <= count; i++)
        {
            await ReceiveAsync(shop, Alice, $"{i}");
        }

        using var client = await SignInAsync(shop);
        var conversation = (await ListAsync(client)).Items[0].Id;
        var first = await MessagesAsync(client, conversation);
        var texts = first.Items.Select(m => m.Text).ToList();
        Assert.Equal(50, texts.Count);
        Assert.Equal(pages == 2, first.NextCursor is not null);
        if (first.NextCursor is not null)
        {
            var second = await MessagesAsync(client, conversation, first.NextCursor);
            Assert.Null(second.NextCursor);
            texts.AddRange(second.Items.Select(m => m.Text));
        }

        Assert.Equal(Enumerable.Range(1, count).Reverse().Select(i => $"{i}"), texts);
    }

    [Fact]
    public async Task Malformed_cursors_are_refused()
    {
        var shop = await NewShopAsync();
        await ReceiveAsync(shop, Alice, "Hi");
        using var client = await SignInAsync(shop);
        var conversation = (await ListAsync(client)).Items[0].Id;
        string[] bad =
        [
            "", "x", "!!", "a b", "AAAA=", new string('A', 4000), "%00", "..%2F", "1.2.3",
            Text("-1"), Text(" 1"), Text("01"), Text("99999999999999999999"), Text("1.2"), Text($"-1.{Guid.NewGuid():N}"),
            Text($"{long.MaxValue}.{Guid.NewGuid():N}"), Text($"1.{Guid.NewGuid():N}.1"), Text($"1.{Guid.NewGuid()}"), Text("' OR 1=1 --"),
        ];

        foreach (var cursor in bad)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await GetAsync(client, $"/api/conversations?cursor={cursor}"));
            Assert.Equal(HttpStatusCode.BadRequest, await GetAsync(client, $"/api/conversations/{conversation}/messages?cursor={cursor}"));
        }

        // Each list refuses the other's, and a repeated parameter.
        var conversationCursor = PageCursor.Encode(DateTimeOffset.UtcNow, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, await GetAsync(client, $"/api/conversations?cursor={PageCursor.Encode(5)}"));
        Assert.Equal(HttpStatusCode.BadRequest, await GetAsync(client, $"/api/conversations/{conversation}/messages?cursor={conversationCursor}"));
        Assert.Equal(HttpStatusCode.BadRequest, await GetAsync(client, $"/api/conversations?cursor={conversationCursor}&cursor={conversationCursor}"));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(client, $"/api/conversations?cursor={conversationCursor}"));

        static string Text(string value) => System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.ASCII.GetBytes(value));
    }

    [Fact]
    public async Task A_cursor_from_another_shop_shows_only_the_own_shop()
    {
        var a = await NewShopAsync();
        var b = await NewShopAsync();
        await ReceiveAsync(a, Alice, "a");
        await ReceiveAsync(b, Bob, "b");
        using var client = await SignInAsync(a);

        var page = await ListAsync(client, PageCursor.Encode(DateTimeOffset.UtcNow.AddDays(1), Guid.NewGuid()));

        Assert.Equal([Alice], page.Items.Select(i => i.ContactAddress));
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, string type)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(type, problem.GetProperty("type").GetString());
    }

    private static async Task<HttpStatusCode> GetAsync(ApiClient client, string path)
    {
        using var response = await client.Http.GetAsync(path, Ct);
        return response.StatusCode;
    }

    private static async Task<ConversationPage> ListAsync(ApiClient client, string? cursor = null) =>
        (await client.Http.GetFromJsonAsync<ConversationPage>($"/api/conversations{(cursor is null ? "" : $"?cursor={cursor}")}", Ct))!;

    private static async Task<MessagePage> MessagesAsync(ApiClient client, Guid conversation, string? cursor = null) =>
        (await client.Http.GetFromJsonAsync<MessagePage>(
            $"/api/conversations/{conversation}/messages{(cursor is null ? "" : $"?cursor={cursor}")}", Ct))!;

    private static Task<HttpResponseMessage> ReplyAsync(ApiClient client, Guid conversation, Guid id, string? text) =>
        client.Http.PostAsJsonAsync($"/api/conversations/{conversation}/replies", new ReplyRequest(id, text), Ct);

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail("It never happened.");
    }

    private Task<TestShop> NewShopAsync() => TestShop.CreateAsync(fixture.Api.Services, Ct);

    private async Task<ApiClient> SignInAsync(TestShop shop)
    {
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return client;
    }

    private async Task ReceiveAsync(TestShop shop, string from, string text)
    {
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(shop.TenantId);
        var result = await scope.ServiceProvider.GetRequiredService<IngestInboundMessage>().HandleAsync(
            new InboundMessage(ChannelType.Simulated, $"{Guid.NewGuid()}", from, $"sim-{shop.TenantId}", text, DateTimeOffset.UtcNow, []), Ct);
        Assert.Equal(IngestOutcome.Stored, result.Outcome);
    }
}
