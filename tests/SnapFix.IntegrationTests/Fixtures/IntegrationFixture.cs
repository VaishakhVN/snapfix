using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Development;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.IntegrationTests.Fixtures;
using Testcontainers.Azurite;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(IntegrationFixture))]

namespace SnapFix.IntegrationTests.Fixtures;

/// <summary>
/// One PostgreSQL container for the whole test run, bootstrapped with the same
/// <c>db/init/01-roles.sh</c> as docker-compose and migrated as <c>snapfix_migrator</c>.
/// The API under test connects as <c>snapfix_app</c>, exactly like production.
/// </summary>
public sealed class IntegrationFixture : IAsyncLifetime
{
    private const string DatabaseName = "snapfix";
    private const string MigratorPassword = "test-migrator-password";
    private const string AppPassword = "test-app-password";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithResourceMapping(new FileInfo(RepoPath("db/init/01-roles.sh")), "/docker-entrypoint-initdb.d/")
        .WithEnvironment("SNAPFIX_DB", DatabaseName)
        .WithEnvironment("SNAPFIX_MIGRATOR_PASSWORD", MigratorPassword)
        .WithEnvironment("SNAPFIX_APP_PASSWORD", AppPassword)
        .Build();

    private readonly AzuriteContainer _storage = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:3.38.0").Build();

    private SnapFixApiFactory? _api;

    /// <summary>
    /// Azurite's published development key. Every API under test uses the same storage, because any of them may run
    /// a cleanup job.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> StorageSettings { get; private set; } = new Dictionary<string, string?>();

    /// <summary>The default API instance shared by tests that need no special configuration.</summary>
    public SnapFixApiFactory Api => _api ?? throw new InvalidOperationException("Fixture not initialized.");

    public string MigratorConnectionString => ConnectionString("snapfix_migrator", MigratorPassword);

    public string AppConnectionString(int? maxPoolSize = null)
    {
        // Like every environment, cap the pool well below PostgreSQL's max_connections so excess
        // concurrency queues in the pool instead of failing with "too many clients".
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString("snapfix_app", AppPassword)) { MaxPoolSize = 20 };
        if (maxPoolSize is { } size)
        {
            builder.MaxPoolSize = size;
            // A distinct application name gives this caller its own, separate pool.
            builder.ApplicationName = $"snapfix-tests-pool-{size}-{Guid.NewGuid():N}";
        }

        return builder.ConnectionString;
    }

    /// <summary>
    /// An empty database of its own, with the app role's privileges from 01-roles.sh, for tests about
    /// schema upgrades and preflight.
    /// </summary>
    public async Task<(string Migrator, string App)> CreateEmptyDatabaseAsync(CancellationToken cancellationToken)
    {
        var name = $"test_{Guid.NewGuid():N}";
        await ExecuteAsAdminAsync("postgres", $"CREATE DATABASE {name} OWNER snapfix_migrator", cancellationToken);
        await ExecuteAsAdminAsync(
            name,
            """
            ALTER SCHEMA public OWNER TO snapfix_migrator;
            GRANT USAGE ON SCHEMA public TO snapfix_app;
            ALTER DEFAULT PRIVILEGES FOR ROLE snapfix_migrator IN SCHEMA public
              GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO snapfix_app;
            """,
            cancellationToken);
        return (
            new NpgsqlConnectionStringBuilder(MigratorConnectionString) { Database = name, Pooling = false }.ConnectionString,
            new NpgsqlConnectionStringBuilder(AppConnectionString()) { Database = name, Pooling = false }.ConnectionString);
    }

    private async Task ExecuteAsAdminAsync(string database, string sql, CancellationToken cancellationToken)
    {
        var admin = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database, Pooling = false };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_container.StartAsync(), _storage.StartAsync());
        var endpoint = _storage.GetBlobEndpoint().TrimEnd('/');
        StorageSettings = new Dictionary<string, string?>
        {
            ["Storage:ServiceEndpoint"] = endpoint,
            ["Storage:PublicEndpoint"] = endpoint,
            ["Storage:AccountName"] = "devstoreaccount1",
            ["Storage:AccountKey"] = "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==",
            ["Storage:AllowHttpLinks"] = "true",
        };

        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, MigratorConnectionString);
        await using (var db = new AppDbContext(options.Options, new TenantContext()))
        {
            await db.Database.MigrateAsync();
        }

        _api = new SnapFixApiFactory(AppConnectionString());
        await ShopProvisioner.EnsureRolesAsync(_api.Services);
        await _api.Services.GetRequiredService<BlobStore>().EnsureContainerAsync(CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        await _container.DisposeAsync();
        await _storage.DisposeAsync();
    }

    private string ConnectionString(string username, string password) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = DatabaseName,
            Username = username,
            Password = password,
        }.ConnectionString;

    internal static string RepoPath(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SnapFix.slnx")))
        {
            directory = directory.Parent;
        }

        return directory is null
            ? throw new InvalidOperationException("Could not locate the repository root (SnapFix.slnx).")
            : Path.Combine(directory.FullName, relativePath);
    }
}
