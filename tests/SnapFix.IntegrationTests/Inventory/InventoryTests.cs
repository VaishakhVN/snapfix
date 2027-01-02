using System.Net;
using System.Net.Http.Json;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// Parts and stock (ADR 0027): roles and cost visibility, the refusals, the database's own rules and the tenant boundary. Each test
/// starts its own shop.
/// </summary>
public sealed class InventoryTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_owner_adds_a_part_and_staff_are_refused()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        using var staff = await SignedInAsync(shop, await shop.Account.AddStaffAsync(fixture.Api.Services));

        var refused = await staff.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest("BRK-01", "Brake pad", 2), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var created = await owner.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest("BRK-01", "Brake pad", 2), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var part = (await created.Content.ReadFromJsonAsync<PartResponse>(Ct))!;
        Assert.Equal("BRK-01", part.Sku);
        Assert.Equal(1, part.Version);
    }

    [Fact]
    public async Task A_sku_is_unique_within_the_shop_ignoring_case_and_may_repeat_in_another_shop()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var other = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        using var elsewhere = await SignedInAsync(other, other.Account.OwnerEmail);

        Assert.Equal(HttpStatusCode.Created, (await owner.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest("oil-5w", "Oil", null), Ct)).StatusCode);

        var taken = await owner.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest("OIL-5W", "Other oil", null), Ct);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal(ProblemTypes.SkuTaken, await TypeAsync(taken));

        Assert.Equal(HttpStatusCode.Created, (await elsewhere.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest("OIL-5W", "Oil", null), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_malformed_sku_is_refused_before_anything_is_written()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);

        var response = await owner.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest("bad sku!", "Part", null), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Staff_receipts_return_no_cost_and_the_owner_sees_the_weighted_average()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        using var staff = await SignedInAsync(shop, await shop.Account.AddStaffAsync(fixture.Api.Services));
        var part = await CreatePartAsync(owner, "FLT-1", null);

        var first = await staff.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 10, 2m), Ct);
        var second = await staff.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 10, 3m), Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var body = await second.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.DoesNotContain("unitCost", body);
        Assert.DoesNotContain("averageCost", body);
        Assert.DoesNotContain("value", body);

        var levels = await owner.Http.GetFromJsonAsync<List<OwnerStockLevelResponse>>("/api/inventory/stock/costs", Ct);
        var level = Assert.Single(levels!, l => l.PartId == part);
        Assert.Equal(20, level.OnHand);
        Assert.Equal(50m, level.Value);
        Assert.Equal(2.5m, level.AverageCost);
    }

    [Fact]
    public async Task Staff_cannot_count_stock_write_it_off_archive_a_part_or_read_any_cost()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        using var staff = await SignedInAsync(shop, await shop.Account.AddStaffAsync(fixture.Api.Services));
        var part = await CreatePartAsync(owner, "CAB-2", null);
        Assert.Equal(HttpStatusCode.OK, (await staff.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 4, 1m), Ct)).StatusCode);

        var up = new AdjustStockRequest(Guid.NewGuid(), 1, "Found", 1m);
        var down = new AdjustStockRequest(Guid.NewGuid(), 1, "Damaged", null);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/count-up", up, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/count-down", down, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/write-off", down, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/archive", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.GetAsync("/api/inventory/stock/costs", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.GetAsync($"/api/inventory/parts/{part}/movements", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.GetAsync("/api/inventory/reconciliation", Ct)).StatusCode);

        // Only the receipt changed the stock.
        Assert.Equal("Receipt", Assert.Single((await owner.Http.GetFromJsonAsync<List<OwnerMovementResponse>>($"/api/inventory/parts/{part}/movements", Ct))!).Kind);
    }

    [Fact]
    public async Task Counting_down_past_the_stock_on_hand_is_refused_and_writes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "HOS-3", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 3, 4m), Ct)).StatusCode);

        var refused = await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/count-down", new AdjustStockRequest(Guid.NewGuid(), 4, "Too many", null), Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.InsufficientStock, await TypeAsync(refused));

        var accepted = await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/count-down", new AdjustStockRequest(Guid.NewGuid(), 1, "Damaged", null), Ct);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var level = (await accepted.Content.ReadFromJsonAsync<OwnerStockLevelResponse>(Ct))!;
        Assert.Equal(2, level.OnHand);
        Assert.Equal(8m, level.Value);
    }

    [Fact]
    public async Task An_archived_part_takes_no_receipt_and_archiving_twice_changes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "OLD-9", null);

        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/archive", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/archive", new { }, Ct)).StatusCode);

        var refused = await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 1, 1m), Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.PartArchived, await TypeAsync(refused));

        var parts = await owner.Http.GetFromJsonAsync<List<PartResponse>>("/api/inventory/parts", Ct);
        Assert.DoesNotContain(parts!, p => p.Id == part);
    }

    [Fact]
    public async Task Low_stock_lists_parts_at_or_below_their_reorder_level_including_parts_with_no_stock()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var low = await CreatePartAsync(owner, "LOW-1", 5);
        var empty = await CreatePartAsync(owner, "NIL-1", 1);
        var unset = await CreatePartAsync(owner, "FREE-1", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), low, 3, 1m), Ct)).StatusCode);

        var list = await owner.Http.GetFromJsonAsync<List<StockLevelResponse>>("/api/inventory/stock/low", Ct);
        Assert.Contains(list!, l => l.PartId == low);
        Assert.Contains(list!, l => l.PartId == empty);
        Assert.DoesNotContain(list!, l => l.PartId == unset);
    }

    [Fact]
    public async Task A_stale_part_edit_is_refused_and_the_sku_cannot_change()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "EDT-1", null);

        var stale = await owner.Http.PutAsJsonAsync($"/api/inventory/parts/{part}", new UpdatePartRequest(7, "Renamed", 2), Ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(ProblemTypes.StaleEdit, await TypeAsync(stale));

        var updated = await owner.Http.PutAsJsonAsync($"/api/inventory/parts/{part}", new UpdatePartRequest(1, "Renamed", 2), Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var response = (await updated.Content.ReadFromJsonAsync<PartResponse>(Ct))!;
        Assert.Equal("EDT-1", response.Sku);
        Assert.Equal(2, response.Version);
    }

    [Fact]
    public async Task Another_shop_cannot_read_or_change_a_part_or_its_stock()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var other = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        using var intruder = await SignedInAsync(other, other.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "PRV-1", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 2, 1m), Ct)).StatusCode);

        var stock = await intruder.Http.GetFromJsonAsync<List<OwnerStockLevelResponse>>("/api/inventory/stock/costs", Ct);
        Assert.DoesNotContain(stock!, l => l.PartId == part);

        var put = await intruder.Http.PutAsJsonAsync($"/api/inventory/parts/{part}", new UpdatePartRequest(1, "Mine", null), Ct);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        var receive = await intruder.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 1, 1m), Ct);
        Assert.Equal(HttpStatusCode.NotFound, receive.StatusCode);
    }

    [Fact]
    public async Task Movements_are_append_only_in_the_database_and_negative_stock_is_refused_there()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "DBX-1", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 1, 1m), Ct)).StatusCode);

        Assert.Equal("42501", await RefusedAsync(shop, "UPDATE stock_movements SET quantity = 9"));
        Assert.Equal("42501", await RefusedAsync(shop, "DELETE FROM stock_movements"));
        Assert.Equal("42501", await RefusedAsync(shop, "TRUNCATE stock_movements"));
        Assert.Equal("23514", await RefusedAsync(shop, $"UPDATE stock_balances SET on_hand = -1 WHERE part_id = '{part}'"));
        Assert.Equal("23514", await RefusedAsync(shop, $"UPDATE stock_balances SET reserved = 5 WHERE part_id = '{part}'"));
    }

    [Fact]
    public async Task The_ledger_reconciles_with_every_balance_after_receipts_and_counts()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "REC-1", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 7, 1.33m), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/count-up", new AdjustStockRequest(Guid.NewGuid(), 2, "Found", 0.67m), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/count-down", new AdjustStockRequest(Guid.NewGuid(), 4, "Lost", null), Ct)).StatusCode);

        var report = await owner.Http.GetFromJsonAsync<ReconciliationResponse>("/api/inventory/reconciliation", Ct);
        Assert.True(report!.Balanced, string.Join("; ", report.Findings.Select(f => f.Problem)));
    }

    [Fact]
    public async Task Each_movement_records_who_moved_the_stock_and_its_cost_and_reason_for_the_owner()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "AUD-1", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 2, 5m), Ct)).StatusCode);

        var history = await owner.Http.GetFromJsonAsync<List<OwnerMovementResponse>>($"/api/inventory/parts/{part}/movements", Ct);
        var receipt = Assert.Single(history!);
        Assert.Equal("Receipt", receipt.Kind);
        Assert.Equal(5m, receipt.UnitCost);
        Assert.Equal(10m, receipt.ValueDelta);
        Assert.Equal(2, receipt.OnHandAfter);
    }

    [Fact]
    public async Task A_restored_part_takes_stock_again_and_archived_parts_are_listed_apart()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var other = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        using var staff = await SignedInAsync(shop, await shop.Account.AddStaffAsync(fixture.Api.Services));
        using var intruder = await SignedInAsync(other, other.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "RST-1", null);
        var active = await CreatePartAsync(owner, "RST-2", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsync($"/api/inventory/parts/{part}/archive", null, Ct)).StatusCode);

        // Everyone who reads the catalogue may see which parts are archived, and only the owner restores one.
        Assert.Equal([part], (await staff.Http.GetFromJsonAsync<List<PartResponse>>("/api/inventory/parts?archived=true", Ct))!.Select(p => p.Id));
        Assert.Equal([active], (await staff.Http.GetFromJsonAsync<List<PartResponse>>("/api/inventory/parts", Ct))!.Select(p => p.Id));
        var restore = $"/api/inventory/parts/{part}/unarchive";
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Http.PostAsync(restore, null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.Http.PostAsync(restore, null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Http.PostAsync($"/api/inventory/parts/{Guid.NewGuid()}/unarchive", null, Ct)).StatusCode);

        // Restoring it twice is restoring it once.
        var versions = new List<long>();
        for (var time = 0; time < 2; time++)
        {
            var restored = (await (await owner.Http.PostAsync(restore, null, Ct)).Content.ReadFromJsonAsync<PartResponse>(Ct))!;
            Assert.False(restored.Archived);
            versions.Add(restored.Version);
        }

        Assert.Equal([3L, 3L], versions);
        Assert.Equal(HttpStatusCode.OK, (await staff.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 1, 1m), Ct)).StatusCode);
    }

    [Fact]
    public async Task The_limit_of_active_parts_holds_for_a_new_part_and_for_a_restored_one()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var archived = await CreatePartAsync(owner, "FULL-1", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsync($"/api/inventory/parts/{archived}/archive", null, Ct)).StatusCode);
        await shop.SqlAsync($"""
            INSERT INTO parts (id, tenant_id, sku, name, version, created_at)
            SELECT gen_random_uuid(), '{shop.TenantId}', 'N-' || n, 'Part ' || n, 1, now() FROM generate_series(1, {ListLimits.ActiveParts}) n
            """);

        var created = await owner.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest("FULL-2", "One more", null), Ct);
        var restored = await owner.Http.PostAsync($"/api/inventory/parts/{archived}/unarchive", null, Ct);

        Assert.Equal([HttpStatusCode.Conflict, HttpStatusCode.Conflict], new[] { created.StatusCode, restored.StatusCode });
        Assert.Equal([archived], (await owner.Http.GetFromJsonAsync<List<PartResponse>>("/api/inventory/parts?archived=true", Ct))!.Select(p => p.Id));
    }

    [Fact]
    public async Task What_a_person_enters_for_stock_is_bounded_and_nothing_else_is_stored()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await SignedInAsync(shop, shop.Account.OwnerEmail);
        var part = await CreatePartAsync(owner, "MAX-1", null);

        // The part exists and the owner may do all of this, so each answer is about the body alone.
        var long201 = new string('x', 201);
        var id = $"\"submissionId\":\"{Guid.NewGuid()}\"";
        (string Path, string Body)[] refused =
        [
            ("receipts", $$"""{{{id}},"partId":"{{part}}","quantity":0,"unitCost":1}"""),
            ("receipts", $$"""{{{id}},"partId":"{{part}}","quantity":1000001,"unitCost":1}"""),
            ("receipts", $$"""{{{id}},"partId":"{{part}}","quantity":1,"unitCost":-0.01}"""),
            ("receipts", $$"""{{{id}},"partId":"{{part}}","quantity":1,"unitCost":1.005}"""),
            ("receipts", $$"""{{{id}},"partId":"{{part}}","quantity":1,"unitCost":1000000.01}"""),
            ("receipts", $$"""{{{id}},"partId":"{{part}}","quantity":1}"""),
            ($"parts/{part}/count-up", $$"""{{{id}},"quantity":1,"reason":"Found"}"""),
            ($"parts/{part}/count-up", $$"""{{{id}},"quantity":1,"reason":"Found","unitCost":0.001}"""),
            ($"parts/{part}/count-up", $$"""{{{id}},"quantity":1,"reason":null,"unitCost":1}"""),
            ($"parts/{part}/count-down", $$"""{{{id}},"quantity":1,"reason":"   "}"""),
            ($"parts/{part}/count-down", $$"""{{{id}},"quantity":1,"reason":"{{long201}}"}"""),
            ($"parts/{part}/write-off", $$"""{{{id}},"quantity":1,"reason":"two\nlines"}"""),
            ($"parts/{part}/write-off", $$"""{{{id}},"quantity":1,"reason":"nul \u0000"}"""),
            ("receipts", $$"""{"partId":"{{part}}","quantity":1,"unitCost":1}"""),
            ("receipts", $$"""{"submissionId":"{{Guid.Empty}}","partId":"{{part}}","quantity":1,"unitCost":1}"""),
            ($"parts/{part}/count-up", """{"quantity":1,"reason":"Found","unitCost":1}"""),
            ($"parts/{part}/write-off", $$"""{"submissionId":"{{Guid.Empty}}","quantity":1,"reason":"Dropped"}"""),
            ("parts", """{"sku":null,"name":"Part"}"""),
            ("parts", """{"sku":"MAX-2\n","name":"Part"}"""),
            ("parts", """{"sku":"MAX-2","name":null}"""),
            ("parts", """{"sku":"MAX-2","name":"nul \u0000"}"""),
            ("parts", """{"sku":"MAX-2","name":"Part","reorderLevel":-1}"""),
        ];
        foreach (var (path, body) in refused)
        {
            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            var response = await owner.Http.PostAsync($"/api/inventory/{path}", content, Ct);
            Assert.True(HttpStatusCode.BadRequest == response.StatusCode, $"{path} {body} got {(int)response.StatusCode}.");
        }

        Assert.Equal("1/0", await fixture.ReadAsTenantAsync(
            shop.TenantId, "SELECT (SELECT count(*) FROM parts) || '/' || (SELECT count(*) FROM stock_movements)", Ct));

        // The largest stock at the highest cost is stored exactly, and not one unit more.
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 1_000_000, 1_000_000m), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Http.PostAsJsonAsync("/api/inventory/receipts", new ReceiveStockRequest(Guid.NewGuid(), part, 1, 1m), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/count-up", new AdjustStockRequest(Guid.NewGuid(), 1, "Found", 1m), Ct)).StatusCode);
        var level = Assert.Single((await owner.Http.GetFromJsonAsync<List<OwnerStockLevelResponse>>("/api/inventory/stock/costs", Ct))!);
        Assert.Equal((1_000_000, 1_000_000_000_000m), (level.OnHand, level.Value));
        Assert.Single((await owner.Http.GetFromJsonAsync<List<OwnerMovementResponse>>($"/api/inventory/parts/{part}/movements", Ct))!);
    }

    private static async Task<Guid> CreatePartAsync(ApiClient owner, string sku, int? reorderLevel)
    {
        var response = await owner.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest(sku, $"Part {sku}", reorderLevel), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PartResponse>(Ct))!.Id;
    }

    private static async Task<ApiClient> SignedInAsync(BookingTests.BookingShop shop, string email)
    {
        var client = await shop.SignInAsync(email);
        await client.RefreshAntiforgeryTokenAsync(Ct);
        return client;
    }

    private static async Task<string?> TypeAsync(HttpResponseMessage response)
    {
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return document.RootElement.TryGetProperty("type", out var type) ? type.GetString() : null;
    }

    private async Task<string> RefusedAsync(BookingTests.BookingShop shop, string sql)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => connection.ExecuteAsync(sql, Ct));
        return error.SqlState;
    }
}
