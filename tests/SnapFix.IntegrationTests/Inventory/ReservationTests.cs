using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.Estimates.ApprovalScenario;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// Reservations against approved estimates (ADR 0027, decisions 4 and 5, R1 to R3, D14). A reservation never exceeds the stock; a
/// shortfall is recorded, not refused; the fill runs once stock arrives; every path that ends an approval gives its reservations back.
/// </summary>
public sealed class ReservationTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Approval_reserves_the_part_lines_and_the_stock_reconciles()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "RES-1", "Pump seal");
        await ReceiveAsync(owner, part, 5, 4m);

        await ApprovedAsync(fixture, shop, owner, hour: 10, (part, 2));

        var stock = await StockOfAsync(owner, part);
        Assert.Equal(5, stock.OnHand);
        Assert.Equal(2, stock.Reserved);
        Assert.Equal(3, stock.Available);
        await AssertBalancedAsync(owner);
    }

    [Fact]
    public async Task A_partial_shortfall_approves_and_reserves_what_is_available()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "RES-2", "Filter");
        await ReceiveAsync(owner, part, 1, 9m);

        var (work, estimate) = await ConfirmedWithPartsAsync(fixture, shop, owner, hour: 10, (part, 3));
        var decision = await ApproveAsync(fixture, shop, owner, work, estimate);

        Assert.Equal("approve", decision.Decision);
        var stock = await StockOfAsync(owner, part);
        Assert.Equal(1, stock.Reserved);
        Assert.Equal(0, stock.Available);
        await AssertBalancedAsync(owner);
    }

    [Fact]
    public async Task A_receipt_fills_the_oldest_shortfall_first_and_a_repeated_fill_changes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "RES-3", "Belt");
        await ReceiveAsync(owner, part, 1, 2m);
        await ApprovedAsync(fixture, shop, owner, hour: 10, (part, 3));
        await ApprovedAsync(fixture, shop, owner, hour: 11, (part, 1));
        Assert.Equal(1, (await StockOfAsync(owner, part)).Reserved);

        // Two more units: the older approval takes both, the newer one waits.
        await ReceiveAsync(owner, part, 2, 2m);
        await RunAllFillsAsync(shop);
        Assert.Equal(3, (await StockOfAsync(owner, part)).Reserved);

        // Nothing is repeated: a second drain of the queue reserves nothing more.
        await RunAllFillsAsync(shop);
        Assert.Equal(3, (await StockOfAsync(owner, part)).Reserved);

        // The next unit goes to the newer approval.
        await ReceiveAsync(owner, part, 1, 2m);
        await RunAllFillsAsync(shop);
        Assert.Equal(4, (await StockOfAsync(owner, part)).Reserved);
        await AssertBalancedAsync(owner);
    }

    [Fact]
    public async Task Approving_a_new_estimate_releases_the_one_it_supersedes()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "RES-5", "Brake disc");
        await ReceiveAsync(owner, part, 3, 20m);
        var (work, _) = await ApprovedAsync(fixture, shop, owner, hour: 10, (part, 2));
        Assert.Equal(2, (await StockOfAsync(owner, part)).Reserved);

        var replacement = await ConfirmLinesAsync(owner, work, (part, 1));
        await ApproveAsync(fixture, shop, owner, work, replacement);

        var stock = await StockOfAsync(owner, part);
        Assert.Equal(1, stock.Reserved);
        await AssertBalancedAsync(owner);
    }

    [Fact]
    public async Task A_declined_estimate_leaves_the_approved_reservation_alone()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "RES-6", "Switch");
        await ReceiveAsync(owner, part, 3, 5m);
        var (work, _) = await ApprovedAsync(fixture, shop, owner, hour: 10, (part, 2));

        var declined = await ConfirmLinesAsync(owner, work, (part, 1));
        await DeclineAsync(fixture, shop, owner, work, declined);

        Assert.Equal(2, (await StockOfAsync(owner, part)).Reserved);
        await AssertBalancedAsync(owner);
    }

    [Fact]
    public async Task Returning_a_machine_not_repaired_releases_the_reservations()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var part = await CreatePartAsync(owner, "RES-7", "Motor");
        await ReceiveAsync(owner, part, 2, 30m);
        var diagnosing = await DiagnosingAsync(shop, owner, technician, technicianEmail, 10);
        await WrittenNoteAsync(technician, diagnosing.Id, "Diagnosis", "Port is loose.", diagnosing.Version);
        var estimate = await ConfirmLinesAsync(owner, diagnosing.Id, (part, 2));
        await ApproveAsync(fixture, shop, owner, diagnosing.Id, estimate);
        Assert.Equal(2, (await StockOfAsync(owner, part)).Reserved);

        await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosing.Id, "ReadyForCollection", (await DetailAsync(owner, diagnosing.Id)).Version, outcome: "NotRepaired"));

        Assert.Equal(0, (await StockOfAsync(owner, part)).Reserved);
        await AssertBalancedAsync(owner);
    }

    [Fact]
    public async Task Closing_a_completed_repair_releases_the_reservations()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var part = await CreatePartAsync(owner, "RES-8", "Hinge");
        await ReceiveAsync(owner, part, 2, 6m);
        var diagnosing = await DiagnosingAsync(shop, owner, technician, technicianEmail, 10);
        await WrittenNoteAsync(technician, diagnosing.Id, "Diagnosis", "Port is loose.", diagnosing.Version);
        var estimate = await ConfirmLinesAsync(owner, diagnosing.Id, (part, 1));
        await ApproveAsync(fixture, shop, owner, diagnosing.Id, estimate);
        var inRepair = await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosing.Id, "InRepair", (await DetailAsync(owner, diagnosing.Id)).Version));
        var repair = await WrittenNoteAsync(technician, diagnosing.Id, "Repair", "Fitted.", inRepair.Version);
        var ready = await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosing.Id, "ReadyForCollection", repair.Version, outcome: "Repaired"));
        var collected = await ExpectChangedAsync(await TransitionAsync(owner, diagnosing.Id, "Collected", ready.Version, collectorName: "Ana"));
        await ExpectChangedAsync(await TransitionAsync(owner, diagnosing.Id, "Closed", collected.Version));

        Assert.Equal(0, (await StockOfAsync(owner, part)).Reserved);
        await AssertBalancedAsync(owner);
    }

    [Fact]
    public async Task The_counter_shows_each_part_by_name_and_sku_and_never_its_cost()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "CNT-1", "Radiator cap");
        await ReceiveAsync(owner, part, 2, 77m);
        var (work, estimate) = await ConfirmedWithPartsAsync(fixture, shop, owner, hour: 10, (part, 1));
        var device = await StartDeviceSessionAsync(fixture, shop, owner, work, estimate);

        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Device.Http.GetAsync("/api/counter/approval", Ct));

        var line = Assert.Single(view.Lines);
        Assert.Equal("Radiator cap", line.Description);
        Assert.Equal("CNT-1", line.PartSku);
        var body = await (await device.Device.Http.GetAsync("/api/counter/approval", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("unitCost", body);
        Assert.DoesNotContain("averageCost", body);
    }

    [Fact]
    public async Task An_archived_part_refuses_the_approval_and_reserves_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "RES-9", "Old valve");
        await ReceiveAsync(owner, part, 2, 3m);
        var (work, estimate) = await ConfirmedWithPartsAsync(fixture, shop, owner, hour: 10, (part, 1));
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/archive", new { }, Ct)).StatusCode);

        var device = await StartDeviceSessionAsync(fixture, shop, owner, work, estimate);
        var refused = await DecideRawAsync(device.Device, device.Session, "approve");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.PartArchived, await ProblemTypeAsync(refused));
        Assert.Equal("Confirmed", await StatusAsync(owner, work, estimate.Id));
        // An archived part leaves the stock list, so its history shows that nothing was reserved.
        var movements = await ExpectOkAsync<List<OwnerMovementResponse>>(
            await owner.Http.GetAsync($"/api/inventory/parts/{part}/movements", Ct));
        Assert.DoesNotContain(movements, m => m.Kind == "Reserve");
    }

    [Fact]
    public async Task Simultaneous_approvals_never_reserve_more_than_the_stock()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "RES-10", "Chain");
        await ReceiveAsync(owner, part, 3, 8m);
        var (workA, estimateA) = await ConfirmedWithPartsAsync(fixture, shop, owner, hour: 10, (part, 2));
        var (workB, estimateB) = await ConfirmedWithPartsAsync(fixture, shop, owner, hour: 11, (part, 2));

        await Task.WhenAll(
            ApproveAsync(fixture, shop, owner, workA, estimateA),
            ApproveAsync(fixture, shop, owner, workB, estimateB));

        var stock = await StockOfAsync(owner, part);
        Assert.Equal(3, stock.Reserved);
        Assert.Equal(0, stock.Available);
        await AssertBalancedAsync(owner);
    }

    [Fact]
    public async Task The_database_refuses_a_reservation_above_the_approved_quantity_or_an_unlinked_reservation()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "RES-11", "Cable");
        await ReceiveAsync(owner, part, 2, 1m);
        await ApprovedAsync(fixture, shop, owner, hour: 10, (part, 1));

        Assert.Equal("23514", await RefusedAsync(shop, "UPDATE estimate_part_demands SET reserved_total = approved_total + 1"));
        Assert.Equal("23514", await RefusedAsync(shop, "UPDATE estimate_part_demands SET released_at = now()"));
        Assert.Equal("23514", await RefusedAsync(shop, InsertMovementSql(shop.TenantId, part, "Reserve", workOrder: null, estimate: null)));
        Assert.Equal("23514", await RefusedAsync(shop, InsertMovementSql(shop.TenantId, part, "Receipt", Guid.NewGuid(), Guid.NewGuid())));
    }

    private static string InsertMovementSql(Guid tenant, Guid part, string kind, Guid? workOrder, Guid? estimate) =>
        $"""
        INSERT INTO stock_movements (id, tenant_id, part_id, kind, quantity, unit_cost, value_delta, value_after, on_hand_after,
            reason, actor_user_id, occurred_at, work_order_id, estimate_id)
        VALUES (gen_random_uuid(), '{tenant}', '{part}', '{kind}', 1, NULL, 0, 0, 0, NULL, NULL, now(),
            {(workOrder is null ? "NULL" : $"'{workOrder}'")}, {(estimate is null ? "NULL" : $"'{estimate}'")})
        """;

    private async Task<string> RefusedAsync(BookingTests.BookingShop shop, string sql)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => connection.ExecuteAsync(sql, Ct));
        return error.SqlState;
    }

    /// <summary>Confirms and approves an estimate with the given part lines, and returns its work order and estimate.</summary>
    private static async Task<(Guid Work, EstimateResponse Estimate)> ApprovedAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, int hour, params (Guid Part, int Quantity)[] lines)
    {
        var (work, estimate) = await ConfirmedWithPartsAsync(fixture, shop, owner, hour, lines);
        var decision = await ApproveAsync(fixture, shop, owner, work, estimate);
        Assert.Equal("approve", decision.Decision);
        return (work, await EstimateOfAsync(owner, work, estimate.Id));
    }

    /// <summary>A diagnosing work order at the hour, with its terms set and one estimate of the part lines confirmed.</summary>
    private static async Task<(Guid Work, EstimateResponse Estimate)> ConfirmedWithPartsAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, int hour, params (Guid Part, int Quantity)[] lines)
    {
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosing = await DiagnosingAsync(shop, owner, technician, technicianEmail, hour);
        return (diagnosing.Id, await ConfirmLinesAsync(owner, diagnosing.Id, lines));
    }

    /// <summary>Drafts a new estimate on the work order with the part lines and confirms it.</summary>
    private static async Task<EstimateResponse> ConfirmLinesAsync(ApiClient owner, Guid work, params (Guid Part, int Quantity)[] lines)
    {
        var draft = await owner.Http.PostAsJsonAsync($"/api/work-orders/{work}/estimates", new DraftRequest(await VersionAsync(owner, work)), Ct);
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var created = (await draft.Content.ReadFromJsonAsync<EstimateResponse>(Ct))!;
        var edited = await ExpectOkAsync<EstimateResponse>(await owner.Http.PutAsJsonAsync(
            $"/api/estimates/{created.Id}",
            new EditDraftRequest(
                await VersionAsync(owner, work), created.Version, "Charge", null, null,
                [.. lines.Select(l => new EstimateLineRequest("Part", null, null, l.Quantity, 10m, 10m, l.Part))]),
            Ct));
        return await ExpectOkAsync<EstimateResponse>(await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{edited.Id}/confirm",
            new ConfirmRequest(await VersionAsync(owner, work), edited.Version, DateTimeOffset.UtcNow.AddDays(7)),
            Ct));
    }

    private static async Task<Guid> CreatePartAsync(ApiClient owner, string sku, string name)
    {
        var response = await owner.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest(sku, name, null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PartResponse>(Ct))!.Id;
    }

    private static async Task ReceiveAsync(ApiClient owner, Guid part, int quantity, decimal unitCost)
    {
        var response = await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(part, quantity, unitCost), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<StockLevelResponse> StockOfAsync(ApiClient owner, Guid part)
    {
        var response = await owner.Http.GetAsync("/api/inventory/stock", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var all = (await response.Content.ReadFromJsonAsync<List<StockLevelResponse>>(Ct))!;
        return all.Single(s => s.PartId == part);
    }

    private static async Task AssertBalancedAsync(ApiClient owner)
    {
        var response = await owner.Http.GetAsync("/api/inventory/reconciliation", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = (await response.Content.ReadFromJsonAsync<ReconciliationResponse>(Ct))!;
        Assert.True(report.Balanced, string.Join("; ", report.Findings.Select(f => f.Problem)));
    }

    private static async Task<EstimateResponse> EstimateOfAsync(ApiClient owner, Guid work, Guid estimate) =>
        (await ExpectOkAsync<EstimateList>(await owner.Http.GetAsync($"/api/work-orders/{work}/estimates", Ct)))
            .Items.Single(e => e.Id == estimate);

    /// <summary>Drains the job queue of the shop, running every fill that is due.</summary>
    private static async Task RunAllFillsAsync(BookingTests.BookingShop shop)
    {
        while (await shop.InScopeAsync(s => s.GetRequiredService<JobRunner>().RunNextAsync(Ct)))
        {
        }
    }

    private static async Task DeclineAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, Guid work, EstimateResponse estimate)
    {
        var deviceEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var (session, device) = await StartSessionAsync(fixture, shop, owner, work, estimate, deviceEmail);
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "decline", view.Digest, Guid.NewGuid()));
    }

    private static async Task<(Guid Session, ApiClient Device)> StartDeviceSessionAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, Guid work, EstimateResponse estimate)
    {
        var deviceEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var (session, device) = await StartSessionAsync(fixture, shop, owner, work, estimate, deviceEmail);
        return (session, device);
    }

    private static async Task<HttpResponseMessage> DecideRawAsync(ApiClient device, Guid session, string decision)
    {
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        return await DecideAsync(device, session, decision, view.Digest, Guid.NewGuid());
    }
}
