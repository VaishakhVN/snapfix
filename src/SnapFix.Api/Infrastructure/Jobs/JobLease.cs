using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>The lease of the job that the current scope runs. The runner sets it.</summary>
public sealed class JobLease(AppDbContext db)
{
    private ClaimedJob? _job;

    public void Set(ClaimedJob job) => _job = job;

    /// <summary>The token of the running job's lease: what proves, later, which attempt did something.</summary>
    public Guid Token => (_job ?? throw new InvalidOperationException("No job is running in this scope.")).LeaseToken;

    /// <summary>
    /// Whether the job is still this runner's. Ask immediately before an effect that cannot be undone. It only narrows
    /// the gap: the lease can still be lost between the answer and the effect.
    /// </summary>
    public async Task<bool> IsHeldAsync(CancellationToken cancellationToken)
    {
        var job = _job ?? throw new InvalidOperationException("No job is running in this scope.");
        var rows = await db.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM jobs
            WHERE id = {job.Id} AND tenant_id = {job.TenantId} AND status = 'Running'
              AND lease_token = {job.LeaseToken} AND lease_expires_at > clock_timestamp()
            """).ToListAsync(cancellationToken);
        return rows.Count == 1;
    }
}
