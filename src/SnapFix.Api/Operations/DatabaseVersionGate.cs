using Microsoft.EntityFrameworkCore;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Operations;

/// <summary>How the database's applied migrations compare with this version's own (ADR 0017).</summary>
public enum DatabaseVersionState
{
    /// <summary>Exactly this version's migrations: the API may start.</summary>
    Current,

    /// <summary>No migration applied yet: a new installation, not yet installed with the upgrade script.</summary>
    Fresh,

    /// <summary>An earlier version's migrations, in order: the upgrade script must bring it up to date first.</summary>
    Behind,

    /// <summary>A migration this version does not know: a newer SnapFix migrated it. This older version must not run.</summary>
    Newer,

    /// <summary>Known migrations, but not an earlier version's sequence. Nothing may run until someone looks.</summary>
    Mismatch,
}

/// <summary>
/// In production the API starts only on a database at exactly its own version (ADR 0017). Ordinary startup never migrates:
/// only the upgrade script does, after a verified backup. So an API refuses a database that is behind it (not upgraded yet,
/// or a partly applied upgrade), ahead of it (an older API after an upgrade), or empty (not installed yet). It reads only the
/// migration history, as the app's own role.
/// </summary>
public static class DatabaseVersionGate
{
    private static readonly TimeSpan WaitForDatabase = TimeSpan.FromSeconds(60);

    public static DatabaseVersionState Compare(IReadOnlyList<string> known, IReadOnlyCollection<string> applied)
    {
        if (applied.Count == 0)
        {
            return DatabaseVersionState.Fresh;
        }

        if (applied.Any(id => !known.Contains(id, StringComparer.Ordinal)))
        {
            return DatabaseVersionState.Newer;
        }

        // Migrations apply in order, so an earlier version's database holds exactly the first n of this version's.
        var ordered = applied.Order(StringComparer.Ordinal).ToList();
        if (!ordered.SequenceEqual(known.Take(ordered.Count), StringComparer.Ordinal))
        {
            return DatabaseVersionState.Mismatch;
        }

        return ordered.Count == known.Count ? DatabaseVersionState.Current : DatabaseVersionState.Behind;
    }

    /// <summary>Why the API must not start, in words for the shop's administrator; null if it may.</summary>
    public static string? Problem(DatabaseVersionState state, string? databaseVersion, string ownVersion) => state switch
    {
        DatabaseVersionState.Current => null,
        DatabaseVersionState.Fresh =>
            "the database has no SnapFix tables yet. Install with the upgrade script (README \"Upgrades\"); ordinary startup never migrates.",
        DatabaseVersionState.Behind =>
            $"the database is at {databaseVersion}, older than this version ({ownVersion}). Run the upgrade script (README \"Upgrades\"): it backs up first, then migrates. Ordinary startup never migrates.",
        DatabaseVersionState.Newer =>
            $"the database is at {databaseVersion}, which this version ({ownVersion}) does not know: a newer SnapFix upgraded it. An older version must never run against it. Start the version that upgraded it, or restore the backup taken before that upgrade (README \"Upgrades\").",
        _ =>
            $"the database's migrations do not match any version of this SnapFix (latest {databaseVersion}, this version {ownVersion}). Nothing was started; see README \"Upgrades\".",
    };

    /// <summary>Throws if the API must not start against this database. Waits a while for a database that is starting.</summary>
    public static async Task EnsureCurrentAsync(string connectionString, CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, connectionString);
        await using var db = new AppDbContext(options.Options, new TenantContext());
        var known = db.Database.GetMigrations().ToList();
        var applied = await ReadAppliedAsync(db, cancellationToken);

        var state = Compare(known, applied);
        if (Problem(state, applied.Order(StringComparer.Ordinal).LastOrDefault(), known.LastOrDefault() ?? "none") is { } problem)
        {
            throw new InvalidOperationException($"SnapFix refuses to start: {problem}");
        }
    }

    private static async Task<IReadOnlyCollection<string>> ReadAppliedAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + WaitForDatabase;
        while (true)
        {
            try
            {
                return (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            }
            catch (NpgsqlException exception) when (exception.IsTransient && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }
}
