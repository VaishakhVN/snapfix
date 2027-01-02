using Npgsql;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Inventory;

/// <summary>
/// The database's own rules for stock (ADR 0027, decisions 3, 4 and 14, F1, F10, F13 and F14). Raw SQL as the application's role breaks
/// one rule at a time, and the test names the constraint that refuses it, so that no other one can answer for it.
/// </summary>
public sealed class StockDatabaseTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task A_part_and_its_balance_keep_their_own_limits()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        await using var other = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("DB-0", (1, 1m));
        var foreign = await other.PartAsync("DB-0");

        await ExpectAsync(shop, "ck_parts_sku", "UPDATE parts SET sku = 'DB 0'");
        await ExpectAsync(shop, "ck_parts_name", "UPDATE parts SET name = ''");
        await ExpectAsync(shop, "ck_parts_reorder", "UPDATE parts SET reorder_level = -1");
        await ExpectAsync(shop, "ck_parts_version", "UPDATE parts SET version = 0");
        await ExpectAsync(
            shop, "ux_parts_sku_ci",
            "INSERT INTO parts (id, tenant_id, sku, name, version, created_at) SELECT gen_random_uuid(), tenant_id, 'db-0', name, 1, now() FROM parts");
        await ExpectAsync(shop, "ck_stock_balances_on_hand", "UPDATE stock_balances SET on_hand = -1, value = 0");
        await ExpectAsync(shop, "ck_stock_balances_version", $"UPDATE stock_balances SET version = 0 WHERE part_id = '{part}'");
        await ExpectAsync(
            shop, "fk_stock_balances_parts_tenant_id_part_id",
            $"INSERT INTO stock_balances (tenant_id, part_id, on_hand, reserved, value, version) VALUES ('{shop.TenantId}', '{foreign}', 0, 0, 0, 1)");
    }

    [Fact]
    public async Task A_balance_is_never_negative_nor_reserved_beyond_the_shelf()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("DB-1", (3, 2m));
        await shop.ApprovedAsync((part, 2));

        await ExpectAsync(shop, "ck_stock_balances_reserved", "UPDATE stock_balances SET on_hand = 1, value = 1");
        await ExpectAsync(shop, "ck_stock_balances_reserved", "UPDATE stock_balances SET reserved = 4");
        await ExpectAsync(shop, "ck_stock_balances_reserved", "UPDATE stock_balances SET reserved = -1");
        await ExpectAsync(shop, "ck_stock_balances_value", "UPDATE stock_balances SET value = -0.0001");
        await ExpectAsync(shop, "ck_stock_balances_value", "UPDATE stock_balances SET on_hand = 0, reserved = 0");
    }

    [Fact]
    public async Task A_demand_never_covers_more_than_was_approved_and_holds_nothing_once_released()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("DB-2", (3, 2m));
        var work = await shop.ApprovedAsync((part, 2));

        foreach (var (column, others) in new[] { ("reserved_total", ""), ("consumed_total", "reserved_total = 0, "), ("waived_total", "reserved_total = 0, ") })
        {
            await ExpectAsync(shop, "ck_estimate_part_demands_totals", $"UPDATE estimate_part_demands SET {others}{column} = 3");
            await ExpectAsync(shop, "ck_estimate_part_demands_totals", $"UPDATE estimate_part_demands SET {others}{column} = -1");
        }

        await ExpectAsync(
            shop, "ck_estimate_part_demands_totals",
            "UPDATE estimate_part_demands SET reserved_total = 1, consumed_total = 1, waived_total = 1");
        await ExpectAsync(shop, "ck_estimate_part_demands_approved", "UPDATE estimate_part_demands SET reserved_total = 0, approved_total = 0");
        await ExpectAsync(shop, "ck_estimate_part_demands_version", "UPDATE estimate_part_demands SET version = 0");
        await ExpectAsync(shop, "ck_estimate_part_demands_released", "UPDATE estimate_part_demands SET released_at = now()");
        await ExpectAsync(
            shop, "ck_estimate_part_demands_released",
            "UPDATE estimate_part_demands SET released_at = now(), reserved_total = 0, waived_total = 1");

        // One row for each work order and part, for good: a second would let the same units be counted twice.
        await ExpectAsync(
            shop, "ux_estimate_part_demands_work_order_part",
            $"""
            INSERT INTO estimate_part_demands (id, tenant_id, estimate_id, work_order_id, part_id, approved_total, reserved_total, approved_at, released_at)
            SELECT gen_random_uuid(), tenant_id, estimate_id, work_order_id, part_id, 2, 0, now(), now()
            FROM estimate_part_demands WHERE work_order_id = '{work}'
            """);

        // It belongs to an estimate of its own work order, and to a part of its own shop.
        await using var other = await PartShop.StartAsync(fixture);
        var foreign = await other.PartAsync("DB-2");
        var second = await shop.DiagnosedAsync();
        await ExpectAsync(
            shop, "fk_estimate_part_demands_estimates_tenant_id_estimate_id_work_",
            $"UPDATE estimate_part_demands SET work_order_id = '{second}'");
        await ExpectAsync(
            shop, "fk_estimate_part_demands_parts_tenant_id_part_id", $"UPDATE estimate_part_demands SET part_id = '{foreign}'");
    }

    [Fact]
    public async Task Only_a_part_line_names_a_part_and_it_names_one_of_its_own_shop()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        await using var other = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("DB-3");
        var foreign = await other.PartAsync("DB-3");

        // Lines change only in a draft, so that nothing but the rule itself can refuse these.
        await shop.DraftLinesAsync(await shop.DiagnosedAsync(), [new EstimateLineRequest("Part", null, null, 1, 10m, 10m, part)]);

        foreach (var wrong in new[]
        {
            "part_id = NULL", "part_sku = NULL", "part_id = NULL, part_sku = NULL", "part_sku = 'DB 3'",
            "kind = 'Other'", "kind = 'Other', part_id = NULL", "kind = 'Other', part_sku = NULL",
        })
        {
            await ExpectAsync(shop, "ck_estimate_lines_part", $"UPDATE estimate_lines SET {wrong}");
        }

        await ExpectAsync(shop, "ck_estimate_lines_service", "UPDATE estimate_lines SET service_id = gen_random_uuid()");
        await ExpectAsync(shop, "ck_estimate_lines_kind", "UPDATE estimate_lines SET kind = 'Bundle'");
        await ExpectAsync(shop, "fk_estimate_lines_parts_tenant_id_part_id", $"UPDATE estimate_lines SET part_id = '{foreign}'");
        await shop.Shop.SqlAsync("UPDATE estimate_lines SET kind = 'Other', part_id = NULL, part_sku = NULL");

        // A digest has one of the two formats the application can render.
        await ExpectAsync(
            shop, "ck_estimates_digest_version",
            """
            INSERT INTO estimates (id, tenant_id, work_order_id, number, status, version, charge_mode, created_by_user_id, created_at, digest_version)
            SELECT gen_random_uuid(), tenant_id, work_order_id, 9, 'Draft', 1, 'Charge', created_by_user_id, now(), 3 FROM estimates
            """);
    }

    [Fact]
    public async Task Each_kind_of_movement_names_exactly_what_it_was_for()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var row = await MovementAsync(shop);

        // What a shelf change, a change for an estimate, a use and a return must name, and must not.
        var complete = new Dictionary<string, string[]>
        {
            ["Receipt"] = [],
            ["AdjustIn"] = [],
            ["AdjustOut"] = [],
            ["WriteOff"] = [],
            ["Reserve"] = ["work_order_id", "estimate_id"],
            ["Release"] = ["work_order_id", "estimate_id"],
            ["Waive"] = ["work_order_id", "estimate_id"],
            ["Consume"] = ["work_order_id", "estimate_id", "estimate_line_id"],
            ["Return"] = ["work_order_id", "estimate_id", "estimate_line_id", "consumption_id"],
        };
        string[] links = ["work_order_id", "estimate_id", "estimate_line_id", "consumption_id"];
        foreach (var (kind, named) in complete)
        {
            var valid = row.Of(kind) with { Links = [.. named] };
            await shop.Shop.SqlAsync(valid.Insert());
            foreach (var link in links)
            {
                var wrong = named.Contains(link) ? named.Where(l => l != link) : named.Append(link);
                await ExpectAsync(shop, "ck_stock_movements_link", (valid with { Links = [.. wrong] }).Insert());
            }
        }
    }

    [Fact]
    public async Task Each_kind_of_movement_carries_its_own_cost_sign_reason_and_actor()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var row = await MovementAsync(shop);

        // Each kind with a reason where a person must give one, a cost where there is one, and the sign of its value.
        foreach (var kind in new[] { "Receipt", "AdjustIn", "AdjustOut", "WriteOff", "Reserve", "Release", "Waive", "Consume", "Return" })
        {
            var valid = row.Of(kind);
            await ExpectAsync(shop, "ck_stock_movements_cost", (valid with { Reason = valid.Reason is null ? "Because" : null }).Insert());
            await ExpectAsync(shop, "ck_stock_movements_cost", (valid with { UnitCost = valid.UnitCost is null ? "1" : null }).Insert());
            await ExpectAsync(
                shop, "ck_stock_movements_cost", (valid with { ValueDelta = valid.ValueDelta is "0" ? "1" : Negated(valid.ValueDelta) }).Insert());
            await ExpectAsync(shop, "ck_stock_movements_quantity", (valid with { Quantity = 0 }).Insert());
            if (kind != "Reserve")
            {
                await ExpectAsync(shop, "ck_stock_movements_actor", (valid with { Actor = null }).Insert());
            }
        }

        await shop.Shop.SqlAsync((row.Of("Reserve") with { Actor = null }).Insert());
        await ExpectAsync(shop, "ck_stock_movements_cost", (row.Of("Consume") with { UnitCost = "-1" }).Insert());
        await ExpectAsync(shop, "ck_stock_movements_reason", (row.Of("Waive") with { Reason = "" }).Insert());
        await ExpectAsync(shop, "ck_stock_movements_after", (row.Of("Receipt") with { After = "-0.0001, 0" }).Insert());
        await ExpectAsync(shop, "ck_stock_movements_after", (row.Of("Receipt") with { After = "0, -1" }).Insert());
    }

    [Fact]
    public async Task Only_a_shelf_change_carries_a_submission_and_each_one_is_recorded_once()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var row = await MovementAsync(shop);

        foreach (var kind in new[] { "Receipt", "AdjustIn", "AdjustOut", "WriteOff" })
        {
            // The shop's rows from before the ID existed have none, and any number of them may.
            await shop.Shop.SqlAsync(row.Of(kind).Insert());
            var submitted = row.Of(kind) with { Submission = Guid.NewGuid() };
            await shop.Shop.SqlAsync(submitted.Insert());
            await ExpectAsync(shop, "ux_stock_movements_submission", (submitted with { Quantity = 2 }).Insert());
        }

        foreach (var kind in new[] { "Reserve", "Release", "Waive", "Consume", "Return" })
        {
            await ExpectAsync(shop, "ck_stock_movements_submission", (row.Of(kind) with { Submission = Guid.NewGuid() }).Insert());
        }
    }

    [Fact]
    public async Task A_movement_refers_to_one_shop_one_work_order_and_one_part_throughout()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        await using var other = await PartShop.StartAsync(fixture);
        var row = await MovementAsync(shop);
        var foreign = await MovementAsync(other);
        var secondPart = await shop.PartAsync("DB-5B", (1, 1m));
        var second = await shop.InRepairAsync((secondPart, 1));
        var secondUse = await shop.UsedAsync(second, secondPart, 1);
        var secondEstimate = Guid.Parse(await shop.ReadAsync($"SELECT id::text FROM estimates WHERE work_order_id = '{second}'"));
        var secondLine = Guid.Parse(await shop.ReadAsync($"SELECT id::text FROM estimate_lines WHERE estimate_id = '{secondEstimate}'"));

        // Another shop's part, estimate and use.
        await ExpectAsync(shop, "fk_stock_movements_parts_tenant_id_part_id", (row.Of("Receipt") with { Part = foreign.Part }).Insert());
        await ExpectAsync(
            shop, "fk_stock_movements_estimates_tenant_id_estimate_id_work_order_",
            (row.Of("Reserve") with { WorkOrder = foreign.WorkOrder, Estimate = foreign.Estimate }).Insert());

        // An estimate of another work order, a line of another estimate, and a use of another part.
        await ExpectAsync(
            shop, "fk_stock_movements_estimates_tenant_id_estimate_id_work_order_",
            (row.Of("Reserve") with { Estimate = secondEstimate }).Insert());
        await ExpectAsync(
            shop, "fk_stock_movements_estimate_lines_tenant_id_estimate_line_id_e",
            (row.Of("Consume") with { Line = secondLine }).Insert());
        await ExpectAsync(
            shop, "fk_stock_movements_stock_movements_tenant_id_consumption_id_pa",
            (row.Of("Return") with { Consumption = secondUse.Id }).Insert());
    }

    [Fact]
    public async Task A_part_event_names_its_movement_and_no_other_event_does()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var row = await MovementAsync(shop);
        var actor = await IdOfAsync(fixture, shop.Shop.Account.OwnerEmail);
        string Event(string kind, string movement, string more = "NULL") => $"""
            INSERT INTO work_order_events (tenant_id, work_order_id, version, kind, actor_user_id, occurred_at, part_movement_id, from_status)
            VALUES ('{shop.TenantId}', '{row.WorkOrder}', 900, '{kind}', '{actor}', now(), {movement}, {more})
            """;

        foreach (var kind in new[] { "PartsUsed", "PartsReturned", "ShortfallWaived" })
        {
            await ExpectAsync(shop, "ck_work_order_events_part_movement", Event(kind, "NULL"));
            await ExpectAsync(shop, "ck_work_order_events_shape", Event(kind, $"'{row.Consumption}'", "'Intake'"));
            await ExpectAsync(
                shop, "fk_work_order_events_stock_movements_tenant_id_part_movement_id", Event(kind, $"'{Guid.NewGuid()}'"));
        }

        await ExpectAsync(shop, "ck_work_order_events_kind", Event("PartsLost", "NULL"));

        // Without the movement this is a valid event of its kind, so only the movement is wrong.
        await ExpectAsync(
            shop, "ck_work_order_events_part_movement",
            $"""
            INSERT INTO work_order_events (tenant_id, work_order_id, version, kind, actor_user_id, occurred_at, part_movement_id, technician_after)
            VALUES ('{shop.TenantId}', '{row.WorkOrder}', 900, 'TechnicianAssigned', '{actor}', now(), '{row.Consumption}', '{actor}')
            """);
    }

    [Theory]
    [InlineData("UPDATE stock_movements SET reason = reason")]
    [InlineData("DELETE FROM stock_movements")]
    [InlineData("TRUNCATE stock_movements")]
    public async Task The_movement_history_is_append_only(string sql)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        await shop.PartAsync("DB-7", (1, 1m));

        var error = await Assert.ThrowsAsync<PostgresException>(() => shop.Shop.SqlAsync(sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task The_append_only_trigger_covers_every_statement_that_could_change_the_history()
    {
        // pg_trigger.tgtype bits: BEFORE 2, DELETE 8, UPDATE 16, TRUNCATE 32; a statement-level trigger has no ROW bit (1). The
        // application's role may not TRUNCATE, so the refusal above cannot show that the trigger covers it too.
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_trigger
            WHERE tgrelid = 'stock_movements'::regclass AND NOT tgisinternal AND tgtype & 58 = 58 AND tgtype & 1 = 0 AND tgenabled = 'O'
            """,
            connection);

        Assert.Equal(1L, await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Parts_are_locked_in_the_order_the_database_gives_them()
    {
        var ids = Enumerable.Range(0, 500).Select(_ => Guid.NewGuid()).ToList();
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT array_agg(id ORDER BY id) FROM unnest(@ids) AS id", connection);
        command.Parameters.AddWithValue("ids", ids.ToArray());

        Assert.Equal((Guid[])(await command.ExecuteScalarAsync(Ct))!, PartOrder.Sort(ids.Concat(ids)));
    }

    /// <summary>Asserts that the statement is refused by exactly this constraint.</summary>
    private static async Task ExpectAsync(PartShop shop, string constraint, string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => shop.Shop.SqlAsync(sql));
        Assert.True(constraint == error.ConstraintName, $"Expected {constraint}, got {error.ConstraintName ?? error.MessageText} for: {sql}");
    }

    private static string Negated(string value) => value.StartsWith('-') ? value[1..] : $"-{value}";

    /// <summary>The identifiers of one real use, from which the tests build a valid row of any kind and then break one thing.</summary>
    private async Task<Movement> MovementAsync(PartShop shop)
    {
        var part = await shop.PartAsync("DB-ROW", (5, 2m));
        var work = await shop.InRepairAsync((part, 2));
        var use = await shop.UsedAsync(work, part, 1);
        var estimate = Guid.Parse(await shop.ReadAsync($"SELECT id::text FROM estimates WHERE work_order_id = '{work}'"));
        var line = Guid.Parse(await shop.ReadAsync($"SELECT id::text FROM estimate_lines WHERE estimate_id = '{estimate}'"));
        return new Movement(
            shop.TenantId, part, work, estimate, line, use.Id, await IdOfAsync(fixture, shop.Shop.Account.OwnerEmail));
    }

    /// <summary>One row of stock_movements, as SQL.</summary>
    private sealed record Movement(Guid Tenant, Guid Part, Guid WorkOrder, Guid Estimate, Guid Line, Guid Consumption, Guid? Actor)
    {
        public string Kind { get; init; } = "Receipt";

        public int Quantity { get; init; } = 1;

        public string? UnitCost { get; init; }

        public string ValueDelta { get; init; } = "0";

        /// <summary>The value and the stock on hand after the movement.</summary>
        public string After { get; init; } = "0, 0";

        public string? Reason { get; init; }

        public string[] Links { get; init; } = [];

        public Guid? Submission { get; init; }

        /// <summary>A valid row of the kind.</summary>
        public Movement Of(string kind) => this with
        {
            Kind = kind,
            UnitCost = kind is "Receipt" or "AdjustIn" or "Consume" or "Return" ? "2" : null,
            ValueDelta = kind switch
            {
                "Receipt" or "AdjustIn" or "Return" => "2",
                "AdjustOut" or "WriteOff" or "Consume" => "-2",
                _ => "0",
            },
            Reason = kind is "AdjustIn" or "AdjustOut" or "WriteOff" or "Return" or "Waive" ? "Because" : null,
            Links = kind switch
            {
                "Reserve" or "Release" or "Waive" => ["work_order_id", "estimate_id"],
                "Consume" => ["work_order_id", "estimate_id", "estimate_line_id"],
                "Return" => ["work_order_id", "estimate_id", "estimate_line_id", "consumption_id"],
                _ => [],
            },
        };

        public string Insert()
        {
            string Link(string column, Guid id) => Links.Contains(column) ? $"'{id}'" : "NULL";
            return $"""
                INSERT INTO stock_movements (id, tenant_id, part_id, kind, quantity, unit_cost, value_delta, value_after, on_hand_after,
                    reason, actor_user_id, occurred_at, work_order_id, estimate_id, estimate_line_id, consumption_id, submission_id)
                VALUES (gen_random_uuid(), '{Tenant}', '{Part}', '{Kind}', {Quantity}, {UnitCost ?? "NULL"}, {ValueDelta}, {After},
                    {(Reason is null ? "NULL" : $"'{Reason}'")}, {(Actor is null ? "NULL" : $"'{Actor}'")}, now(),
                    {Link("work_order_id", WorkOrder)}, {Link("estimate_id", Estimate)}, {Link("estimate_line_id", Line)},
                    {Link("consumption_id", Consumption)}, {(Submission is null ? "NULL" : $"'{Submission}'")})
                """;
        }
    }
}
