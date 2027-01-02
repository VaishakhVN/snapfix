using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Estimates;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Inventory;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Inventory.Domain;
using SnapFix.IntegrationTests.Estimates;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// A shop of its own with pricing terms, an owner and a technician signed in, and the steps the part tests share (ADR 0027): parts with
/// stock, work orders with approved part lines, uses, returns and waivers.
/// </summary>
internal sealed class PartShop : IAsyncDisposable
{
    private readonly IntegrationFixture _fixture;
    private int _hour = 9;

    private PartShop(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, ApiClient technician, string technicianEmail)
    {
        _fixture = fixture;
        Shop = shop;
        Owner = owner;
        Technician = technician;
        TechnicianEmail = technicianEmail;
    }

    public BookingTests.BookingShop Shop { get; }

    public ApiClient Owner { get; }

    /// <summary>The staff member every work order of this shop is assigned to.</summary>
    public ApiClient Technician { get; }

    public string TechnicianEmail { get; }

    public Guid TenantId => Shop.TenantId;

    public static async Task<PartShop> StartAsync(IntegrationFixture fixture)
    {
        var shop = await BookingTests.StartAsync(fixture);
        var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        await ApprovalScenario.SetTermsAsync(owner);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        return new PartShop(fixture, shop, owner, await SignedInAsync(shop, technicianEmail), technicianEmail);
    }

    /// <summary>Another staff member of the shop, whom no work order is assigned to.</summary>
    public async Task<ApiClient> ColleagueAsync() => await SignedInAsync(Shop, await Shop.Account.AddStaffAsync(_fixture.Api.Services));

    public async Task<ApiClient> CounterDeviceAsync() =>
        await SignedInAsync(Shop, await Shop.Account.AddCounterDeviceAsync(_fixture.Api.Services));

    // Stock

    /// <summary>Adds a part and receives its stock, if any.</summary>
    public async Task<Guid> PartAsync(string sku, params (int Quantity, decimal UnitCost)[] receipts)
    {
        var response = await Owner.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest(sku, $"Part {sku}", null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var part = (await response.Content.ReadFromJsonAsync<PartResponse>(Ct))!.Id;
        foreach (var (quantity, unitCost) in receipts)
        {
            await ReceiveAsync(Owner, part, quantity, unitCost);
        }

        return part;
    }

    public static async Task ReceiveAsync(ApiClient who, Guid part, int quantity, decimal unitCost) =>
        await ApprovalScenario.ExpectOkAsync<StockLevelResponse>(
            await who.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, quantity, unitCost), Ct));

    /// <summary>The owner finds units that the stock did not have.</summary>
    public async Task CountedUpAsync(Guid part, int quantity, decimal unitCost) =>
        await ApprovalScenario.ExpectOkAsync<OwnerStockLevelResponse>(await Owner.Http.PostAsJsonAsync(
            $"/api/inventory/parts/{part}/count-up", new AdjustStockRequest(Guid.NewGuid(), quantity, "Found on another shelf", unitCost), Ct));

    /// <summary>
    /// Receives stock and takes back the fill it asked for, in one transaction. This is the state between a receipt and its fill, for as
    /// long as a test needs it: no runner can fill the part until something else asks for it.
    /// </summary>
    public async Task ReceiveWithoutFillAsync(Guid part, int quantity)
    {
        var owner = await IdOfAsync(_fixture, Shop.Account.OwnerEmail);
        await Shop.RunAsync(async services =>
        {
            Assert.True((await services.GetRequiredService<InventoryCommands>()
                .RecordAsync(ShelfChange.Receipt(Guid.NewGuid(), part, quantity, 2m, owner), Ct)).Succeeded);
            await services.GetRequiredService<AppDbContext>().Database.ExecuteSqlAsync(
                $"DELETE FROM jobs WHERE tenant_id = {TenantId} AND kind = {StockFill.Kind} AND status = 'Pending'", Ct);
            return true;
        });
    }

    public async Task ArchiveAsync(Guid part, bool archived = true) =>
        await ApprovalScenario.ExpectOkAsync<PartResponse>(
            await Owner.Http.PostAsync($"/api/inventory/parts/{part}/{(archived ? "archive" : "unarchive")}", null, Ct));

    /// <summary>An active part's stock, as the owner sees it.</summary>
    public async Task<OwnerStockLevelResponse> StockAsync(Guid part) =>
        (await ApprovalScenario.ExpectOkAsync<List<OwnerStockLevelResponse>>(await Owner.Http.GetAsync("/api/inventory/stock/costs", Ct)))
            .Single(s => s.PartId == part);

    /// <summary>The part's history, newest first.</summary>
    public async Task<List<OwnerMovementResponse>> MovementsAsync(Guid part) =>
        await ApprovalScenario.ExpectOkAsync<List<OwnerMovementResponse>>(
            await Owner.Http.GetAsync($"/api/inventory/parts/{part}/movements", Ct));

    public async Task<ReconciliationResponse> ReconcileAsync() =>
        await ApprovalScenario.ExpectOkAsync<ReconciliationResponse>(await Owner.Http.GetAsync("/api/inventory/reconciliation", Ct));

    /// <summary>Every stored figure agrees with the movements that explain it (ADR 0027, R9).</summary>
    public async Task AssertBalancedAsync()
    {
        var report = await ReconcileAsync();
        Assert.True(report.Balanced, string.Join("; ", report.Findings.Select(f => $"{f.Sku}: {f.Problem}")));
    }

    // Work orders and estimates

    /// <summary>A work order that is diagnosed, with an estimate of the part lines confirmed.</summary>
    public async Task<(Guid Work, EstimateResponse Estimate)> ConfirmedAsync(params (Guid Part, int Quantity)[] lines)
    {
        var work = await DiagnosedAsync();
        return (work, await ConfirmLinesAsync(work, lines));
    }

    /// <summary>A work order that is diagnosed and has no estimate yet.</summary>
    public async Task<Guid> DiagnosedAsync()
    {
        var work = await ApprovalScenario.DiagnosingAsync(Shop, Owner, Technician, TechnicianEmail, _hour++);
        await WrittenNoteAsync(Technician, work.Id, "Diagnosis", "The port is loose.", work.Version);
        return work.Id;
    }

    /// <summary>Drafts an estimate of the part lines on the work order and confirms it.</summary>
    public async Task<EstimateResponse> ConfirmLinesAsync(Guid work, params (Guid Part, int Quantity)[] lines) =>
        await ConfirmLinesAsync(
            work, [.. lines.Select(l => new EstimateLineRequest("Part", null, null, l.Quantity, 10m, 10m, l.Part))]);

    public async Task<EstimateResponse> ConfirmLinesAsync(Guid work, IReadOnlyList<EstimateLineRequest> lines)
    {
        var draft = await DraftLinesAsync(work, lines);
        return await ApprovalScenario.ExpectOkAsync<EstimateResponse>(await Owner.Http.PostAsJsonAsync(
            $"/api/estimates/{draft.Id}/confirm",
            new ConfirmRequest(await VersionAsync(work), draft.Version, DateTimeOffset.UtcNow.AddDays(7)),
            Ct));
    }

    /// <summary>An estimate of the lines that is still a draft.</summary>
    public async Task<EstimateResponse> DraftLinesAsync(Guid work, IReadOnlyList<EstimateLineRequest> lines)
    {
        var draft = await Owner.Http.PostAsJsonAsync(
            $"/api/work-orders/{work}/estimates", new DraftRequest(await VersionAsync(work)), Ct);
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var created = (await draft.Content.ReadFromJsonAsync<EstimateResponse>(Ct))!;
        return await ApprovalScenario.ExpectOkAsync<EstimateResponse>(await Owner.Http.PutAsJsonAsync(
            $"/api/estimates/{created.Id}",
            new EditDraftRequest(await VersionAsync(work), created.Version, "Charge", null, null, lines),
            Ct));
    }

    /// <summary>The customer approves the estimate at a counter device of its own.</summary>
    public async Task ApproveAsync(Guid work, EstimateResponse estimate) =>
        Assert.Equal("approve", (await ApprovalScenario.ApproveAsync(_fixture, Shop, Owner, work, estimate)).Decision);

    /// <summary>A diagnosed work order with an approved estimate of the part lines.</summary>
    public async Task<Guid> ApprovedAsync(params (Guid Part, int Quantity)[] lines)
    {
        var (work, estimate) = await ConfirmedAsync(lines);
        await ApproveAsync(work, estimate);
        return work;
    }

    /// <summary>The same, with the repair started.</summary>
    public async Task<Guid> InRepairAsync(params (Guid Part, int Quantity)[] lines)
    {
        var work = await ApprovedAsync(lines);
        await MovedAsync(work, "InRepair");
        return work;
    }

    /// <summary>A new estimate of the part lines, which the customer approves. It supersedes the approved one.</summary>
    public async Task<EstimateResponse> ReviseAsync(Guid work, params (Guid Part, int Quantity)[] lines)
    {
        var estimate = await ConfirmLinesAsync(work, lines);
        await ApproveAsync(work, estimate);
        return estimate;
    }

    /// <summary>Opens the counter's approval of the estimate, and returns the decision as a request that the test can send later.</summary>
    public async Task<Func<string, Task<HttpResponseMessage>>> CounterDecisionAsync(Guid work, EstimateResponse estimate)
    {
        var deviceEmail = await Shop.Account.AddCounterDeviceAsync(_fixture.Api.Services);
        var (session, device) = await ApprovalScenario.StartSessionAsync(_fixture, Shop, Owner, work, estimate, deviceEmail);
        var view = await ApprovalScenario.ExpectOkAsync<CounterApprovalResponse>(
            await device.Http.GetAsync("/api/counter/approval", Ct));
        return decision => ApprovalScenario.DecideAsync(device, session, decision, view.Digest, Guid.NewGuid());
    }

    public Task<long> VersionAsync(Guid work) => ApprovalScenario.VersionAsync(Owner, work);

    public async Task<HttpResponseMessage> MoveAsync(Guid work, string to, string? outcome = null) =>
        await TransitionAsync(Owner, work, to, await VersionAsync(work), outcome, to == "Collected" ? "Ana" : null);

    public async Task MovedAsync(Guid work, string to, string? outcome = null) =>
        await ExpectChangedAsync(await MoveAsync(work, to, outcome));

    /// <summary>Takes a work order in repair to ready for collection, as repaired or with the given outcome.</summary>
    public async Task RepairedAsync(Guid work, string outcome = "Repaired")
    {
        await WrittenNoteAsync(Technician, work, "Repair", "What was done.", await VersionAsync(work));
        await MovedAsync(work, "ReadyForCollection", outcome);
    }

    // Uses, returns and waivers

    public async Task<WorkOrderPartsResponse> PartsAsync(Guid work) =>
        await ApprovalScenario.ExpectOkAsync<WorkOrderPartsResponse>(
            await Technician.Http.GetAsync($"/api/work-orders/{work}/parts", Ct));

    /// <summary>What the work order needs of one part, and how much of it is covered.</summary>
    public async Task<WorkOrderPartResponse> NeedAsync(Guid work, Guid part) =>
        (await PartsAsync(work)).Parts.Single(p => p.PartId == part);

    public async Task<HttpResponseMessage> UseAsync(ApiClient who, Guid work, Guid part, int quantity, long? version = null) =>
        await who.Http.PostAsJsonAsync(
            $"/api/work-orders/{work}/parts/consumptions",
            new UsePartsRequest(part, quantity, version ?? await VersionAsync(work)),
            Ct);

    /// <summary>The technician uses units, which must be accepted. Returns the last use recorded.</summary>
    public async Task<PartUseResponse> UsedAsync(Guid work, Guid part, int quantity) =>
        (await ApprovalScenario.ExpectOkAsync<WorkOrderPartsResponse>(await UseAsync(Technician, work, part, quantity))).Uses[^1];

    public async Task<HttpResponseMessage> ReturnAsync(
        ApiClient who, Guid work, Guid use, int quantity, string reason = "Not needed after all", long? version = null) =>
        await who.Http.PostAsJsonAsync(
            $"/api/work-orders/{work}/parts/consumptions/{use}/returns",
            new ReturnPartsRequest(quantity, reason, version ?? await VersionAsync(work)),
            Ct);

    public async Task<WorkOrderPartsResponse> ReturnedAsync(Guid work, Guid use, int quantity) =>
        await ApprovalScenario.ExpectOkAsync<WorkOrderPartsResponse>(await ReturnAsync(Owner, work, use, quantity));

    public async Task<HttpResponseMessage> WaiveAsync(
        ApiClient who, Guid work, Guid part, int quantity, string reason = "The supplier is out of stock", long? version = null) =>
        await who.Http.PostAsJsonAsync(
            $"/api/work-orders/{work}/parts/waivers",
            new WaiveShortfallRequest(part, quantity, reason, version ?? await VersionAsync(work)),
            Ct);

    public async Task<WorkOrderPartsResponse> WaivedAsync(Guid work, Guid part, int quantity) =>
        await ApprovalScenario.ExpectOkAsync<WorkOrderPartsResponse>(await WaiveAsync(Owner, work, part, quantity));

    // Fills

    /// <summary>One fill of the part in a transaction of its own, as the job runner makes it, without a job row.</summary>
    public Task FillAsync(Guid part) => Shop.RunAsync(async services =>
    {
        await FillInAsync(services, part);
        return true;
    });

    /// <summary>The writes of one fill, in the transaction the caller opened and ends.</summary>
    public async Task FillInAsync(IServiceProvider services, Guid part)
    {
        var completion = await services.GetRequiredService<StockFillJob>()
            .HandleAsync(new JobContext(Guid.NewGuid(), TenantId, part, 1), Ct);
        await completion(Ct);
    }

    /// <summary>
    /// Waits until the shop has no fill left, and helps to run them. Every test host has a background runner that claims any shop's
    /// jobs, so an empty queue alone does not say that the last fill has finished. Fills that ask for one another without end fail the
    /// test here, instead of keeping it running.
    /// </summary>
    public async Task SettleFillsAsync()
    {
        var jobs = 0;
        for (var attempt = 0; attempt < 600; attempt++)
        {
            while (await Shop.InScopeAsync(s => s.GetRequiredService<JobRunner>().RunNextAsync(JobLane.Delivery, Ct)))
            {
                Assert.True(++jobs < 500, "The shop's fills ask for one another without end.");
            }

            if (await CountAsync("jobs", $"tenant_id = '{TenantId}' AND kind = '{StockFill.Kind}' AND status IN ('Pending', 'Running')") == 0)
            {
                return;
            }

            await Task.Delay(25, Ct);
        }

        Assert.Fail("The shop's fills did not finish.");
    }

    /// <summary>Holds a row, such as a work order or a part's balance, until the returned connection commits or is disposed.</summary>
    public async Task<NpgsqlConnection> HoldAsync(string table, string condition)
    {
        var holder = await _fixture.OpenTenantTransactionAsync(TenantId, Ct);
        await holder.ExecuteAsync($"SELECT 1 FROM {table} WHERE {condition} FOR UPDATE", Ct);
        return holder;
    }

    // The database

    public async Task<int> CountAsync(string table, string condition) => int.Parse(
        await ReadAsync($"SELECT count(*)::text FROM {table} WHERE {condition}"), System.Globalization.CultureInfo.InvariantCulture);

    public Task<string> ReadAsync(string sql) => _fixture.ReadAsTenantAsync(TenantId, sql, Ct);

    /// <summary>
    /// Everything a part change could write, as one text: the stock and what work orders need of it in full, and the state of the
    /// movements, timelines, work orders, estimates and fills.
    /// </summary>
    public Task<string> StateAsync() => ReadAsync($"""
        SELECT jsonb_build_object(
            'balances', (SELECT jsonb_agg(to_jsonb(b) ORDER BY b.part_id) FROM stock_balances b),
            'demands', (SELECT jsonb_agg(to_jsonb(d) ORDER BY d.id) FROM estimate_part_demands d),
            'movements', (SELECT count(*) FROM stock_movements),
            'events', (SELECT count(*) FROM work_order_events),
            'works', (SELECT jsonb_agg(jsonb_build_array(w.id, w.version, w.status, w.outcome) ORDER BY w.id) FROM work_orders w),
            'estimates', (SELECT jsonb_agg(jsonb_build_array(e.id, e.version, e.status) ORDER BY e.id) FROM estimates e),
            'fills', (SELECT count(*) FROM jobs j WHERE j.tenant_id = '{TenantId}' AND j.kind = '{StockFill.Kind}'))::text
        """);

    /// <summary>Asserts that the request is refused as expected and that the shop's stock, estimates and work orders stay as they were.</summary>
    public async Task ExpectNothingWrittenAsync(Func<Task<HttpResponseMessage>> send, HttpStatusCode status, string? type = null)
    {
        await SettleFillsAsync();
        var before = await StateAsync();
        using var response = await send();
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"Expected {(int)status}, got {(int)response.StatusCode}: {body}");
        if (type is not null)
        {
            Assert.Equal(type, JsonDocument.Parse(body).RootElement.GetProperty("type").GetString());
        }

        Assert.Equal(before, await StateAsync());
    }

    public async ValueTask DisposeAsync()
    {
        Owner.Dispose();
        Technician.Dispose();
        await Shop.DisposeAsync();
    }

    private static async Task<ApiClient> SignedInAsync(BookingTests.BookingShop shop, string email)
    {
        var client = await shop.SignInAsync(email);
        await client.RefreshAntiforgeryTokenAsync(Ct);
        return client;
    }
}
