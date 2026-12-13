using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>Shared steps for the repair tests (ADR 0025): a checked-in work order, the calls that change it, and how a refusal reads.</summary>
internal static class RepairScenario
{
    public const string Device = "Laptop";

    /// <summary>The problem types the repair tests check (ADR 0025).</summary>
    public static class Problems
    {
        public const string StaleWorkOrder = "urn:snapfix:problem:stale-work-order";
        public const string TransitionNotAllowed = "urn:snapfix:problem:transition-not-allowed";
        public const string PrerequisiteMissing = "urn:snapfix:problem:prerequisite-missing";
        public const string NotTheTechnician = "urn:snapfix:problem:not-the-technician";
        public const string AssignmentRequiresOwner = "urn:snapfix:problem:assignment-requires-owner";
        public const string NoteNotAllowed = "urn:snapfix:problem:note-not-allowed";
        public const string WorkOrderFinished = "urn:snapfix:problem:work-order-finished";
        public const string WorkOrderClosed = "urn:snapfix:problem:work-order-closed";
    }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Confirms an appointment for a conversation (the shop's by default), records its device and checks it in.</summary>
    public static async Task<WorkOrderState> CheckedInAsync(
        BookingTests.BookingShop shop, ApiClient desk, int hour = 10, Guid? conversation = null)
    {
        var service = await shop.AddServiceAsync(60);
        var workOrder = await CheckedInForServiceAsync(shop, desk, service, hour, conversation);
        return await ReadStateAsync(desk, workOrder);
    }

    /// <summary>
    /// The same check-in for a service the caller already added, returning the work order's ID. A list of many work orders reuses one
    /// service this way instead of adding one for each.
    /// </summary>
    public static async Task<Guid> CheckedInForServiceAsync(
        BookingTests.BookingShop shop, ApiClient desk, Guid service, int hour = 10, Guid? conversation = null)
    {
        var conversationId = conversation ?? shop.Conversation;
        var proposal = await shop.ProposeAsync(service, hour, 0, conversationId);
        var confirmed = await shop.ConfirmAsync(proposal, await shop.SelectionAsync(proposal));
        var appointment = confirmed.AppointmentId!.Value;

        await RecordAsync(shop, conversationId, "Device", Device);
        var reviewed = await LatestRevisionAsync(shop, conversationId);
        var checkIn = await desk.Http.PostAsJsonAsync(
            $"/api/appointments/{appointment}/check-in", new CheckInRequest(reviewed), Ct);
        Assert.Equal(HttpStatusCode.Created, checkIn.StatusCode);
        return (await checkIn.Content.ReadFromJsonAsync<CheckInResponse>(Ct))!.Id;
    }

    /// <summary>The account ID of an owner or staff member, read from the list of people who may be given work.</summary>
    public static async Task<Guid> AccountIdAsync(ApiClient client, string email)
    {
        var list = await client.Http.GetFromJsonAsync<TechnicianList>("/api/technicians", Ct);
        return list!.Items.Single(t => t.Email == email).Id;
    }

    /// <summary>An account's ID by email, read from the users table. The technician list leaves some accounts out.</summary>
    public static async Task<Guid> IdOfAsync(IntegrationFixture fixture, string email) =>
        Guid.Parse(await fixture.ReadAcrossShopsAsync("SELECT id::text FROM users WHERE email = @p", email, Ct));

    public static async Task<WorkOrderDetail> DetailAsync(ApiClient client, Guid workOrder) =>
        (await client.Http.GetFromJsonAsync<WorkOrderDetail>($"/api/work-orders/{workOrder}", Ct))!;

    public static async Task<WorkOrderState> ReadStateAsync(ApiClient client, Guid workOrder)
    {
        var detail = await DetailAsync(client, workOrder);
        return new WorkOrderState(detail.Id, detail.Status, detail.Version, detail.Outcome, detail.Technician, detail.LastChangedAt);
    }

    public static Task<HttpResponseMessage> AssignAsync(ApiClient client, Guid workOrder, Guid? technician, long version) =>
        client.Http.PostAsJsonAsync($"/api/work-orders/{workOrder}/assignment", new AssignRequest(technician, version), Ct);

    public static Task<HttpResponseMessage> NoteAsync(ApiClient client, Guid workOrder, string kind, string body, long version) =>
        client.Http.PostAsJsonAsync($"/api/work-orders/{workOrder}/notes", new NoteRequest(kind, body, version), Ct);

    public static Task<HttpResponseMessage> TransitionAsync(
        ApiClient client, Guid workOrder, string to, long version, string? outcome = null, string? collectorName = null) =>
        client.Http.PostAsJsonAsync(
            $"/api/work-orders/{workOrder}/transitions", new TransitionRequest(to, version, outcome, collectorName), Ct);

    /// <summary>Writes a note that must be accepted, and returns it.</summary>
    public static async Task<WorkOrderNoteItem> WrittenNoteAsync(
        ApiClient client, Guid workOrder, string kind, string body, long version)
    {
        var response = await NoteAsync(client, workOrder, kind, body, version);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            throw new Xunit.Sdk.XunitException(
                $"Expected the note to be written, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        }

        return (await response.Content.ReadFromJsonAsync<WorkOrderNoteItem>(Ct))!;
    }

    /// <summary>Reads a change that must be accepted, and returns the work order after it.</summary>
    public static async Task<WorkOrderState> ExpectChangedAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new Xunit.Sdk.XunitException(
                $"Expected success, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        }

        return (await response.Content.ReadFromJsonAsync<WorkOrderState>(Ct))!;
    }

    /// <summary>Asserts a refusal: its status, its problem type and, when given, one member of the problem.</summary>
    public static async Task ExpectRefusalAsync(
        HttpResponseMessage response, HttpStatusCode status, string type, (string Member, string Value)? member = null)
    {
        var problem = (await response.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>(Ct))!;
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(type, problem["type"].GetString());
        if (member is { } expected)
        {
            Assert.Equal(expected.Value, problem[expected.Member].GetString());
        }
    }

    /// <summary>Asserts a validation refusal that names the field.</summary>
    public static async Task ExpectInvalidAsync(HttpResponseMessage response, string field)
    {
        var problem = (await response.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>(Ct))!;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(problem["errors"].TryGetProperty(field, out _), $"Expected an error for {field}.");
    }

    /// <summary>The problem type a refusal carries, or null when it has none.</summary>
    public static async Task<string?> ProblemTypeAsync(HttpResponseMessage response)
    {
        var problem = (await response.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>(Ct))!;
        return problem.TryGetValue("type", out var type) ? type.GetString() : null;
    }

    private static Task RecordAsync(BookingTests.BookingShop shop, Guid conversation, string field, string value) => shop.SqlAsync($"""
        INSERT INTO intake_revisions (id, tenant_id, conversation_id, field, value, author, staff_user_id, recorded_at)
        VALUES ('{Guid.NewGuid()}', '{shop.TenantId}', '{conversation}', '{field}', '{value}', 'Assistant', NULL, now())
        """);

    private static Task<long> LatestRevisionAsync(BookingTests.BookingShop shop, Guid conversation) => shop.RunAsync(async services =>
    {
        var db = services.GetRequiredService<AppDbContext>();
        var latest = await db.Set<IntakeRevision>()
            .AsNoTracking()
            .Where(r => r.ConversationId == conversation)
            .MaxAsync(r => (long?)r.Sequence, Ct);
        return latest ?? 0;
    });
}
