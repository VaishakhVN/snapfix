using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>
/// Deletes finished jobs once they are old enough (ADR 0005 and ADR 0020): succeeded jobs 30 days after they finished, dead
/// ones 90 days after, and only once an owner has resolved them. Never a pending or running job, whatever its age.
/// </summary>
public sealed class JobRetention(AppDbContext db)
{
    public static readonly TimeSpan Succeeded = TimeSpan.FromDays(30);

    public static readonly TimeSpan Dead = TimeSpan.FromDays(90);

    /// <summary>Small, so that a delete never holds many rows or runs long.</summary>
    public const int BatchSize = 500;

    /// <summary>
    /// Deletes up to one batch and returns how many it deleted. One statement, in its own transaction. Rows that another
    /// transaction holds (a retry, say) are skipped, and the condition is checked again on a row whose state changed while
    /// this statement waited, so a job made due again is never deleted.
    /// </summary>
    public Task<int> DeleteBatchAsync(CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM jobs
            WHERE id IN (
              SELECT id FROM jobs
              WHERE (status = 'Succeeded' AND finished_at < clock_timestamp() - {Succeeded})
                 OR (status = 'Dead' AND finished_at < clock_timestamp() - {Dead}
                     AND resolved_at IS NOT NULL AND resolved_at >= finished_at)
              ORDER BY finished_at
              LIMIT {BatchSize}
              FOR UPDATE SKIP LOCKED)
            """,
            cancellationToken);
}
