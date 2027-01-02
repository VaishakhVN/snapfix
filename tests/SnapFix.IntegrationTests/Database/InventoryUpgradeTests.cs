using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Inventory;

namespace SnapFix.IntegrationTests.Database;

/// <summary>
/// The inventory migrations on the rows of a real shop, copied into a database of their own (ADR 0027, R12 and F12). The upgrade rewrites
/// nothing that the earlier releases stored, and an undo is refused rather than losing what the history says about stock.
/// </summary>
public sealed class InventoryUpgradeTests(IntegrationFixture fixture)
{
    private const string BeforeInventory = "20261213071732_M9ApprovalCloseReason";
    private const string InventoryCore = "20261231000344_M12InventoryCore";
    private const string PartLines = "20261231011044_M12EstimatePartLines";
    private const string Reservations = "20261231015551_M12InventoryReservations";
    private const string Use = "20270102001838_M12InventoryUse";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_upgrade_rewrites_no_row_of_a_shop_that_has_work_orders_and_estimates()
    {
        // What the releases before inventory could store: an estimate that was replaced, one that was declined, and a finished repair.
        await using var shop = await PartShop.StartAsync(fixture);
        var finished = await shop.DiagnosedAsync();
        await shop.ApproveAsync(finished, await shop.ConfirmLinesAsync(finished, [Work(20m, 30m)]));
        await shop.ApproveAsync(finished, await shop.ConfirmLinesAsync(finished, [Work(25m, 35m), Work(5m, 5m)]));
        await shop.MovedAsync(finished, "InRepair");
        await shop.RepairedAsync(finished);
        await shop.MovedAsync(finished, "Collected");
        await shop.MovedAsync(finished, "Closed");
        var declined = await shop.DiagnosedAsync();
        var decide = await shop.CounterDecisionAsync(declined, await shop.ConfirmLinesAsync(declined, [Work(80m, 90m)]));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await decide("decline")).StatusCode);
        var (migrator, app) = await CopyAsync(shop.TenantId, "UPDATE estimates SET digest_version = 1");

        await MigrateAsync(migrator, BeforeInventory);
        var before = await RowsAsync(app, shop.TenantId);
        Assert.Contains("Superseded", before, StringComparison.Ordinal);
        Assert.Contains("Declined", before, StringComparison.Ordinal);

        await MigrateAsync(migrator, target: null);

        Assert.Equal(before, await RowsAsync(app, shop.TenantId));
        Assert.Equal("3/0/0/0/0", await ScalarAsync(app, shop.TenantId, """
            SELECT (SELECT count(*) FROM estimates WHERE digest_version = 1) || '/' || (SELECT count(*) FROM estimates WHERE digest_version <> 1)
              || '/' || (SELECT count(*) FROM estimate_lines WHERE part_id IS NOT NULL OR part_sku IS NOT NULL)
              || '/' || (SELECT count(*) FROM work_order_events WHERE part_movement_id IS NOT NULL)
              || '/' || (SELECT count(*) FROM parts) + (SELECT count(*) FROM stock_movements) + (SELECT count(*) FROM estimate_part_demands)
            """));
    }

    [Theory]
    [InlineData("used", Reservations)]
    [InlineData("reserved", PartLines)]
    [InlineData("quoted", InventoryCore)]
    public async Task An_undo_is_refused_while_the_shops_history_needs_what_it_would_remove(string story, string target)
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("UNDO", (3, 2m));
        switch (story)
        {
            case "used":
                await shop.UsedAsync(await shop.InRepairAsync((part, 2)), part, 1);
                break;
            case "reserved":
                await shop.ApprovedAsync((part, 2));
                break;
            default:
                await shop.ConfirmedAsync((part, 2));
                break;
        }

        var (migrator, app) = await CopyAsync(shop.TenantId);
        const string history = """
            SELECT coalesce((SELECT string_agg(to_jsonb(m)::text, ',' ORDER BY id) FROM stock_movements m), '-')
              || coalesce((SELECT string_agg(part_sku, ',' ORDER BY id) FROM estimate_lines), '-')
            """;
        var before = await ScalarAsync(app, shop.TenantId, "SELECT string_agg(kind, ',' ORDER BY kind) FROM stock_movements");

        // Row-level security hides every row from the migrator, so only a constraint can tell that they are there.
        var refused = await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync(migrator, target));

        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
        Assert.Equal(before, await ScalarAsync(app, shop.TenantId, "SELECT string_agg(kind, ',' ORDER BY kind) FROM stock_movements"));
        Assert.Contains("UNDO", await ScalarAsync(app, shop.TenantId, history), StringComparison.Ordinal);

        // The database can go forward again, and has what it had.
        await MigrateAsync(migrator, target: null);
        Assert.Equal(before, await ScalarAsync(app, shop.TenantId, "SELECT string_agg(kind, ',' ORDER BY kind) FROM stock_movements"));
    }

    [Fact]
    public async Task The_submission_id_is_added_to_a_stock_history_without_changing_it()
    {
        await using var shop = await PartShop.StartAsync(fixture);
        var part = await shop.PartAsync("ONCE", (3, 2m), (2, 4m));
        await shop.UsedAsync(await shop.InRepairAsync((part, 2)), part, 1);
        var (migrator, app) = await CopyAsync(shop.TenantId);
        const string history = "SELECT jsonb_agg(to_jsonb(m) - 'submission_id' ORDER BY id)::text FROM stock_movements m";
        const string submissions = "SELECT count(submission_id)::text FROM stock_movements";
        var before = await ScalarAsync(app, shop.TenantId, history);
        Assert.Equal("2", await ScalarAsync(app, shop.TenantId, submissions));

        // Back to the version before the ID and forward again. The undo loses only the IDs, and the upgrade invents none.
        await MigrateAsync(migrator, Use);
        Assert.Equal(before, await ScalarAsync(app, shop.TenantId, history));
        await MigrateAsync(migrator, target: null);

        Assert.Equal(before, await ScalarAsync(app, shop.TenantId, history));
        Assert.Equal("0", await ScalarAsync(app, shop.TenantId, submissions));
    }

    private static EstimateLineRequest Work(decimal min, decimal max) => new("Other", null, "Clean the port", 1, min, max, null);

    /// <summary>
    /// A database of its own, at the newest version, that holds a copy of every row of the shop. The guards that allow only a row's own
    /// history, such as an estimate that begins as a draft, are off while it is filled. <paramref name="change"/> runs before they are on.
    /// </summary>
    private async Task<(string Migrator, string App)> CopyAsync(Guid tenant, string? change = null)
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, target: null);
        await using var source = await fixture.OpenTenantTransactionAsync(tenant, Ct);
        var tables = await ListAsync(source, ShopTables);
        await TriggersAsync(migrator, tables, "DISABLE");
        await using var copy = await OpenAsync(app, tenant);
        var left = tables.ToList();
        var references = await ListAsync(source, "SELECT conrelid::regclass || '>' || confrelid::regclass FROM pg_constraint WHERE contype = 'f'");
        while (left.Count > 0)
        {
            // A table is copied once every table it refers to has been.
            var ready = left.Where(t => !left.Any(other => other != t && references.Contains($"{t}>{other}"))).ToList();
            Assert.NotEmpty(ready);
            foreach (var table in ready)
            {
                await using var read = new NpgsqlCommand(RowsOf(table, tenant), source);
                await using var write = new NpgsqlCommand(
                    $"INSERT INTO {table} OVERRIDING SYSTEM VALUE SELECT * FROM jsonb_populate_recordset(NULL::{table}, @rows::jsonb)", copy);
                write.Parameters.AddWithValue("rows", (string)(await read.ExecuteScalarAsync(Ct))!);
                await write.ExecuteNonQueryAsync(Ct);
                left.Remove(table);
            }
        }

        await copy.ExecuteAsync($"{change}; COMMIT", Ct);
        await TriggersAsync(migrator, tables, "ENABLE");
        return (migrator, app);
    }

    private static async Task TriggersAsync(string migrator, IEnumerable<string> tables, string state)
    {
        await using var owner = new NpgsqlConnection(migrator);
        await owner.OpenAsync(Ct);
        await owner.ExecuteAsync(string.Concat(tables.Select(t => $"ALTER TABLE {t} {state} TRIGGER USER;")), Ct);
    }

    private const string ShopTables = """
        SELECT relname::text FROM pg_class JOIN pg_attribute ON attrelid = pg_class.oid AND attname = 'tenant_id' AND NOT attisdropped
        WHERE relkind = 'r' AND relnamespace = 'public'::regnamespace
        UNION SELECT 'tenants' ORDER BY 1
        """;

    /// <summary>The shop's rows of one table as JSON, without the columns that the inventory migrations add.</summary>
    private static string RowsOf(string table, Guid tenant, bool withoutNewColumns = false) => $"""
        SELECT coalesce(jsonb_agg(row ORDER BY row::text), '[]')::text FROM (
            SELECT to_jsonb(t) - {(withoutNewColumns ? "ARRAY['digest_version', 'part_id', 'part_sku', 'part_movement_id']" : "ARRAY[]::text[]")} AS row
            FROM {table} t WHERE {(table == "tenants" ? "id" : "tenant_id")} = '{tenant}') AS rows
        """;

    /// <summary>Every row of the shop in the tables that exist before inventory, in one text.</summary>
    private static async Task<string> RowsAsync(string app, Guid tenant)
    {
        await using var connection = await OpenAsync(app, tenant);
        var rows = new List<string>();
        foreach (var table in (await ListAsync(connection, ShopTables)).Except(["parts", "stock_balances", "stock_movements", "estimate_part_demands"]))
        {
            await using var read = new NpgsqlCommand(RowsOf(table, tenant, withoutNewColumns: true), connection);
            rows.Add($"{table}: {await read.ExecuteScalarAsync(Ct)}");
        }

        return string.Join('\n', rows);
    }

    private static async Task MigrateAsync(string migrator, string? target)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, migrator);
        await using var db = new AppDbContext(options.Options, new TenantContext());
        await db.GetService<IMigrator>().MigrateAsync(target, Ct);
    }

    private static async Task<NpgsqlConnection> OpenAsync(string app, Guid tenant)
    {
        var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await connection.ExecuteAsync($"BEGIN; SELECT set_config('app.tenant_id', '{tenant}', true)", Ct);
        return connection;
    }

    private static async Task<string> ScalarAsync(string app, Guid tenant, string sql)
    {
        await using var connection = await OpenAsync(app, tenant);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<List<string>> ListAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var values = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
