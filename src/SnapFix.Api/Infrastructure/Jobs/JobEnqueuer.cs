using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>Adds jobs for the current tenant.</summary>
public sealed class JobEnqueuer(AppDbContext db, ITenantContext tenant)
{
    /// <summary>
    /// Adds a job in the caller's transaction, so it exists only if the work that needs it is committed.
    /// </summary>
    /// <param name="kind">A registered handler's kind.</param>
    /// <param name="subjectId">What the job is about.</param>
    /// <param name="orderingKey">
    /// Jobs of a shop with the same key run one after another, in insertion order. The caller must hold a lock
    /// that serializes inserts for the key; otherwise a later job could become visible first.
    /// </param>
    /// <param name="delay">How long to wait before the first attempt.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    public async Task<Guid> EnqueueAsync(
        string kind, Guid subjectId, Guid? orderingKey, TimeSpan delay, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A job must be added inside the transaction of the work that needs it.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        var id = Guid.CreateVersion7();
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO jobs (id, tenant_id, kind, subject_id, ordering_key, status, attempts, created_at, available_at)
            VALUES ({id}, {tenantId}, {kind}, {subjectId}, {orderingKey}, 'Pending', 0,
                    clock_timestamp(), clock_timestamp() + {delay})
            """,
            cancellationToken);
        return id;
    }

    /// <summary>
    /// Keeps jobs that have never been due from starting until the caller's transaction ends. False if any has been
    /// due, even if it was then given back: it may already have acted, and the caller must not rely on it.
    /// </summary>
    /// <remarks>Claiming skips locked rows, and a claim that came first makes this wait and then see it.</remarks>
    public async Task<bool> TryHoldBackAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Jobs are held back until the end of a transaction.");
        }

        var idArray = ids.ToArray();
        var tenantId = tenant.TenantId;
        var held = await db.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM jobs
            WHERE id = ANY ({idArray}) AND tenant_id = {tenantId}
              AND status = 'Pending' AND attempts = 0 AND available_at > clock_timestamp()
            ORDER BY id
            FOR UPDATE
            """).ToListAsync(cancellationToken);
        return held.Count == idArray.Length;
    }
}
