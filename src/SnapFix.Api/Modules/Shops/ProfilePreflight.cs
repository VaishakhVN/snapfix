using System.Data;
using Npgsql;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Modules.Shops;

/// <summary>The outcome of <see cref="ProfilePreflight"/>.</summary>
public sealed record PreflightReport(
    bool IsFreshDatabase, int ExpectedTenants, int InspectedProfiles, IReadOnlyList<string> Problems)
{
    public bool Passed => Problems.Count == 0;
}

/// <summary>
/// Read-only check that every stored profile satisfies the currency and time-zone rules (ADR 0004).
/// Run it as the app role before deploying tighter rules. It uses SQL that works on the schema before
/// the migration, and never treats an empty, RLS-filtered result as success.
/// </summary>
public static class ProfilePreflight
{
    public static Task<PreflightReport> RunAsync(string connectionString, CancellationToken cancellationToken) =>
        RunAsync(connectionString, SetTenantAsync, cancellationToken);

    /// <summary>For tests, which replace how the tenant is set to prove that a mistake there is noticed.</summary>
    internal static async Task<PreflightReport> RunAsync(
        string connectionString, Func<NpgsqlConnection, Guid, Task> setTenant, CancellationToken cancellationToken)
    {
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);

        // The catalog is not subject to row-level security, so this does not depend on any row count.
        var hasHistory = await TableExistsAsync(connection, "__ef_migrations_history", cancellationToken);
        var hasTenants = await TableExistsAsync(connection, "tenants", cancellationToken);
        if (!hasHistory && !hasTenants)
        {
            return new PreflightReport(IsFreshDatabase: true, 0, 0, []);
        }

        if (!hasTenants)
        {
            return new PreflightReport(false, 0, 0, ["Inconclusive: migrations have run but there is no tenants table."]);
        }

        var tenants = await ReadTenantsAsync(connection, cancellationToken);
        if (tenants.Count == 0)
        {
            return new PreflightReport(false, 0, 0, ["Inconclusive: the database is not fresh but has no tenants."]);
        }

        var inspected = 0;
        var problems = new List<string>();
        foreach (var tenant in tenants)
        {
            inspected += await InspectAsync(connection, tenant, setTenant, problems, cancellationToken);
        }

        if (inspected != tenants.Count)
        {
            problems.Add($"Expected {tenants.Count} profiles but inspected {inspected}.");
        }

        return new PreflightReport(false, tenants.Count, inspected, problems);
    }

    public static async Task<int> RunCommandAsync(
        string connectionString, TextWriter output, CancellationToken cancellationToken)
    {
        var report = await RunAsync(connectionString, cancellationToken);
        await output.WriteLineAsync($"Fresh database: {report.IsFreshDatabase}");
        await output.WriteLineAsync($"Expected tenants: {report.ExpectedTenants}");
        await output.WriteLineAsync($"Inspected profiles: {report.InspectedProfiles}");
        foreach (var problem in report.Problems)
        {
            await output.WriteLineAsync($"Problem: {problem}");
        }

        await output.WriteLineAsync(report.Passed ? "Preflight passed." : "Preflight failed.");
        return report.Passed ? 0 : 1;
    }

    private static async Task<int> InspectAsync(
        NpgsqlConnection connection, Guid tenant, Func<NpgsqlConnection, Guid, Task> setTenant,
        List<string> problems, CancellationToken cancellationToken)
    {
        await using var transaction = await BeginReadOnlyAsync(connection, cancellationToken);
        await setTenant(connection, tenant);

        // No WHERE clause: row-level security must be what limits this to one shop.
        await using var command = new NpgsqlCommand(
            "SELECT tenant_id, time_zone, currency FROM shop_profiles", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var inspected = 0;
        while (await reader.ReadAsync(cancellationToken))
        {
            if (reader.GetGuid(0) != tenant)
            {
                problems.Add($"Tenant {tenant}: another shop's profile was visible.");
                continue;
            }

            inspected++;
            if (!ShopProfileRules.IsKnownTimeZone(reader.GetString(1)))
            {
                problems.Add($"Tenant {tenant}: unknown time zone '{reader.GetString(1)}'.");
            }

            if (!SupportedCurrencies.IsSupported(reader.GetString(2)))
            {
                problems.Add($"Tenant {tenant}: unsupported currency '{reader.GetString(2)}'.");
            }
        }

        if (inspected == 0)
        {
            problems.Add($"Tenant {tenant}: profile missing.");
        }

        return inspected;
    }

    private static async Task<List<Guid>> ReadTenantsAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        // A platform table without row-level security. Inactive shops are included.
        await using var transaction = await BeginReadOnlyAsync(connection, cancellationToken);
        await using var command = new NpgsqlCommand("SELECT id FROM tenants ORDER BY id", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var tenants = new List<Guid>();
        while (await reader.ReadAsync(cancellationToken))
        {
            tenants.Add(reader.GetGuid(0));
        }

        return tenants;
    }

    private static async Task<bool> TableExistsAsync(
        NpgsqlConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                           WHERE n.nspname = 'public' AND c.relname = @table AND c.relkind = 'r')
            """, connection);
        command.Parameters.AddWithValue("table", table);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<NpgsqlTransaction> BeginReadOnlyAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        await using var command = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return transaction;
    }

    private static async Task SetTenantAsync(NpgsqlConnection connection, Guid tenant)
    {
        await using var command = new NpgsqlCommand("SELECT set_config(@setting, @tenant, true)", connection);
        command.Parameters.AddWithValue("setting", TenantUnitOfWork.TenantSetting);
        command.Parameters.AddWithValue("tenant", tenant.ToString());
        await command.ExecuteNonQueryAsync();
    }
}
