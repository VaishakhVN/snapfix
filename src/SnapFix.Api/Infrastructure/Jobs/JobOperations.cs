using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>A dead-lettered job that needs an owner's attention: metadata only, never what it was about.</summary>
public sealed record DeadJob(Guid Id, string Kind, int Attempts, DateTimeOffset CreatedAt, DateTimeOffset FinishedAt, bool WasRetried);

/// <summary>How far behind a shop's unfinished jobs are, by the database's clock.</summary>
public sealed record JobBacklog(DateTimeOffset? OldestCreatedAt, DateTimeOffset? OldestDueSince, bool IsBehind);

/// <summary>The outcome of an owner's action on a job.</summary>
public enum JobActionOutcome
{
    /// <summary>Recorded, and committed.</summary>
    Done,

    /// <summary>No such job in this shop.</summary>
    NotFound,

    /// <summary>This kind of job does not allow the action.</summary>
    NotAllowed,

    /// <summary>The job does not need attention (any more): it is not dead, or it was already resolved.</summary>
    NotNeeded,
}

/// <summary>
/// An owner's view of their shop's jobs, and the two things an owner may do about a dead one (ADR 0020). <c>jobs</c> has no
/// row-level security, so every statement here names the shop, which the caller takes from the signed-in owner.
/// </summary>
/// <remarks>
/// Each action is one conditional UPDATE outside any transaction: it commits when it returns, so whatever is logged after it
/// was persisted. The condition is the job's state, so two owners, or one owner twice, change it at most once.
/// </remarks>
public sealed class JobOperations(AppDbContext db, JobHandlerRegistry registry)
{
    /// <summary>A job due this long without finishing holds the shop back. Retries alone can take about 13 minutes.</summary>
    public static readonly TimeSpan BehindAfter = TimeSpan.FromMinutes(15);

    /// <summary>Dead jobs that need attention, newest first: died and not resolved since.</summary>
    private const string NeedsAttention = "status = 'Dead' AND (resolved_at IS NULL OR finished_at > resolved_at)";

    public async Task<IReadOnlyList<DeadJob>> DeadJobsAsync(Guid tenantId, int limit, CancellationToken cancellationToken) =>
        await db.Database.SqlQueryRaw<DeadJob>(
            $$"""
            SELECT id, kind, attempts, created_at, finished_at, resolution IS NOT NULL AS was_retried
            FROM jobs
            WHERE tenant_id = {0} AND {{NeedsAttention}}
            ORDER BY finished_at DESC, id
            LIMIT {1}
            """,
            tenantId,
            limit).ToListAsync(cancellationToken);

    public async Task<JobBacklog> BacklogAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<JobBacklog>(
            $"""
            SELECT min(created_at) AS oldest_created_at, min(due) AS oldest_due_since,
                   coalesce(clock_timestamp() - min(due) > {BehindAfter}, false) AS is_behind
            FROM (
              SELECT created_at,
                     CASE WHEN status = 'Running' OR available_at <= clock_timestamp() THEN available_at END AS due
              FROM jobs
              WHERE tenant_id = {tenantId} AND status IN ('Pending', 'Running')) unfinished
            """).ToListAsync(cancellationToken);
        return rows.Single();
    }

    /// <summary>
    /// Makes a dead job of a retryable kind due again, with every attempt available, and records who did it. The runner
    /// then claims it like any other job, so it runs under one lease at a time.
    /// </summary>
    public async Task<JobActionOutcome> RetryAsync(Guid tenantId, Guid jobId, Guid ownerId, CancellationToken cancellationToken)
    {
        var kinds = registry.KindsAllowing(JobManualAction.Retry).ToArray();
        var changed = await db.Database.ExecuteSqlRawAsync(
            $$"""
            UPDATE jobs
            SET status = 'Pending', attempts = 0, available_at = clock_timestamp(), finished_at = NULL,
                resolution = '{{JobResolution.Retried}}', resolved_at = clock_timestamp(), resolved_by = {2}
            WHERE id = {0} AND tenant_id = {1} AND kind = ANY ({3}) AND {{NeedsAttention}}
            """,
            [jobId, tenantId, ownerId, kinds],
            cancellationToken);
        return changed == 1 ? JobActionOutcome.Done : await WhyNotAsync(tenantId, jobId, JobManualAction.Retry, cancellationToken);
    }

    /// <summary>Records that an owner has dealt with a dead job of a kind that is never run again by hand.</summary>
    public async Task<JobActionOutcome> MarkHandledAsync(
        Guid tenantId, Guid jobId, Guid ownerId, CancellationToken cancellationToken)
    {
        // Every kind that may not be retried, including one this process does not know.
        var retryable = registry.KindsAllowing(JobManualAction.Retry).ToArray();
        var changed = await db.Database.ExecuteSqlRawAsync(
            $$"""
            UPDATE jobs
            SET resolution = '{{JobResolution.Handled}}', resolved_at = clock_timestamp(), resolved_by = {2}
            WHERE id = {0} AND tenant_id = {1} AND NOT (kind = ANY ({3})) AND {{NeedsAttention}}
            """,
            [jobId, tenantId, ownerId, retryable],
            cancellationToken);
        return changed == 1
            ? JobActionOutcome.Done
            : await WhyNotAsync(tenantId, jobId, JobManualAction.MarkHandled, cancellationToken);
    }

    /// <summary>The job's kind, if it is this shop's.</summary>
    public async Task<string?> KindOfAsync(Guid tenantId, Guid jobId, CancellationToken cancellationToken) =>
        (await db.Database.SqlQuery<string>(
            $"SELECT kind AS \"Value\" FROM jobs WHERE id = {jobId} AND tenant_id = {tenantId}").ToListAsync(cancellationToken))
        .SingleOrDefault();

    private async Task<JobActionOutcome> WhyNotAsync(
        Guid tenantId, Guid jobId, JobManualAction action, CancellationToken cancellationToken) =>
        await KindOfAsync(tenantId, jobId, cancellationToken) switch
        {
            null => JobActionOutcome.NotFound,
            { } kind when registry.ManualActionOf(kind) != action => JobActionOutcome.NotAllowed,
            _ => JobActionOutcome.NotNeeded,
        };
}
