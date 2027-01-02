using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Inventory;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Inventory.Domain;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// A receipt, a count or a write-off is recorded once, however often its form is sent (ADR 0027, C1). Someone whose answer was lost
/// presses the button again, and the stock must not change twice.
/// </summary>
public sealed class StockSubmissionTests(IntegrationFixture fixture)
{
    /// <summary>The longest a request may take once the lock it waited for is free.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("receipt", 15)]
    [InlineData("count-up", 15)]
    [InlineData("count-down", 5)]
    [InlineData("write-off", 5)]
    public async Task The_same_entry_sent_again_returns_the_stock_and_changes_nothing(string kind, int onHand)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("ONCE-1", (10, 2m));
        var entry = Guid.NewGuid();

        Assert.Equal(onHand, await OnHandAsync(await SendAsync(shop, kind, entry, part, 5)));
        await shop.SettleFillsAsync();
        var saved = await shop.StateAsync();

        // The stock, its value, the history and the fills all stay as they were.
        Assert.Equal(onHand, await OnHandAsync(await SendAsync(shop, kind, entry, part, 5)));
        Assert.Equal(saved, await shop.StateAsync());

        // A new form with the same amounts is a new entry.
        Assert.NotEqual(onHand, await OnHandAsync(await SendAsync(shop, kind, Guid.NewGuid(), part, 5)));
        Assert.Equal(3, (await shop.MovementsAsync(part)).Count);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_repeat_is_answered_even_when_the_entry_would_be_refused_now()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("ONCE-2");
        var (filled, emptied) = (Guid.NewGuid(), Guid.NewGuid());

        // The receipt fills the part to its limit, the write-off empties it, and then the part is archived. Each could not be made again.
        await OnHandAsync(await SendAsync(shop, "receipt", filled, part, 1_000_000));
        Assert.Equal(1_000_000, await OnHandAsync(await SendAsync(shop, "receipt", filled, part, 1_000_000)));
        await OnHandAsync(await SendAsync(shop, "write-off", emptied, part, 1_000_000));
        Assert.Equal(0, await OnHandAsync(await SendAsync(shop, "write-off", emptied, part, 1_000_000)));
        await shop.ArchiveAsync(part);

        Assert.Equal(0, await OnHandAsync(await SendAsync(shop, "receipt", filled, part, 1_000_000)));
        Assert.Equal(2, (await shop.MovementsAsync(part)).Count);
    }

    [Fact]
    public async Task An_entry_that_was_saved_cannot_be_sent_again_with_anything_changed()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("ONCE-3", (10, 2m));
        var other = await shop.PartAsync("ONCE-4", (10, 2m));
        var (received, counted) = (Guid.NewGuid(), Guid.NewGuid());
        await OnHandAsync(await SendAsync(shop, "receipt", received, part, 5));
        await OnHandAsync(await SendAsync(shop, "count-down", counted, part, 5));

        Func<Task<HttpResponseMessage>>[] changed =
        [
            () => SendAsync(shop, "receipt", received, part, 6),
            () => SendAsync(shop, "receipt", received, part, 5, unitCost: 3m),
            () => SendAsync(shop, "receipt", received, other, 5),
            () => SendAsync(shop, "receipt", received, part, 5, who: shop.Technician),
            () => SendAsync(shop, "count-up", received, part, 5),
            () => SendAsync(shop, "count-down", counted, part, 5, reason: "Something else"),
            () => SendAsync(shop, "write-off", counted, part, 5),
        ];
        foreach (var send in changed)
        {
            await shop.ExpectNothingWrittenAsync(send, HttpStatusCode.Conflict, ProblemTypes.SubmissionReused);
        }
    }

    [Fact]
    public async Task A_refused_entry_may_be_corrected_and_sent_again_with_its_own_id()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("ONCE-5", (3, 2m));
        var entry = Guid.NewGuid();

        await shop.ExpectNothingWrittenAsync(
            () => SendAsync(shop, "write-off", entry, part, 4), HttpStatusCode.Conflict, ProblemTypes.InsufficientStock);

        Assert.Equal(1, await OnHandAsync(await SendAsync(shop, "write-off", entry, part, 2)));
    }

    [Fact]
    public async Task Another_shop_may_use_the_same_id_and_learns_nothing_from_it()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        await using var other = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("ONCE-6");
        var theirs = await other.PartAsync("ONCE-6");
        var entry = Guid.NewGuid();

        Assert.Equal(5, await OnHandAsync(await SendAsync(shop, "receipt", entry, part, 5)));
        Assert.Equal(7, await OnHandAsync(await SendAsync(other, "receipt", entry, theirs, 7)));

        Assert.Equal((5, 7), ((await shop.StockAsync(part)).OnHand, (await other.StockAsync(theirs)).OnHand));
    }

    [Fact]
    public async Task Two_copies_of_one_entry_at_once_are_recorded_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("ONCE-7", (1, 2m));
        var entry = Guid.NewGuid();

        // Both wait for the part, so neither can have seen the other's movement when it arrived.
        await using var holder = await shop.HoldAsync("stock_balances", $"part_id = '{part}'");
        var first = SendAsync(shop, "receipt", entry, part, 5);
        await fixture.WaitUntilQueuedAsync(holder.ProcessID, 1, Ct, first);
        var second = SendAsync(shop, "receipt", entry, part, 5);
        await fixture.WaitUntilQueuedAsync(holder.ProcessID, 2, Ct, first, second);
        await holder.ExecuteAsync("COMMIT", Ct);
        var responses = await Task.WhenAll(first, second).WaitAsync(Limit, Ct);

        Assert.Equal(6, await OnHandAsync(responses[0]));
        Assert.Equal(6, await OnHandAsync(responses[1]));
        Assert.Equal(6, (await shop.StockAsync(part)).OnHand);
        Assert.Equal(2, (await shop.MovementsAsync(part)).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_id_for_two_parts_at_once_is_recorded_for_one_of_them(bool firstCommits)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("ONCE-8");
        var other = await shop.PartAsync("ONCE-9");
        var owner = await IdOfAsync(fixture, shop.Shop.Account.OwnerEmail);
        var entry = Guid.NewGuid();

        // The parts have a lock each, so the second request cannot see the first. Only the unique index makes it wait.
        await using var open = await shop.Shop.BeginAsync();
        var recorded = await open.Scope.ServiceProvider.GetRequiredService<InventoryCommands>()
            .RecordAsync(ShelfChange.Receipt(entry, part, 5, 2m, owner), Ct);
        Assert.True(recorded.Succeeded);
        var second = SendAsync(shop, "receipt", entry, other, 5);
        await fixture.WaitUntilQueuedAsync(open.Connection.ProcessID, 1, Ct, second);
        await open.EndAsync(firstCommits);
        using var response = await second.WaitAsync(Limit, Ct);

        Assert.Equal(firstCommits ? HttpStatusCode.Conflict : HttpStatusCode.OK, response.StatusCode);
        if (firstCommits)
        {
            Assert.Equal(ProblemTypes.SubmissionReused, await ProblemTypeAsync(response));
        }

        Assert.Equal(firstCommits ? (5, 0) : (0, 5), ((await shop.StockAsync(part)).OnHand, (await shop.StockAsync(other)).OnHand));
        Assert.Equal(1, await shop.CountAsync("stock_movements", $"submission_id = '{entry}'"));
    }

    /// <summary>Sends one entry, by the owner unless another person is named.</summary>
    private static Task<HttpResponseMessage> SendAsync(
        PartShop shop, string kind, Guid entry, Guid part, int quantity, decimal unitCost = 2m, string reason = "Counted", ApiClient? who = null)
    {
        var http = (who ?? shop.Owner).Http;
        return kind == "receipt"
            ? http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(entry, part, quantity, unitCost), Ct)
            : http.PostAsJsonAsync(
                $"/api/inventory/parts/{part}/{kind}",
                new AdjustStockRequest(entry, quantity, reason, kind == "count-up" ? unitCost : null),
                Ct);
    }

    /// <summary>The stock on hand that an accepted entry answers with.</summary>
    private static async Task<int> OnHandAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<StockLevelResponse>(Ct))!.OnHand;
        }
    }
}
