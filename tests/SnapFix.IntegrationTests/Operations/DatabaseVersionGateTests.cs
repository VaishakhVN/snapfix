using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Operations;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Operations;

/// <summary>
/// In production the API starts only on a database at exactly its own version (ADR 0017), read as the app's own role. Each
/// case uses a database of its own.
/// </summary>
public sealed class DatabaseVersionGateTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlyList<string> Known = KnownMigrations();

    [Fact]
    public async Task A_database_at_this_version_passes()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, target: null);

        await DatabaseVersionGate.EnsureCurrentAsync(app, Ct);
    }

    [Fact]
    public async Task An_empty_database_is_refused_and_left_empty()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseVersionGate.EnsureCurrentAsync(app, Ct));

        Assert.Contains("Install with the upgrade script", error.Message, StringComparison.Ordinal);
        Assert.Equal(0L, await ScalarAsync(migrator, "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'"));
    }

    [Fact]
    public async Task A_database_one_version_behind_is_refused_and_not_migrated()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Known[^2]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseVersionGate.EnsureCurrentAsync(app, Ct));

        Assert.Contains($"the database is at {Known[^2]}", error.Message, StringComparison.Ordinal);
        Assert.Contains("Run the upgrade script", error.Message, StringComparison.Ordinal);
        Assert.Equal(Known[^2], await LatestAsync(migrator));
    }

    [Fact]
    public async Task A_database_one_version_behind_is_current_once_migrated()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Known[^2]);

        await MigrateAsync(migrator, target: null);

        await DatabaseVersionGate.EnsureCurrentAsync(app, Ct);
        Assert.Equal(Known[^1], await LatestAsync(migrator));
    }

    [Fact]
    public async Task A_database_upgraded_by_a_newer_version_is_refused()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, target: null);
        await ExecuteAsync(migrator, "INSERT INTO __ef_migrations_history VALUES ('29990101000000_FromANewerVersion', '10.0.0')");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseVersionGate.EnsureCurrentAsync(app, Ct));

        Assert.Contains("must never run against it", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_production_host_refuses_to_start_on_a_database_behind_it()
    {
        var (migrator, app) = await fixture.CreateEmptyDatabaseAsync(Ct);
        await MigrateAsync(migrator, Known[^2]);
        var settings = IntegrationFixture.ProductionSettings(Path.Combine(Path.GetTempPath(), $"snapfix-keys-{Guid.NewGuid():N}"));
        settings["Counter:Enabled"] = "false";
        await using var api = new SnapFixApiFactory(app, settings).WithWebHostBuilder(b => b.UseEnvironment("Production"));

        var error = Assert.ThrowsAny<Exception>(() => api.Services);

        Assert.Contains("Run the upgrade script", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(Known[^2], await LatestAsync(migrator));
    }

    private static List<string> KnownMigrations()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, "Host=unused");
        using var db = new AppDbContext(options.Options, new TenantContext());
        return db.Database.GetMigrations().ToList();
    }

    private static async Task MigrateAsync(string migrator, string? target)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, migrator);
        await using var db = new AppDbContext(options.Options, new TenantContext());
        await db.GetService<IMigrator>().MigrateAsync(target, Ct);
    }

    private static async Task<string?> LatestAsync(string migrator) =>
        (string?)await ScalarAsync(migrator, "SELECT max(migration_id) FROM __ef_migrations_history");

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static Task<object?> ExecuteAsync(string connectionString, string sql) => ScalarAsync(connectionString, sql);
}
