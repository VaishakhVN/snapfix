using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>Which photos a check-in links (ADR 0024, decision 7), against real PostgreSQL.</summary>
public sealed class CheckInPhotoTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Check_in_links_every_photo_of_the_conversation_in_the_order_sent_with_its_size()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ReadyAppointmentAsync(shop);
        var first = await AddMessageAsync(shop, shop.Conversation);
        var second = await AddMessageAsync(shop, shop.Conversation);
        // Inserted out of order on purpose: the later message's photos first.
        var c = await AddPhotoAsync(shop, second, 1, 300, 310);
        var b = await AddPhotoAsync(shop, second, 0, 200, 210);
        var a1 = await AddPhotoAsync(shop, first, 1, 110, 120);
        var a0 = await AddPhotoAsync(shop, first, 0, 100, 105);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var work = await CheckInAsync(owner, appointment, await LatestRevisionAsync(shop));
        var detail = await DetailAsync(owner, work);

        Assert.Equal(
            [(a0, 100, 105), (a1, 110, 120), (b, 200, 210), (c, 300, 310)],
            detail.Photos.Select(p => (p.Id, p.Width, p.Height)));
    }

    [Fact]
    public async Task Photos_of_another_conversation_in_the_same_shop_are_not_linked()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ReadyAppointmentAsync(shop);
        var mine = await AddPhotoAsync(shop, await AddMessageAsync(shop, shop.Conversation), 0, 100, 100);
        var elsewhere = await shop.AddConversationAsync();
        await AddPhotoAsync(shop, await AddMessageAsync(shop, elsewhere), 0, 500, 500);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var detail = await DetailAsync(owner, await CheckInAsync(owner, appointment, await LatestRevisionAsync(shop)));

        Assert.Equal([mine], detail.Photos.Select(p => p.Id));
    }

    [Fact]
    public async Task Photos_and_work_orders_of_another_shop_are_never_linked_or_visible()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var other = await BookingTests.StartAsync(fixture);
        var appointment = await ReadyAppointmentAsync(shop);
        var otherAppointment = await ReadyAppointmentAsync(other);
        var mine = await AddPhotoAsync(shop, await AddMessageAsync(shop, shop.Conversation), 0, 100, 100);
        var theirs = await AddPhotoAsync(other, await AddMessageAsync(other, other.Conversation), 0, 700, 700);
        using var owner = await shop.SignInAsync();
        using var otherOwner = await other.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await otherOwner.RefreshAntiforgeryTokenAsync(Ct);

        var work = await CheckInAsync(owner, appointment, await LatestRevisionAsync(shop));
        var otherWork = await CheckInAsync(otherOwner, otherAppointment, await LatestRevisionAsync(other));

        Assert.Equal([mine], (await DetailAsync(owner, work)).Photos.Select(p => p.Id));
        Assert.Equal([theirs], (await DetailAsync(otherOwner, otherWork)).Photos.Select(p => p.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Http.GetAsync($"/api/work-orders/{otherWork}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherOwner.Http.GetAsync($"/api/work-orders/{work}", Ct)).StatusCode);
        var list = await owner.Http.GetStringAsync("/api/work-orders", Ct);
        Assert.Contains(work.ToString(), list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(otherWork.ToString(), list, StringComparison.OrdinalIgnoreCase);
        var denied = await owner.Http.PostAsJsonAsync(
            $"/api/appointments/{otherAppointment}/check-in", new CheckInRequest(await LatestRevisionAsync(other)), Ct);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [Fact]
    public async Task A_photo_that_arrives_after_check_in_is_not_linked_and_a_repeat_returns_the_same_set()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ReadyAppointmentAsync(shop);
        var message = await AddMessageAsync(shop, shop.Conversation);
        var before = await AddPhotoAsync(shop, message, 0, 100, 100);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var reviewed = await LatestRevisionAsync(shop);
        var work = await CheckInAsync(owner, appointment, reviewed);

        await AddPhotoAsync(shop, message, 1, 200, 200);
        await AddPhotoAsync(shop, await AddMessageAsync(shop, shop.Conversation), 0, 300, 300);
        var repeated = await owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);

        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(work, (await repeated.Content.ReadFromJsonAsync<CheckInResponse>(Ct))!.Id);
        Assert.Equal([before], (await DetailAsync(owner, work)).Photos.Select(p => p.Id));
    }

    private static async Task<Guid> CheckInAsync(ApiClient owner, Guid appointment, long reviewed)
    {
        var response = await owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CheckInResponse>(Ct))!.Id;
    }

    private static async Task<WorkOrderDetail> DetailAsync(ApiClient owner, Guid work) =>
        (await owner.Http.GetFromJsonAsync<WorkOrderDetail>($"/api/work-orders/{work}", Ct))!;

    private static async Task<Guid> ReadyAppointmentAsync(BookingTests.BookingShop shop)
    {
        var service = await shop.AddServiceAsync(60);
        var proposal = await shop.ProposeAsync(service, hour: 10);
        var confirmed = await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal));
        await shop.SqlAsync($"""
            INSERT INTO intake_revisions (id, tenant_id, conversation_id, field, value, author, staff_user_id, recorded_at)
            VALUES ('{Guid.NewGuid()}', '{shop.TenantId}', '{shop.Conversation}', 'Device', 'Laptop', 'Assistant', NULL, now())
            """);
        return confirmed.AppointmentId!.Value;
    }

    private static async Task<Guid> AddMessageAsync(BookingTests.BookingShop shop, Guid conversation)
    {
        var id = Guid.NewGuid();
        await shop.SqlAsync($"""
            INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, text, received_at)
            VALUES ('{id}', '{shop.TenantId}', '{conversation}', 'Simulated', 'Inbound', '{id}', 'photo', now())
            """);
        return id;
    }

    private static async Task<Guid> AddPhotoAsync(BookingTests.BookingShop shop, Guid message, int position, int width, int height)
    {
        var id = Guid.NewGuid();
        await shop.SqlAsync($"""
            INSERT INTO message_photos (id, tenant_id, message_id, position, content_type, width, height)
            VALUES ('{id}', '{shop.TenantId}', '{message}', {position}, 'image/jpeg', {width}, {height})
            """);
        return id;
    }

    private static Task<long> LatestRevisionAsync(BookingTests.BookingShop shop) => shop.RunAsync(async s =>
    {
        var latest = await s.GetRequiredService<AppDbContext>().Set<IntakeRevision>().AsNoTracking()
            .Where(r => r.ConversationId == shop.Conversation)
            .MaxAsync(r => (long?)r.Sequence, Ct);
        return latest ?? 0;
    });
}
