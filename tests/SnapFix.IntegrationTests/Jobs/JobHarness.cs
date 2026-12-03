using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Jobs;

/// <summary>A job row as stored, with its due time relative to the database's clock.</summary>
internal sealed record JobRow(string Status, int Attempts, bool HasLease, bool IsFinished, double DueInSeconds);

/// <summary>
/// The real job services against the shared database, without the background loop, so that each test decides
/// when something is claimed. Every harness has its own kind and shop, so tests cannot take each other's jobs.
/// </summary>
internal sealed class JobHarness : IAsyncDisposable
{
    private readonly IntegrationFixture _fixture;
    private readonly ServiceProvider _services;

    private JobHarness(IntegrationFixture fixture, Guid tenantId, Action<JobOptions>? configure, Action<IServiceCollection, string>? addHandler)
    {
        _fixture = fixture;
        TenantId = tenantId;
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(Logs));
        services.AddDbContext<AppDbContext>(o => AppDbContext.Configure(o, fixture.AppConnectionString()));
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<TenantUnitOfWork>();
        services.AddJobs(new ConfigurationBuilder().Build());
        services.Configure(configure ?? (_ => { }));
        services.AddSingleton(Probe);
        (addHandler ?? ((s, kind) => s.AddJobHandler<ProbeHandler>(kind)))(services, Kind);
        _services = services.BuildServiceProvider(validateScopes: true);
    }

    public string Kind { get; } = $"probe-{Guid.NewGuid():N}";

    public Guid TenantId { get; }

    public Probe Probe { get; } = new();

    public JobLogs Logs { get; } = new();

    public JobRunner Runner => _services.GetRequiredService<JobRunner>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<JobHarness> CreateAsync(
        IntegrationFixture fixture,
        Action<JobOptions>? configure = null,
        Action<IServiceCollection, string>? addHandler = null)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        return new JobHarness(fixture, shop.TenantId, configure, addHandler);
    }

    public Task<Guid> EnqueueAsync(Guid? orderingKey = null, TimeSpan delay = default, Guid? tenantId = null, Guid? subjectId = null) =>
        InTenantAsync(tenantId ?? TenantId, async services =>
        {
            await using var transaction = await services.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);
            var id = await services.GetRequiredService<JobEnqueuer>()
                .EnqueueAsync(Kind, subjectId ?? Guid.NewGuid(), orderingKey, delay, Ct);
            await transaction.CommitAsync(Ct);
            return id;
        });

    public async Task<ClaimedJob?> ClaimAsync(string? kind = null)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JobStore>()
            .ClaimAsync([kind ?? Kind], new JobOptions().Lease, Ct);
    }

    public Task<bool> FinishAsync(ClaimedJob job) => InTenantAsync(job.TenantId, async services =>
    {
        await using var transaction = await services.GetRequiredService<TenantUnitOfWork>().BeginAsync(Ct);
        var finished = await services.GetRequiredService<JobStore>().TryFinishAsync(job, Ct);
        await transaction.CommitAsync(Ct);
        return finished;
    });

    public Task<bool> ReleaseAsync(ClaimedJob job, TimeSpan delay) =>
        InTenantAsync(job.TenantId, s => s.GetRequiredService<JobStore>().TryReleaseAsync(job, delay, Ct));

    public async Task<T> InTenantAsync<T>(Guid tenantId, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
        return await action(scope.ServiceProvider);
    }

    /// <summary>As if the lease ran out, without the wait.</summary>
    public Task ExpireLeaseAsync(Guid id) =>
        ExecuteAsync("UPDATE jobs SET lease_expires_at = clock_timestamp() - interval '1 second' WHERE id = @id", id);

    /// <summary>As if the job had been added that long ago.</summary>
    public Task AgeAsync(Guid id, int minutes) =>
        ExecuteAsync($"UPDATE jobs SET created_at = created_at - interval '{minutes} minutes' WHERE id = @id", id);

    /// <summary>As if a delay passed, without the wait.</summary>
    public Task MakeDueAsync(Guid id) =>
        ExecuteAsync("UPDATE jobs SET available_at = clock_timestamp() WHERE id = @id", id);

    public async Task<JobRow> ReadAsync(Guid id)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT status, attempts, lease_token IS NOT NULL, finished_at IS NOT NULL,
                   extract(epoch FROM available_at - clock_timestamp())::float8
            FROM jobs WHERE id = @id
            """, connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return new JobRow(
            reader.GetString(0), reader.GetInt32(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetDouble(4));
    }

    /// <summary>The shop's capacity (initially 1), which the probe's final writes increase: an effect to count.</summary>
    public async Task<int> CapacityAsync() => int.Parse(
        await _fixture.ReadAsTenantAsync(TenantId, "SELECT capacity::text FROM shop_profiles", Ct),
        CultureInfo.InvariantCulture);

    public async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(_fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        return connection;
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private async Task ExecuteAsync(string sql, Guid id)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }
}

/// <summary>The errors the runner logged.</summary>
internal sealed class JobLogs : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<string> _errors = new();

    public IReadOnlyCollection<string> Errors => _errors;

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
        {
            _errors.Enqueue(formatter(state, exception));
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>What the probe handler does, and how often it was asked.</summary>
internal sealed class Probe
{
    private int _handled;
    private int _deadLettered;

    public int Handled => _handled;

    public int DeadLettered => _deadLettered;

    public Func<JobContext, AppDbContext, CancellationToken, Task> OnHandle { get; set; } = (_, _, _) => Task.CompletedTask;

    public Func<JobContext, AppDbContext, CancellationToken, Task> OnDeadLetter { get; set; } = (_, _, _) => Task.CompletedTask;

    /// <summary>Runs after the final write, before the commit.</summary>
    public Func<JobContext, AppDbContext, CancellationToken, Task> OnComplete { get; set; } = (_, _, _) => Task.CompletedTask;

    public void CountHandled() => Interlocked.Increment(ref _handled);

    public void CountDeadLettered() => Interlocked.Increment(ref _deadLettered);
}

internal sealed class ProbeHandler(Probe probe, AppDbContext db) : IJobHandler
{
    public async Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        probe.CountHandled();
        await probe.OnHandle(job, db, cancellationToken);
        return async ct =>
        {
            await AddToCapacityAsync(1, ct);
            await probe.OnComplete(job, db, ct);
        };
    }

    public async Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken)
    {
        probe.CountDeadLettered();
        await probe.OnDeadLetter(job, db, cancellationToken);
        return ct => AddToCapacityAsync(10, ct);
    }

    private Task<int> AddToCapacityAsync(int amount, CancellationToken cancellationToken) =>
        db.ShopProfiles.ExecuteUpdateAsync(
            s => s.SetProperty(p => p.Capacity, p => p.Capacity + amount), cancellationToken);
}
