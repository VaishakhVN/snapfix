using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Database;

/// <summary>The path an existing database takes: preflight on the Milestone 1 schema, then migrate.</summary>
public sealed class ProfileUpgradeTests(IntegrationFixture fixture)
{
    private const string Milestone1 = "20261020224856_InitialSchema";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrating_keeps_existing_profiles_and_gives_each_shop_the_defaults()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Milestone1);
        var a = await InsertShopAsync(app, "America/Chicago", "USD");
        var b = await InsertShopAsync(app, "Europe/London", "GBP");
        var before = new[] { await RowAsync(app, a), await RowAsync(app, b) };

        await MigrateAsync(migrator, target: null);

        Assert.Equal(before, new[] { await RowAsync(app, a), await RowAsync(app, b) });
        Assert.Equal("1/1", await ScalarAsync(app, a, "SELECT capacity || '/' || version FROM shop_profiles"));
        Assert.Equal("1/1", await ScalarAsync(app, b, "SELECT capacity || '/' || version FROM shop_profiles"));
        Assert.True((await PreflightAsync(app)).Passed);
    }

    [Theory]
    [InlineData(Milestone1)]
    [InlineData("20261203035151_ShopProfileCapacityAndVersion")]
    public async Task Migrating_gives_every_existing_shop_a_schedule_header_and_an_empty_week(string from)
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, from);
        Guid[] tenants =
        [
            await InsertShopAsync(app, "America/Chicago", "USD"),
            await InsertShopAsync(app, "Europe/London", "GBP", isActive: false),
            await InsertShopAsync(app, zone: null, currency: null),
        ];

        await MigrateAsync(migrator, target: null);

        foreach (var tenant in tenants)
        {
            Assert.Equal(
                $"{tenant}/1/0",
                await ScalarAsync(app, tenant, """
                    SELECT tenant_id || '/' || version || '/' || (SELECT count(*) FROM opening_periods)
                    FROM shop_schedules
                    """));
        }
    }

    [Fact]
    public async Task Existing_messages_become_inbound_and_stay_as_they_were()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, "20261203194805_MessagePhotos");
        var tenant = await InsertShopAsync(app, "America/Chicago", "USD");
        await using (var connection = await OpenAsync(app, tenant))
        {
            await using var insert = new NpgsqlCommand(
                $"""
                INSERT INTO customers (id, tenant_id, created_at) VALUES ('{tenant}', '{tenant}', now());
                INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
                VALUES ('{tenant}', '{tenant}', '{tenant}', 'Simulated', '+15550100');
                INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at) VALUES ('{tenant}', '{tenant}', '{tenant}', now());
                INSERT INTO messages (id, tenant_id, conversation_id, channel, provider_message_id, text, received_at)
                VALUES ('{tenant}', '{tenant}', '{tenant}', 'Simulated', 'p1', 'Hi', '2026-12-03T10:00:00Z');
                COMMIT;
                """, connection);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await MigrateAsync(migrator, target: null);

        Assert.Equal("Inbound/p1/Hi/true", await ScalarAsync(app, tenant, """
            SELECT direction || '/' || provider_message_id || '/' || text || '/'
              || (status IS NULL AND client_message_id IS NULL AND sender_user_id IS NULL AND received_at = '2026-12-03T10:00:00Z')
            FROM messages
            """));
    }

    [Fact]
    public async Task Milestone_3_data_survives_the_booking_migration_unchanged_and_stays_active()
    {
        const string milestone3 = "20261203211058_OutboundMessages";
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, milestone3);
        Guid[] tenants = [await InsertShopAsync(app, "America/Chicago", "USD"), await InsertShopAsync(app, "Europe/London", "GBP")];
        foreach (var (tenant, currency) in tenants.Zip(["USD", "GBP"]))
        {
            await using var connection = await OpenAsync(app, tenant);
            await using var insert = new NpgsqlCommand(
                $"""
                INSERT INTO shop_schedules (tenant_id, version) VALUES ('{tenant}', 1);
                INSERT INTO opening_periods (tenant_id, weekday, opens_minute, closes_minute) VALUES ('{tenant}', 1, 540, 1020);
                INSERT INTO services (id, tenant_id, name, duration_minutes, price_min, price_max, price_currency, version) VALUES
                  ('{Guid.NewGuid()}', '{tenant}', 'Priced', 60, 50, 90, '{currency}', 3),
                  ('{Guid.NewGuid()}', '{tenant}', 'Unpriced', 30, NULL, NULL, NULL, 1);
                INSERT INTO customers (id, tenant_id, created_at) VALUES ('{tenant}', '{tenant}', now());
                INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
                VALUES ('{tenant}', '{tenant}', '{tenant}', 'Simulated', '+15550100');
                INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at) VALUES ('{tenant}', '{tenant}', '{tenant}', now());
                COMMIT;
                """, connection);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        const string services = """
            SELECT string_agg(name || duration_minutes || coalesce(price_min || '-' || price_max || price_currency, 'none') || version, ',' ORDER BY name)
            FROM services
            """;
        var before = new[] { await ScalarAsync(app, tenants[0], services), await ScalarAsync(app, tenants[1], services) };

        await MigrateAsync(migrator, target: null);

        Assert.Equal(before, new[] { await ScalarAsync(app, tenants[0], services), await ScalarAsync(app, tenants[1], services) });
        foreach (var tenant in tenants)
        {
            Assert.Equal("2/0/0/0", await ScalarAsync(app, tenant, """
                SELECT (SELECT count(*) FROM services WHERE archived_at IS NULL) || '/' || (SELECT count(*) FROM offered_slots)
                  || '/' || (SELECT count(*) FROM appointment_proposals) || '/' || (SELECT count(*) FROM appointments)
                """));
        }

        await MigrateAsync(migrator, milestone3);
        await MigrateAsync(migrator, target: null);
        Assert.Equal(before[0], await ScalarAsync(app, tenants[0], services));
    }

    [Fact]
    public async Task Existing_replies_become_staffs_and_existing_conversations_stay_with_the_assistant()
    {
        const string before = "20261204010245_Appointments";
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, before);
        var sender = Guid.NewGuid();
        Guid[] tenants = [await InsertShopAsync(app, "America/Chicago", "USD"), await InsertShopAsync(app, "Europe/London", "GBP")];
        foreach (var tenant in tenants)
        {
            await using var connection = await OpenAsync(app, tenant);
            await using var insert = new NpgsqlCommand(
                $"""
                INSERT INTO customers (id, tenant_id, created_at) VALUES ('{tenant}', '{tenant}', now());
                INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
                VALUES ('{tenant}', '{tenant}', '{tenant}', 'Simulated', '+15550100');
                INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at) VALUES ('{tenant}', '{tenant}', '{tenant}', now());
                INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, client_message_id, sender_user_id, status, text, received_at) VALUES
                  ('{Guid.NewGuid()}', '{tenant}', '{tenant}', 'Simulated', 'Inbound', 'p1', NULL, NULL, NULL, '1', now()),
                  ('{Guid.NewGuid()}', '{tenant}', '{tenant}', 'Simulated', 'Outbound', NULL, gen_random_uuid(), '{sender}', 'Sent', '2', now()),
                  ('{Guid.NewGuid()}', '{tenant}', '{tenant}', 'Simulated', 'Inbound', 'p2', NULL, NULL, NULL, '3', now()),
                  ('{Guid.NewGuid()}', '{tenant}', '{tenant}', 'Simulated', 'Outbound', NULL, gen_random_uuid(), '{sender}', 'Queued', '4', now());
                COMMIT;
                """, connection);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        // Everything the old schema had, as it was.
        const string old = "SELECT string_agg((to_jsonb(m) - 'origin' - 'appointment_id' - 'delivery_attempted_at' - 'withdrawn_at')::text, ',' ORDER BY sequence) FROM messages m";
        var rows = new[] { await ScalarAsync(app, tenants[0], old), await ScalarAsync(app, tenants[1], old) };
        for (var round = 0; round < 2; round++)
        {
            await MigrateAsync(migrator, target: null);
            for (var i = 0; i < tenants.Length; i++)
            {
                Assert.Equal(rows[i], await ScalarAsync(app, tenants[i], old));
                Assert.Equal($"-/-,Staff/{sender},-/-,Staff/{sender}", await ScalarAsync(app, tenants[i], """
                    SELECT string_agg(coalesce(origin, '-') || '/' || coalesce(sender_user_id::text, '-'), ',' ORDER BY sequence) FROM messages
                    """));
                Assert.Equal("Assistant/true/false", await ScalarAsync(
                    app, tenants[i], "SELECT handled_by || '/' || (handling_reason IS NULL) || '/' || needs_attention FROM conversations"));
            }

            await MigrateAsync(migrator, before);
        }
    }

    [Fact]
    public async Task Migrating_gives_every_existing_shop_a_simulated_endpoint_and_can_be_undone()
    {
        const string before = "20261203162022_Jobs";
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, before);
        Guid[] tenants =
        [
            await InsertShopAsync(app, "America/Chicago", "USD"),
            await InsertShopAsync(app, "Europe/London", "GBP", isActive: false),
        ];

        await MigrateAsync(migrator, target: null);

        foreach (var tenant in tenants)
        {
            Assert.Equal(
                $"Simulated/sim-{tenant}",
                await ScalarAsync(app, tenant, $"""
                    SELECT string_agg(channel || '/' || address, ',') FROM channel_endpoints WHERE tenant_id = '{tenant}'
                    """));
        }

        await MigrateAsync(migrator, before);
        await MigrateAsync(migrator, target: null);
    }

    [Fact]
    public async Task Preflight_passes_on_valid_profiles_before_the_migration_and_reports_counts()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Milestone1);
        await InsertShopAsync(app, "America/Chicago", "USD");
        await InsertShopAsync(app, "Europe/London", "GBP", isActive: false);

        var report = await PreflightAsync(app);

        Assert.True(report.Passed);
        Assert.False(report.IsFreshDatabase);
        Assert.Equal((2, 2), (report.ExpectedTenants, report.InspectedProfiles));
    }

    [Fact]
    public async Task Preflight_reports_invalid_values_and_missing_profiles()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Milestone1);
        await InsertShopAsync(app, "Europe/London", "GBP");
        var badZone = await InsertShopAsync(app, "Not/AZone", "GBP");
        var badCurrency = await InsertShopAsync(app, "Europe/London", "ZZZ");
        var missing = await InsertShopAsync(app, zone: null, currency: null);

        var report = await PreflightAsync(app);

        Assert.False(report.Passed);
        Assert.Equal((4, 3), (report.ExpectedTenants, report.InspectedProfiles));
        Assert.Contains($"Tenant {badZone}: unknown time zone 'Not/AZone'.", report.Problems);
        Assert.Contains($"Tenant {badCurrency}: unsupported currency 'ZZZ'.", report.Problems);
        Assert.Contains($"Tenant {missing}: profile missing.", report.Problems);
        Assert.Contains("Expected 4 profiles but inspected 3.", report.Problems);
    }

    [Fact]
    public async Task Preflight_fails_when_the_tenant_context_is_never_set()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Milestone1);
        await InsertShopAsync(app, "Europe/London", "GBP");

        // Row-level security hides every profile, which must not look like "nothing wrong".
        var report = await ProfilePreflight.RunAsync(app, (_, _) => Task.CompletedTask, Ct);

        Assert.False(report.Passed);
        Assert.Equal((1, 0), (report.ExpectedTenants, report.InspectedProfiles));
    }

    [Fact]
    public async Task Preflight_fails_when_row_level_security_does_not_limit_what_it_sees()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Milestone1);
        await InsertShopAsync(app, "Europe/London", "GBP");
        await InsertShopAsync(app, "Europe/London", "GBP");
        await ExecuteAsync(migrator, "ALTER TABLE shop_profiles DISABLE ROW LEVEL SECURITY");

        var report = await PreflightAsync(app);

        Assert.Contains(report.Problems, p => p.Contains("another shop's profile", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preflight_passes_only_on_a_confirmed_fresh_database_when_there_are_no_tenants()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);

        var fresh = await PreflightAsync(app);
        await MigrateAsync(migrator, Milestone1);
        var migratedButEmpty = await PreflightAsync(app);

        Assert.True(fresh.Passed);
        Assert.True(fresh.IsFreshDatabase);
        Assert.False(migratedButEmpty.Passed);
        Assert.Contains("Inconclusive", Assert.Single(migratedButEmpty.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Preflight_is_inconclusive_with_migration_history_but_no_tenants_table()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await ExecuteAsync(migrator, "CREATE TABLE __ef_migrations_history (id int)");

        Assert.False((await PreflightAsync(app)).Passed);
    }

    [Fact]
    public async Task Preflight_command_reports_counts_and_returns_an_exit_code()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Milestone1);
        await InsertShopAsync(app, "Not/AZone", "GBP");
        await using var output = new StringWriter();

        var exitCode = await ProfilePreflight.RunCommandAsync(app, output, Ct);

        Assert.Equal(1, exitCode);
        Assert.Contains("Expected tenants: 1", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Inspected profiles: 1", output.ToString(), StringComparison.Ordinal);
    }

    private static Task<PreflightReport> PreflightAsync(string app) => ProfilePreflight.RunAsync(app, Ct);

    private static async Task MigrateAsync(string migrator, string? target)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, migrator);
        await using var db = new AppDbContext(options.Options, new TenantContext());
        await db.GetService<IMigrator>().MigrateAsync(target, Ct);
    }

    [Fact]
    public async Task Migrating_gives_each_existing_work_order_its_check_in_event()
    {
        // The chain a check-in needs at the previous release: a confirmed appointment from its proposal and offered slot.
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, "20261210213038_ClosureChanges");
        var tenant = await InsertShopAsync(app, "Europe/Berlin", "EUR");
        var owner = Guid.CreateVersion7();
        var customer = Guid.CreateVersion7();
        var contact = Guid.CreateVersion7();
        var conversation = Guid.CreateVersion7();
        var service = Guid.CreateVersion7();
        var slot = Guid.CreateVersion7();
        var proposal = Guid.CreateVersion7();
        var appointment = Guid.CreateVersion7();
        var workOrder = Guid.CreateVersion7();
        await using (var connection = await OpenAsync(app, tenant))
        {
            await using var insert = new NpgsqlCommand(
                $"""
                INSERT INTO users (id, tenant_id, user_name, normalized_user_name, email_confirmed, phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count, must_change_password)
                VALUES ('{owner}', '{tenant}', 'owner-{owner:N}', 'OWNER-{owner:N}', false, false, false, false, 0, false);
                INSERT INTO customers (id, tenant_id, created_at) VALUES ('{customer}', '{tenant}', now());
                INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
                VALUES ('{contact}', '{tenant}', '{customer}', 'Simulated', '+15550100');
                INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at) VALUES ('{conversation}', '{tenant}', '{contact}', now());
                INSERT INTO services (id, tenant_id, name, duration_minutes, price_min, price_max, price_currency, version)
                VALUES ('{service}', '{tenant}', 'Repair', 60, NULL, NULL, NULL, 1);
                INSERT INTO offered_slots (id, tenant_id, conversation_id, service_id, offered_at, duration_minutes, service_name, estimate_kind, end_offset_seconds, ends_at, start_offset_seconds, starts_at, time_zone)
                VALUES ('{slot}', '{tenant}', '{conversation}', '{service}', '2026-12-12T08:00:00Z', 60, 'Repair', 'Unpriced', 3600, '2026-12-14T10:00:00Z', 3600, '2026-12-14T09:00:00Z', 'Europe/Berlin');
                INSERT INTO appointment_proposals (id, tenant_id, conversation_id, offered_slot_id, service_id, status, created_at, decided_by_user_id, decided_at, duration_minutes, service_name, estimate_kind, end_offset_seconds, ends_at, start_offset_seconds, starts_at, time_zone)
                VALUES ('{proposal}', '{tenant}', '{conversation}', '{slot}', '{service}', 'Confirmed', '2026-12-12T08:00:00Z', '{owner}', '2026-12-12T08:05:00Z', 60, 'Repair', 'Unpriced', 3600, '2026-12-14T10:00:00Z', 3600, '2026-12-14T09:00:00Z', 'Europe/Berlin');
                INSERT INTO appointments (id, tenant_id, conversation_id, proposal_id, service_id, status, confirmed_by_user_id, confirmed_at, duration_minutes, service_name, estimate_kind, end_offset_seconds, ends_at, start_offset_seconds, starts_at, time_zone)
                VALUES ('{appointment}', '{tenant}', '{conversation}', '{proposal}', '{service}', 'Confirmed', '{owner}', '2026-12-12T08:05:00Z', 60, 'Repair', 'Unpriced', 3600, '2026-12-14T10:00:00Z', 3600, '2026-12-14T09:00:00Z', 'Europe/Berlin');
                INSERT INTO work_orders (id, tenant_id, appointment_id, conversation_id, customer_id, reviewed_through_sequence, status, checked_in_by_user_id, checked_in_at)
                VALUES ('{workOrder}', '{tenant}', '{appointment}', '{conversation}', '{customer}', 0, 'Intake', '{owner}', '2026-12-14T08:45:00Z');
                COMMIT;
                """, connection);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await MigrateAsync(migrator, target: null);

        Assert.Equal("1/1/1/Intake/true", await ScalarAsync(app, tenant, """
            SELECT (SELECT count(*) FROM work_orders) || '/' || version || '/' || status_version || '/' || status || '/' || (last_changed_at = checked_in_at)
            FROM work_orders
            """));
        Assert.Equal($"1/1/CheckedIn/Intake/{owner}/true", await ScalarAsync(app, tenant, """
            SELECT (SELECT count(*) FROM work_order_events) || '/' || version || '/' || kind || '/' || to_status || '/' || actor_user_id || '/' || (occurred_at = (SELECT checked_in_at FROM work_orders))
            FROM work_order_events
            """));
    }

    /// <summary>Inserts a tenant and, when a zone is given, its profile, using only Milestone 1 columns.</summary>
    private static async Task<Guid> InsertShopAsync(string app, string? zone, string? currency, bool isActive = true)
    {
        var tenant = Guid.CreateVersion7();
        await using var connection = await OpenAsync(app, tenant);
        await using var insertTenant = new NpgsqlCommand(
            "INSERT INTO tenants (id, created_at, is_active) VALUES (@tenant, now(), @active)", connection);
        insertTenant.Parameters.AddWithValue("tenant", tenant);
        insertTenant.Parameters.AddWithValue("active", isActive);
        await insertTenant.ExecuteNonQueryAsync(Ct);

        if (zone is not null && currency is not null)
        {
            await using var insertProfile = new NpgsqlCommand(
                """
                INSERT INTO shop_profiles (id, tenant_id, name, time_zone, currency, locale)
                VALUES (@tenant, @tenant, 'Existing shop', @zone, @currency, 'en-GB')
                """, connection);
            insertProfile.Parameters.AddWithValue("tenant", tenant);
            insertProfile.Parameters.AddWithValue("zone", zone);
            insertProfile.Parameters.AddWithValue("currency", currency);
            await insertProfile.ExecuteNonQueryAsync(Ct);
        }

        await using var commit = new NpgsqlCommand("COMMIT", connection);
        await commit.ExecuteNonQueryAsync(Ct);
        return tenant;
    }

    private static Task<string> RowAsync(string app, Guid tenant) => ScalarAsync(
        app, tenant, "SELECT (to_jsonb(p) - 'capacity' - 'version')::text FROM shop_profiles p");

    private static async Task<string> ScalarAsync(string app, Guid tenant, string sql)
    {
        await using var connection = await OpenAsync(app, tenant);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<NpgsqlConnection> OpenAsync(string app, Guid tenant)
    {
        var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var begin = new NpgsqlCommand("BEGIN", connection);
        await begin.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection);
        command.Parameters.AddWithValue("tenant", tenant.ToString());
        await command.ExecuteNonQueryAsync(Ct);
        return connection;
    }
}
