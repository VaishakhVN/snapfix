using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.Api.Modules.WorkOrders.Domain;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>Check-in on a confirmed appointment and the work orders it makes (ADR 0024), against real PostgreSQL.</summary>
public sealed class CheckInTests(IntegrationFixture fixture)
{
    private const string AlreadyCheckedIn = "urn:snapfix:problem:already-checked-in";
    private const string IntakeChanged = "urn:snapfix:problem:intake-changed";
    private const string DeviceMissing = "urn:snapfix:problem:device-missing";
    private const string AppointmentCancelled = "urn:snapfix:problem:appointment-cancelled";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_check_in_makes_one_work_order_and_the_same_review_again_returns_it()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ConfirmedAppointmentAsync(shop);
        await RecordAsync(shop, "Device", "Laptop");
        var reviewed = await LatestRevisionAsync(shop);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var created = await owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var work = (await created.Content.ReadFromJsonAsync<CheckInResponse>(Ct))!;
        Assert.Equal((appointment, "Intake"), (work.AppointmentId, work.Status));

        var repeated = await owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(work.Id, (await repeated.Content.ReadFromJsonAsync<CheckInResponse>(Ct))!.Id);

        Assert.Equal(1, await WorkOrderCountAsync(shop, appointment));
        var detail = (await owner.Http.GetFromJsonAsync<WorkOrderDetail>($"/api/work-orders/{work.Id}", Ct))!;
        Assert.Equal(("Laptop", (string?)null), (detail.Device, detail.Symptoms));
        Assert.Equal((appointment, shop.Conversation), (detail.AppointmentId, detail.ConversationId));
    }

    [Fact]
    public async Task The_intake_reports_the_revision_that_a_check_in_reviews()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ConfirmedAppointmentAsync(shop);
        await RecordAsync(shop, "Device", "Laptop");
        var reviewed = await LatestRevisionAsync(shop);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var intake = await owner.Http.GetFromJsonAsync<IntakeResponse>($"/api/conversations/{shop.Conversation}/intake", Ct);

        Assert.Equal(reviewed, intake!.Revision);
        var created = await owner.Http.PostAsJsonAsync(
            $"/api/appointments/{appointment}/check-in", new CheckInRequest(intake.Revision), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task A_different_review_of_a_checked_in_appointment_is_refused_and_names_its_work_order()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ConfirmedAppointmentAsync(shop);
        await RecordAsync(shop, "Device", "Laptop");
        var reviewed = await LatestRevisionAsync(shop);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var created = await owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);
        var workId = (await created.Content.ReadFromJsonAsync<CheckInResponse>(Ct))!.Id;

        await RecordAsync(shop, "Symptoms", "Will not charge");
        var other = await owner.Http.PostAsJsonAsync(
            $"/api/appointments/{appointment}/check-in", new CheckInRequest(await LatestRevisionAsync(shop)), Ct);

        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        var problem = (await other.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!;
        Assert.Equal(AlreadyCheckedIn, problem["type"].GetString());
        Assert.Equal(workId, problem["workOrderId"].GetGuid());
        Assert.Equal(1, await WorkOrderCountAsync(shop, appointment));
    }

    [Fact]
    public async Task An_intake_changed_after_review_is_refused_and_a_missing_device_is_refused()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ConfirmedAppointmentAsync(shop);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var missing = await owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(0), Ct);
        Assert.Equal(DeviceMissing, (await ProblemTypeAsync(missing)));

        await RecordAsync(shop, "Device", "Laptop");
        var reviewed = await LatestRevisionAsync(shop);
        await RecordAsync(shop, "Symptoms", "Will not charge");
        var changed = await owner.Http.PostAsJsonAsync(
            $"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);

        Assert.Equal((HttpStatusCode.Conflict, IntakeChanged), (changed.StatusCode, await ProblemTypeAsync(changed)));
        Assert.Equal(0, await WorkOrderCountAsync(shop, appointment));
    }

    [Fact]
    public async Task A_cancelled_appointment_cannot_be_checked_in()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ConfirmedAppointmentAsync(shop);
        await RecordAsync(shop, "Device", "Laptop");
        var reviewed = await LatestRevisionAsync(shop);
        await shop.CancelAsync(appointment, Guid.NewGuid());
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var response = await owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);

        Assert.Equal((HttpStatusCode.Conflict, AppointmentCancelled), (response.StatusCode, await ProblemTypeAsync(response)));
        Assert.Equal(0, await WorkOrderCountAsync(shop, appointment));
    }

    [Fact]
    public async Task Another_shop_neither_checks_in_nor_reads_a_work_order()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ConfirmedAppointmentAsync(shop);
        await RecordAsync(shop, "Device", "Laptop");
        var reviewed = await LatestRevisionAsync(shop);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var workId = (await (await owner.Http.PostAsJsonAsync(
            $"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct)).Content.ReadFromJsonAsync<CheckInResponse>(Ct))!.Id;

        await using var stranger = await BookingTests.StartAsync(fixture);
        using var strangerOwner = await stranger.SignInAsync();
        await strangerOwner.RefreshAntiforgeryTokenAsync(Ct);

        var checkIn = await strangerOwner.Http.PostAsJsonAsync(
            $"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);
        var read = await strangerOwner.Http.GetAsync($"/api/work-orders/{workId}", Ct);
        var list = await strangerOwner.Http.GetFromJsonAsync<WorkOrderList>("/api/work-orders", Ct);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, 0), (checkIn.StatusCode, read.StatusCode, list!.Items.Count));
    }

    [Fact]
    public async Task A_negative_review_is_a_validation_error_and_writes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        var appointment = await ConfirmedAppointmentAsync(shop);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);

        var response = await owner.Http.PostAsJsonAsync($"/api/appointments/{appointment}/check-in", new CheckInRequest(-1), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await WorkOrderCountAsync(shop, appointment));
    }

    private static async Task<Guid> ConfirmedAppointmentAsync(BookingTests.BookingShop shop)
    {
        var service = await shop.AddServiceAsync(60);
        var proposal = await shop.ProposeAsync(service, hour: 10);
        var confirmed = await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal));
        return confirmed.AppointmentId!.Value;
    }

    private static Task RecordAsync(BookingTests.BookingShop shop, string field, string value) => shop.SqlAsync($"""
        INSERT INTO intake_revisions (id, tenant_id, conversation_id, field, value, author, staff_user_id, recorded_at)
        VALUES ('{Guid.NewGuid()}', '{shop.TenantId}', '{shop.Conversation}', '{field}', '{value}', 'Assistant', NULL, now())
        """);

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

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!["type"].GetString();
}
