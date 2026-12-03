using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>
/// A job this process holds the lease of. Exhausted means that every attempt was used before this claim, so
/// the job can only be dead-lettered.
/// </summary>
public sealed record ClaimedJob(
    Guid Id, Guid TenantId, string Kind, Guid SubjectId, int Attempts, Guid LeaseToken, bool IsExhausted, TimeSpan Age);

/// <summary>
/// Claims and finishes jobs. The only code that queries <c>jobs</c> without a tenant. PostgreSQL's clock
/// decides every lease, so processes need not agree on the time.
/// </summary>
public sealed class JobStore(AppDbContext db)
{
    /// <summary>
    /// Claims the next due job, or one whose lease expired, and counts the attempt. Runs as one statement in
    /// its own short transaction. Null if there is nothing to do.
    /// </summary>
    public async Task<ClaimedJob?> ClaimAsync(
        IReadOnlyList<string> kinds, TimeSpan lease, CancellationToken cancellationToken)
    {
        var token = Guid.NewGuid();
        var kindArray = kinds.ToArray();

        // SKIP LOCKED passes over a job that another runner is claiming or finishing. A job that another
        // runner claimed after this statement began is checked again with its new values and left alone.
        var rows = await db.Database.SqlQuery<ClaimedJob>(
            $"""
            WITH next AS (
              SELECT j.id, j.attempts >= {JobPolicy.MaxAttempts} AS is_exhausted
              FROM jobs j
              WHERE j.kind = ANY ({kindArray})
                AND ((j.status = 'Pending' AND j.available_at <= clock_timestamp())
                  OR (j.status = 'Running' AND j.lease_expires_at <= clock_timestamp()))
                AND NOT EXISTS (
                  SELECT 1 FROM jobs earlier
                  WHERE earlier.tenant_id = j.tenant_id AND earlier.ordering_key = j.ordering_key
                    AND earlier.sequence < j.sequence AND earlier.status IN ('Pending', 'Running'))
              ORDER BY j.available_at, j.sequence
              LIMIT 1
              FOR UPDATE OF j SKIP LOCKED)
            UPDATE jobs
            SET status = 'Running', lease_token = {token}, lease_expires_at = clock_timestamp() + {lease},
                attempts = jobs.attempts + CASE WHEN next.is_exhausted THEN 0 ELSE 1 END
            FROM next
            WHERE jobs.id = next.id
            RETURNING jobs.id, jobs.tenant_id, jobs.kind, jobs.subject_id, jobs.attempts, jobs.lease_token,
                      next.is_exhausted, clock_timestamp() - jobs.created_at AS age
            """).ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    /// <summary>
    /// Gives the job its final status if the lease is still held, and keeps the row locked until the caller's
    /// transaction ends. False means another runner has taken over and nothing may be written.
    /// </summary>
    public async Task<bool> TryFinishAsync(ClaimedJob job, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A job must be finished inside the transaction of its final writes.");
        }

        var status = (job.IsExhausted ? JobStatus.Dead : JobStatus.Succeeded).ToString();
        return await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE jobs
            SET status = {status}, finished_at = clock_timestamp(), lease_token = NULL, lease_expires_at = NULL
            WHERE id = {job.Id} AND status = 'Running' AND lease_token = {job.LeaseToken}
            """,
            cancellationToken) == 1;
    }

    /// <summary>Gives up the lease, making the job available after the delay. False if the lease was lost.</summary>
    public Task<bool> TryReleaseAsync(ClaimedJob job, TimeSpan delay, CancellationToken cancellationToken) =>
        TryReleaseAsync(job, delay, attemptsToReturn: 0, cancellationToken);

    /// <summary>
    /// Gives up the lease because the process is shutting down. The attempt does not count, except that an
    /// exhausted job stays exhausted. False if the lease was lost.
    /// </summary>
    public Task<bool> TryHandOverAsync(ClaimedJob job, CancellationToken cancellationToken) =>
        TryReleaseAsync(job, TimeSpan.Zero, attemptsToReturn: job.IsExhausted ? 0 : 1, cancellationToken);

    private async Task<bool> TryReleaseAsync(
        ClaimedJob job, TimeSpan delay, int attemptsToReturn, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE jobs
            SET status = 'Pending', attempts = attempts - {attemptsToReturn}, available_at = clock_timestamp() + {delay},
                lease_token = NULL, lease_expires_at = NULL
            WHERE id = {job.Id} AND status = 'Running' AND lease_token = {job.LeaseToken}
            """,
            cancellationToken) == 1;
}
