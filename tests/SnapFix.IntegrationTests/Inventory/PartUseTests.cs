using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// Using parts on a repair (ADR 0027, decision 6, R4, R5 and F1). A use takes reserved units only, never more than the customer approved
/// for the part on the whole work order, under whichever estimate it was made. Every refusal writes nothing.
/// </summary>
public sealed class PartUseTests(IntegrationFixture fixture)
{
    /// <summary>What a field about money in stock would be called.</summary>
    private static readonly string[] CostWords = ["cost", "average", "value", "margin"];

    [Fact]
    public async Task A_use_takes_units_off_the_shelf_and_out_of_the_reservation_at_the_average_cost()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-1", (2, 10m), (2, 20m));
        var work = await shop.InRepairAsync((part, 3));
        var version = await shop.VersionAsync(work);

        var use = await shop.UsedAsync(work, part, 2);

        Assert.Equal((2, 0, 2), (use.Quantity, use.Returned, use.Outstanding));
        Assert.Equal(shop.TechnicianEmail, use.UsedByEmail);
        var parts = await shop.PartsAsync(work);
        Assert.Equal(version + 1, parts.Version);
        var need = Assert.Single(parts.Parts);
        Assert.Equal((3, 1, 2, 0, 0), (need.Approved, need.Reserved, need.Used, need.Waived, need.Shortfall));

        var stock = await shop.StockAsync(part);
        Assert.Equal((2, 1, 30m), (stock.OnHand, stock.Reserved, stock.Value));
        var movement = Assert.Single(await shop.MovementsAsync(part), m => m.Kind == "Consume");
        Assert.Equal((2, 15m, -30m), (movement.Quantity, movement.UnitCost, movement.ValueDelta));
        Assert.Equal((work, shop.TechnicianEmail), (movement.WorkOrderId, movement.ActorEmail));

        var entry = Assert.Single((await DetailAsync(shop.Technician, work)).Events, e => e.Kind == "PartsUsed");
        Assert.Equal(new WorkOrderEventPart(part, "USE-1", "Part USE-1", 2, null), entry.Part);
        Assert.Equal((version + 1, shop.TechnicianEmail), (entry.Version, entry.ActorEmail));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_use_above_what_the_customer_approved_is_refused_however_much_is_in_stock()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-2", (9, 1m));
        var work = await shop.InRepairAsync((part, 2));

        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 3), HttpStatusCode.Conflict, ProblemTypes.PartsExceedApproval);
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Owner, work, part, int.MaxValue), HttpStatusCode.Conflict, ProblemTypes.PartsExceedApproval);

        await shop.UsedAsync(work, part, 2);
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.PartsExceedApproval);
    }

    [Fact]
    public async Task A_part_on_two_lines_is_bounded_by_their_sum_and_each_use_names_its_line()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-3", (5, 2m));
        var work = await shop.InRepairAsync((part, 1), (part, 2));

        await shop.UsedAsync(work, part, 2);
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 2), HttpStatusCode.Conflict, ProblemTypes.PartsExceedApproval);
        await shop.UsedAsync(work, part, 1);

        // The first line takes one unit and the second the rest, so an invoice can cite the line each unit belongs to.
        Assert.Equal("1:1 2:1 2:1", await shop.ReadAsync($"""
            SELECT string_agg(l.position || ':' || m.quantity, ' ' ORDER BY m.occurred_at, l.position)
            FROM stock_movements m JOIN estimate_lines l ON l.id = m.estimate_line_id
            WHERE m.kind = 'Consume' AND m.work_order_id = '{work}'
            """));
        Assert.Equal(3, (await shop.NeedAsync(work, part)).Used);
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Units_used_under_an_earlier_estimate_count_against_the_revised_one()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-4", (9, 2m));
        var work = await shop.InRepairAsync((part, 2));
        await shop.UsedAsync(work, part, 2);

        // The revision approves three in all, of which two are already used: one is left, not three.
        var revised = await shop.ReviseAsync(work, (part, 1), (part, 2));

        var need = await shop.NeedAsync(work, part);
        Assert.Equal((3, 1, 2, 0), (need.Approved, need.Reserved, need.Used, need.Shortfall));
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 2), HttpStatusCode.Conflict, ProblemTypes.PartsExceedApproval);
        await shop.UsedAsync(work, part, 1);
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.PartsExceedApproval);

        // The two earlier units fill the revision's first line and half of its second, so the new unit belongs to the second.
        Assert.Equal("2", await shop.ReadAsync($"""
            SELECT l.position::text FROM stock_movements m JOIN estimate_lines l ON l.id = m.estimate_line_id
            WHERE m.kind = 'Consume' AND m.estimate_id = '{revised.Id}'
            """));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task A_revision_must_cover_what_was_already_used()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-5", (4, 2m));
        var other = await shop.PartAsync("USE-5B", (4, 2m));
        var work = await shop.InRepairAsync((part, 3));
        var use = await shop.UsedAsync(work, part, 2);

        // Less than was used, and not listed at all: neither can be approved, and the approval in force keeps its reservation.
        foreach (var lines in new (Guid, int)[][] { [(part, 1)], [(other, 1)] })
        {
            var decide = await shop.CounterDecisionAsync(work, await shop.ConfirmLinesAsync(work, lines));
            await shop.ExpectNothingWrittenAsync(
                () => decide("approve"), HttpStatusCode.Conflict, ProblemTypes.EstimateOmitsConsumedPart);
        }

        var need = await shop.NeedAsync(work, part);
        Assert.Equal((3, 1, 2), (need.Approved, need.Reserved, need.Used));

        // Once a unit has come back, the smaller estimate covers what is still used.
        await shop.ReturnedAsync(work, use.Id, 1);
        await shop.SettleFillsAsync();
        await shop.ReviseAsync(work, (part, 1));

        need = await shop.NeedAsync(work, part);
        Assert.Equal((1, 0, 1, 0), (need.Approved, need.Reserved, need.Used, need.Shortfall));
        await shop.AssertBalancedAsync();
    }

    [Fact]
    public async Task Only_a_part_of_the_approved_estimate_can_be_used()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-6", (5, 2m));
        var unlisted = await shop.PartAsync("USE-6B", (5, 2m));
        var work = await shop.InRepairAsync((part, 1));
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, unlisted, 1), HttpStatusCode.Conflict, ProblemTypes.PartNotApproved);
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, Guid.NewGuid(), 1), HttpStatusCode.Conflict, ProblemTypes.PartNotApproved);

        // A revision that drops an unused part ends its approval, and gives its reservation back.
        await shop.ReviseAsync(work, (unlisted, 1));
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.PartNotApproved);
        Assert.Equal(0, (await shop.StockAsync(part)).Reserved);
        await shop.UsedAsync(work, unlisted, 1);
    }

    [Fact]
    public async Task A_reservation_that_outlived_its_approval_is_not_used()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-12", (5, 2m));
        var work = await shop.InRepairAsync((part, 1));

        // No command ends an approval and leaves its reservation, so the rows are changed past them.
        await shop.Shop.SqlAsync("UPDATE estimates SET status = 'Completed', ended_at = now()");
        Assert.Equal((true, 1), ((await shop.NeedAsync(work, part)).Open, (await shop.NeedAsync(work, part)).Reserved));

        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.PartNotApproved);
    }

    [Fact]
    public async Task Parts_are_used_only_while_the_work_is_in_repair()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-7", (5, 2m));
        var work = await shop.ApprovedAsync((part, 3));
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.WorkOrderNotInRepair);

        await shop.MovedAsync(work, "InRepair");
        await shop.UsedAsync(work, part, 1);
        await shop.RepairedAsync(work);
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Technician, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.WorkOrderNotInRepair);
        await shop.MovedAsync(work, "Collected");
        await shop.MovedAsync(work, "Closed");
        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(shop.Owner, work, part, 1), HttpStatusCode.Conflict, ProblemTypes.WorkOrderNotInRepair);
    }

    [Fact]
    public async Task Only_the_assigned_technician_or_an_owner_uses_parts()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        using var colleague = await shop.ColleagueAsync();
        using var device = await shop.CounterDeviceAsync();
        var part = await shop.PartAsync("USE-8", (5, 2m));
        var work = await shop.InRepairAsync((part, 2));
        var version = await shop.VersionAsync(work);

        await shop.ExpectNothingWrittenAsync(
            () => shop.UseAsync(colleague, work, part, 1), HttpStatusCode.Forbidden, ProblemTypes.NotTheTechnician);
        await shop.ExpectNothingWrittenAsync(() => shop.UseAsync(device, work, part, 1), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, (await device.Http.GetAsync($"/api/work-orders/{work}/parts", Ct)).StatusCode);

        // A colleague may read what the repair needs; an owner may also record a use.
        Assert.Equal(HttpStatusCode.OK, (await colleague.Http.GetAsync($"/api/work-orders/{work}/parts", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await shop.UseAsync(shop.Owner, work, part, 1, version)).StatusCode);

        // Without the antiforgery header nothing is written either.
        shop.Technician.RemoveAntiforgeryToken();
        await shop.ExpectNothingWrittenAsync(() => shop.UseAsync(shop.Technician, work, part, 1), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_same_request_sent_twice_counts_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-9", (5, 2m));
        var work = await shop.InRepairAsync((part, 2));
        var seen = await shop.VersionAsync(work);

        Assert.Equal(HttpStatusCode.OK, (await shop.UseAsync(shop.Technician, work, part, 1, seen)).StatusCode);
        var repeated = await shop.UseAsync(shop.Technician, work, part, 1, seen);

        var problem = (await repeated.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>(Ct))!;
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        Assert.Equal(ProblemTypes.StaleWorkOrder, problem["type"].GetString());
        Assert.Equal(seen + 1, problem["currentVersion"].GetInt64());
        Assert.Equal(1, (await shop.NeedAsync(work, part)).Used);
    }

    [Fact]
    public async Task A_malformed_use_is_refused_before_anything_is_read()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = Guid.NewGuid();
        string[] bodies =
        [
            $$"""{"partId":"{{part}}","quantity":0,"expectedVersion":9}""",
            $$"""{"partId":"{{part}}","quantity":-1,"expectedVersion":9}""",
            $$"""{"partId":"{{part}}","quantity":1.5,"expectedVersion":9}""",
            $$"""{"partId":"{{part}}","quantity":"1","expectedVersion":9}""",
            $$"""{"partId":"{{part}}","quantity":99999999999,"expectedVersion":9}""",
            $$"""{"partId":"{{part}}","quantity":1,"expectedVersion":0}""",
            $$"""{"partId":"{{part}}","quantity":1}""",
            """{"quantity":1,"expectedVersion":9}""",
        ];

        foreach (var body in bodies)
        {
            // The work order does not exist, so anything but a refusal of the body itself would be a 404.
            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            var refused = await shop.Technician.Http.PostAsync($"/api/work-orders/{Guid.NewGuid()}/parts/consumptions", content, Ct);
            Assert.True(HttpStatusCode.BadRequest == refused.StatusCode, $"{body} got {(int)refused.StatusCode}.");
        }
    }

    [Fact]
    public async Task Another_shop_reaches_neither_the_work_orders_parts_nor_their_uses()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        await using var other = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-10", (5, 2m));
        var work = await shop.InRepairAsync((part, 3));
        var use = await shop.UsedAsync(work, part, 1);
        var version = await shop.VersionAsync(work);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.Http.GetAsync($"/api/work-orders/{work}/parts", Ct)).StatusCode);
        await shop.ExpectNothingWrittenAsync(() => other.UseAsync(other.Owner, work, part, 1, version), HttpStatusCode.NotFound);
        await shop.ExpectNothingWrittenAsync(
            () => other.ReturnAsync(other.Owner, work, use.Id, 1, version: version), HttpStatusCode.NotFound);
        await shop.ExpectNothingWrittenAsync(
            () => other.WaiveAsync(other.Owner, work, part, 1, version: version), HttpStatusCode.NotFound);

        // Nor can it use or return this shop's part on a work order of its own.
        var ownPart = await other.PartAsync("USE-10", (5, 2m));
        var ownWork = await other.InRepairAsync((ownPart, 1));
        await other.ExpectNothingWrittenAsync(
            () => other.UseAsync(other.Technician, ownWork, part, 1), HttpStatusCode.Conflict, ProblemTypes.PartNotApproved);
        await other.ExpectNothingWrittenAsync(() => other.ReturnAsync(other.Owner, ownWork, use.Id, 1), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Nothing_that_staff_read_about_a_work_orders_parts_has_a_cost()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("USE-11", (5, 731.17m));
        var work = await shop.InRepairAsync((part, 3));
        var used = await (await shop.UseAsync(shop.Technician, work, part, 1)).Content.ReadAsStringAsync(Ct);
        var use = JsonSerializer.Deserialize<WorkOrderPartsResponse>(used, JsonSerializerOptions.Web)!.Uses.Single();
        await shop.ReturnedAsync(work, use.Id, 1);

        var read = await shop.Technician.Http.GetStringAsync($"/api/work-orders/{work}/parts", Ct);
        var detail = await shop.Technician.Http.GetStringAsync($"/api/work-orders/{work}", Ct);

        foreach (var body in new[] { used, read, detail })
        {
            Assert.DoesNotContain("731.17", body);
            Assert.DoesNotContain(
                PropertyNames(JsonDocument.Parse(body).RootElement),
                name => CostWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private static IEnumerable<string> PropertyNames(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => PropertyNames(p.Value).Prepend(p.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(PropertyNames),
        _ => [],
    };
}
