using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Operations;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.TestSupport;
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

    /// <summary>
    /// An account of the tests' own, not Azurite's published one, so that an API can run here in Production too
    /// (ProductionGuard refuses the published key).
    /// </summary>
    public const string StorageAccount = "snapfixtests";

    private static readonly string StorageKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    private readonly AzuriteContainer _storage = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:3.38.0")
        .WithEnvironment("AZURITE_ACCOUNTS", $"{StorageAccount}:{StorageKey}")
        .Build();

    private SnapFixApiFactory? _api;

    /// <summary>
    /// The tests' own storage account. Every API under test uses the same storage, because any of them may run a cleanup
    /// job.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> StorageSettings { get; private set; } = new Dictionary<string, string?>();

    /// <summary>
    /// What production needs on top of the test settings (ProductionGuard): no simulator, no http links, the shop's hosts
    /// and persisted keys. With <c>UseEnvironment("Production")</c>.
    /// </summary>
    public static Dictionary<string, string> ProductionSettings(string keysPath)
    {
        var settings = new Dictionary<string, string>
        {
            ["Simulator:Enabled"] = "false",
            ["Storage:AllowHttpLinks"] = "false",
            ["Storage:PublicEndpoint"] = $"https://storage.example.test/{StorageAccount}",
            ["AllowedHosts"] = $"localhost;{TestCertificates.HostName};{TestCertificates.LanAddress}",
            ["DataProtection:KeysPath"] = keysPath,
        };
        foreach (var (key, value) in Certificates.Value.Settings())
        {
            settings[key] = value!;
        }

        return settings;
    }

    /// <summary>A valid HTTPS certificate from a test CA: production refuses to start without one (ADR 0016).</summary>
    private static readonly Lazy<TestCertificates> Certificates = new(() => TestCertificates.Create());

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

    /// <summary>
    /// One value read as the database's superuser, past row-level security: for checks that something exists in no shop
    /// at all. Never for what a test should see as a tenant.
    /// </summary>
    public async Task<string> ReadAcrossShopsAsync(string sql, string parameter, CancellationToken cancellationToken)
    {
        var admin = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = "snapfix", Pooling = false };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("p", parameter);
        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    /// <summary>
    /// Fault injection with no schema change while tests run. <c>CREATE TRIGGER</c> during the run takes a SHARE ROW
    /// EXCLUSIVE lock on its table, so it waits for every open transaction that wrote to that table in any test running in
    /// parallel, and every later writer queues behind it. On the shared <c>messages</c> table that wait once outlasted the
    /// 30-second command timeout. So the trigger exists from the start, and a test arms it for its own shop with a row.
    /// It lives in a schema of its own, apart from the schema under test.
    /// </summary>
    private const string FaultsSql = """
        CREATE SCHEMA test_faults;
        CREATE TABLE test_faults.refused_inserts (
            tenant_id uuid NOT NULL, table_name text NOT NULL, PRIMARY KEY (tenant_id, table_name));
        CREATE FUNCTION test_faults.refuse_insert() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF EXISTS (SELECT 1 FROM test_faults.refused_inserts WHERE tenant_id = NEW.tenant_id AND table_name = TG_TABLE_NAME) THEN
            RAISE EXCEPTION 'insert refused (test fault)';
          END IF;
          RETURN NEW;
        END $$;
        GRANT USAGE ON SCHEMA test_faults TO snapfix_app;
        GRANT SELECT ON test_faults.refused_inserts TO snapfix_app;
        GRANT EXECUTE ON FUNCTION test_faults.refuse_insert() TO snapfix_app;
        CREATE TRIGGER test_faults_refuse_insert BEFORE INSERT ON messages
            FOR EACH ROW EXECUTE FUNCTION test_faults.refuse_insert();
        """;

    /// <summary>Until disposed, every insert of this shop into <paramref name="table"/> fails (see <see cref="FaultsSql"/>).</summary>
    public async Task<IAsyncDisposable> RefuseInsertsAsync(Guid tenantId, string table, CancellationToken cancellationToken)
    {
        if (table != "messages")
        {
            throw new ArgumentException("Only messages has the fault trigger.", nameof(table));
        }

        await ExecuteAsAdminAsync(
            DatabaseName, $"INSERT INTO test_faults.refused_inserts VALUES ('{tenantId}', '{table}')", cancellationToken);
        return new Armed(() => ExecuteAsAdminAsync(
            DatabaseName, $"DELETE FROM test_faults.refused_inserts WHERE tenant_id = '{tenantId}'", CancellationToken.None));
    }

    private sealed class Armed(Func<Task> disarm) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await disarm();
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
        var endpoint = new UriBuilder(_storage.GetBlobEndpoint()) { Path = StorageAccount }.Uri.ToString().TrimEnd('/');
        StorageSettings = new Dictionary<string, string?>
        {
            ["Storage:ServiceEndpoint"] = endpoint,
            ["Storage:PublicEndpoint"] = endpoint,
            ["Storage:AccountName"] = StorageAccount,
            ["Storage:AccountKey"] = StorageKey,
            ["Storage:AllowHttpLinks"] = "true",
        };

        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, MigratorConnectionString);
        await using (var db = new AppDbContext(options.Options, new TenantContext()))
        {
            await db.Database.MigrateAsync();
        }

        await ExecuteAsAdminAsync(DatabaseName, FaultsSql, CancellationToken.None);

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
