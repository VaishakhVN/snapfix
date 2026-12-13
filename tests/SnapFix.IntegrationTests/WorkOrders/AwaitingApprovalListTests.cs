using System.Net.Http.Json;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.WorkOrders;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.Estimates.ApprovalScenario;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>
/// The work order list's waiting filter (ADR 0026, section 6): awaitingApproval=true returns only this shop's work orders that have an
/// open estimate, which is a Confirmed one. It combines with the status filter and is applied before paging.
/// </summary>
public sealed class AwaitingApprovalListTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Only_work_orders_with_an_open_confirmed_estimate_are_listed()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (waiting, _) = await ConfirmedAsync(fixture, shop, owner);
        var plain = await CheckedInAsync(shop, owner, hour: 11);

        var awaiting = await ListAsync(owner, "awaitingApproval=true");
        Assert.Equal(waiting, Assert.Single(awaiting.Items).Id);
        Assert.False(awaiting.HasMore);

        var everything = await ListAsync(owner, "");
        Assert.Contains(everything.Items, w => w.Id == plain.Id);
    }

    [Fact]
    public async Task A_declined_estimate_no_longer_makes_its_work_order_wait()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (work, estimate) = await ConfirmedAsync(fixture, shop, owner);
        var (session, device) = await StartSessionAsync(
            fixture, shop, owner, work, estimate, await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "decline", view.Digest, Guid.NewGuid()));

        Assert.Empty((await ListAsync(owner, "awaitingApproval=true")).Items);
    }

    [Fact]
    public async Task Another_shops_waiting_work_orders_are_not_listed()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (waiting, _) = await ConfirmedAsync(fixture, shop, owner);

        await using var other = await BookingTests.StartAsync(fixture);
        using var otherOwner = await other.SignInAsync();
        await otherOwner.RefreshAntiforgeryTokenAsync(Ct);
        await ConfirmedAsync(fixture, other, otherOwner);

        var awaiting = await ListAsync(owner, "awaitingApproval=true");
        Assert.Equal(waiting, Assert.Single(awaiting.Items).Id);
    }

    [Fact]
    public async Task The_filter_combines_with_the_status_filter()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (waiting, _) = await ConfirmedAsync(fixture, shop, owner);
        var plain = await CheckedInAsync(shop, owner, hour: 11);

        var diagnosing = await ListAsync(owner, "status=Diagnosing&awaitingApproval=true");
        Assert.Equal(waiting, Assert.Single(diagnosing.Items).Id);

        var checkedIn = await ListAsync(owner, $"status={plain.Status}");
        Assert.Contains(checkedIn.Items, w => w.Id == plain.Id);
        Assert.Empty((await ListAsync(owner, $"status={plain.Status}&awaitingApproval=true")).Items);
    }

    [Fact]
    public async Task The_filter_is_applied_before_the_page_is_cut()
    {
        // The list is newest check-in first (CheckedInAt is the real clock). The waiting work order is checked in first, so it is the
        // oldest, and it falls past the first page once a full page of newer work orders exists. A shop takes at most 100
        // appointments an hour, hence two hours of fillers.
        await using var shop = await BookingTests.StartAsync(fixture, capacity: 100);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var (waiting, _) = await ConfirmedAsync(fixture, shop, owner, hour: 11);
        var service = await shop.AddServiceAsync(60);
        for (var i = 0; i < WorkOrderEndpoints.MaxWorkOrders; i++)
        {
            await CheckedInForServiceAsync(shop, owner, service, hour: 9 + i / 100);
        }

        var firstPage = await ListAsync(owner, "");
        Assert.True(firstPage.HasMore);
        Assert.DoesNotContain(firstPage.Items, w => w.Id == waiting);

        var awaiting = await ListAsync(owner, "awaitingApproval=true");
        Assert.Equal(waiting, Assert.Single(awaiting.Items).Id);
        Assert.False(awaiting.HasMore);
    }

    private static async Task<WorkOrderList> ListAsync(ApiClient owner, string query) =>
        (await owner.Http.GetFromJsonAsync<WorkOrderList>($"/api/work-orders?{query}", Ct))!;
}
