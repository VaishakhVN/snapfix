using Microsoft.EntityFrameworkCore.Migrations;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>
/// Migration helpers that put a tenant-owned table under PostgreSQL row-level security.
/// Every table with a <c>tenant_id</c> column must call <see cref="EnableTenantRls"/>; an
/// integration test fails if one does not.
/// </summary>
public static class RlsMigrationExtensions
{
    public const string PolicyName = "tenant_isolation";

    // NULLIF turns "not set" (empty string) into NULL, and "tenant_id = NULL" is never true,
    // so a missing tenant context yields zero rows and rejects every write (fail closed).
    private const string TenantPredicate =
        "tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid";

    public static void EnableTenantRls(this MigrationBuilder migrationBuilder, string table)
    {
        migrationBuilder.Sql($"ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;");
        // FORCE makes the policy apply to the table owner too (defense against a misconfigured role).
        migrationBuilder.Sql($"ALTER TABLE {table} FORCE ROW LEVEL SECURITY;");
        migrationBuilder.Sql(
            $"CREATE POLICY {PolicyName} ON {table} USING ({TenantPredicate}) WITH CHECK ({TenantPredicate});");
    }

    public static void DisableTenantRls(this MigrationBuilder migrationBuilder, string table)
    {
        migrationBuilder.Sql($"DROP POLICY IF EXISTS {PolicyName} ON {table};");
        migrationBuilder.Sql($"ALTER TABLE {table} NO FORCE ROW LEVEL SECURITY;");
        migrationBuilder.Sql($"ALTER TABLE {table} DISABLE ROW LEVEL SECURITY;");
    }
}
