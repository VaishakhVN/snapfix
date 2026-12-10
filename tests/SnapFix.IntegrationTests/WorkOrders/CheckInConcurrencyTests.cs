using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.Api.Modules.WorkOrders.Domain;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>Simultaneous check-ins of one appointment make exactly one work order (ADR 0024), against real PostgreSQL.</summary>
public sealed class CheckInConcurrencyTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Eight_simultaneous_identical_check_ins_make_one_work_order()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ReadyAppointmentAsync(shop);
        var reviewed = await LatestRevisionAsync(shop);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, await WorkOrderCountAsync(shop, appointment));
        var ids = new HashSet<Guid>();
        foreach (var response in responses)
        {
            ids.Add((await response.Content.ReadFromJsonAsync<CheckInResponse>(Ct))!.Id);
        }

        Assert.Single(ids);
    }

    [Fact]
    public async Task A_matching_review_and_a_stale_one_at_once_make_one_work_order_for_the_matching_review()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ReadyAppointmentAsync(shop);
        var reviewed = await LatestRevisionAsync(shop);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var requests = Enumerable.Range(0, 6)
            .Select(i => i % 2 == 0 ? reviewed : reviewed - 1)
            .Select(review => owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(review), Ct));
        var responses = await Task.WhenAll(requests);

        // Matching reviews: one creates the work order and the others see that same order (200).
        // Stale reviews: refused every time, because a newer revision exists (409).
        for (var i = 0; i < responses.Length; i++)
        {
            var allowed = i % 2 == 0
                ? new[] { HttpStatusCode.Created, HttpStatusCode.OK }
                : new[] { HttpStatusCode.Conflict };
            Assert.Contains(responses[i].StatusCode, allowed);
        }

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, await WorkOrderCountAsync(shop, appointment));
        Assert.Equal(reviewed, await ReviewedThroughAsync(shop, appointment));
    }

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

    private static Task<long> LatestRevisionAsync(BookingTests.BookingShop shop) => shop.RunAsync(async s =>
    {
        var latest = await s.GetRequiredService<AppDbContext>().Set<IntakeRevision>().AsNoTracking()
            .Where(r => r.ConversationId == shop.Conversation)
            .MaxAsync(r => (long?)r.Sequence, Ct);
        return latest ?? 0;
    });

    private static Task<int> WorkOrderCountAsync(BookingTests.BookingShop shop, Guid appointment) => shop.RunAsync(s =>
        s.GetRequiredService<AppDbContext>().Set<WorkOrder>().AsNoTracking()
            .CountAsync(w => w.AppointmentId == appointment, Ct));

    private static Task<long> ReviewedThroughAsync(BookingTests.BookingShop shop, Guid appointment) => shop.RunAsync(s =>
        s.GetRequiredService<AppDbContext>().Set<WorkOrder>().AsNoTracking()
            .Where(w => w.AppointmentId == appointment)
            .Select(w => w.ReviewedThroughSequence)
            .SingleAsync(Ct));
}
