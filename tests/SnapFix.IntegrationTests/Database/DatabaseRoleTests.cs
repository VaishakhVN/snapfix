using Npgsql;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Database;

/// <summary>
/// Guards the configuration that row-level security depends on. RLS is silently skipped for
/// superusers, BYPASSRLS roles and (without FORCE) table owners, so these are regression tests
/// for "someone weakened the runtime role" and "someone added a tenant table without a policy".
/// </summary>
public sealed class DatabaseRoleTests(IntegrationFixture fixture)
{
    /// <summary>
    /// Tables that have a tenant_id column but are deliberately platform-level (no RLS).
    /// Adding an entry here is a security decision and needs a reason.
    /// </summary>
    private static readonly HashSet<string> PlatformTablesWithTenantId =
    [
        "users", // login must find the user before any tenant is known
        "channel_endpoints", // an inbound message arrives before its shop is known; only IDs, channel and address
        "jobs", // a runner claims a job before any tenant is known; only IDs, status and timing (JobStoreTests)
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task App_role_has_no_elevated_privileges()
    {
        await using var connection = await OpenAsync(fixture.AppConnectionString());
        await using var command = new NpgsqlCommand(
            "SELECT rolsuper, rolbypassrls, rolcreaterole, rolcreatedb FROM pg_roles WHERE rolname = current_user",
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);

        Assert.True(await reader.ReadAsync(Ct));
        Assert.False(reader.GetBoolean(0), "snapfix_app must not be a superuser");
        Assert.False(reader.GetBoolean(1), "snapfix_app must not have BYPASSRLS");
        Assert.False(reader.GetBoolean(2), "snapfix_app must not be able to create roles");
        Assert.False(reader.GetBoolean(3), "snapfix_app must not be able to create databases");
    }

    [Fact]
    public async Task App_role_owns_no_tables()
    {
        await using var connection = await OpenAsync(fixture.AppConnectionString());
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tableowner = current_user",
            connection);

        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task App_role_cannot_change_the_schema()
    {
        await using var connection = await OpenAsync(fixture.AppConnectionString());
        await using var command = new NpgsqlCommand("CREATE TABLE should_not_exist (id int)", connection);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task Every_tenant_owned_table_has_forced_row_level_security_and_a_policy()
    {
        await using var connection = await OpenAsync(fixture.MigratorConnectionString);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   EXISTS (SELECT 1 FROM pg_policies p
                           WHERE p.schemaname = 'public' AND p.tablename = c.relname
                             AND p.policyname = 'tenant_isolation')
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
            WHERE n.nspname = 'public' AND c.relkind = 'r'
            ORDER BY c.relname
            """, connection);

        var checkedTables = new List<string>();
        var violations = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                var table = reader.GetString(0);
                if (PlatformTablesWithTenantId.Contains(table))
                {
                    continue;
                }

                checkedTables.Add(table);
                if (!reader.GetBoolean(1) || !reader.GetBoolean(2) || !reader.GetBoolean(3))
                {
                    violations.Add(
                        $"{table}: enabled={reader.GetBoolean(1)}, forced={reader.GetBoolean(2)}, policy={reader.GetBoolean(3)}");
                }
            }
        }

        Assert.Superset(
            new HashSet<string>
            {
                "shop_profiles", "shop_schedules", "opening_periods", "closures", "services",
                "customers", "customer_contacts", "conversations", "messages", "message_photos", "simulated_deliveries", "consent_events",
            },
            checkedTables.ToHashSet());
        Assert.Empty(violations);
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }
}
