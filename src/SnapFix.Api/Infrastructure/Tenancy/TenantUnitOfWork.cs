using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SnapFix.Api.Infrastructure.Persistence;

namespace SnapFix.Api.Infrastructure.Tenancy;

/// <summary>
/// Opens the transaction that all tenant-owned data access must run inside.
/// </summary>
/// <remarks>
/// The tenant id is handed to PostgreSQL with <c>set_config(name, value, is_local: true)</c>, the
/// equivalent of <c>SET LOCAL</c>. The setting is discarded at COMMIT/ROLLBACK, so a pooled
/// connection can never carry one tenant's context into another request, and the design keeps
/// working behind a transaction-mode pooler such as PgBouncer. Outside this transaction the
/// row-level security policies see no tenant and return no rows (fail closed).
/// </remarks>
public sealed class TenantUnitOfWork(AppDbContext db, ITenantContext tenant)
{
    public const string TenantSetting = "app.tenant_id";

    /// <summary>
    /// For writes: Read Committed, so a version-checked update that waited for a competing save
    /// re-evaluates its condition against the committed row.
    /// </summary>
    public Task<IDbContextTransaction> BeginAsync(CancellationToken cancellationToken) =>
        BeginAsync(IsolationLevel.ReadCommitted, readOnly: false, cancellationToken);

    /// <summary>
    /// For reads: one Repeatable Read snapshot for every statement, and writes are refused. Read-only
    /// transactions at this level do not fail with serialization errors, so no retry is needed.
    /// </summary>
    public Task<IDbContextTransaction> BeginReadOnlyAsync(CancellationToken cancellationToken) =>
        BeginAsync(IsolationLevel.RepeatableRead, readOnly: true, cancellationToken);

    private async Task<IDbContextTransaction> BeginAsync(
        IsolationLevel isolation, bool readOnly, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId.ToString();
        var transaction = await db.Database.BeginTransactionAsync(isolation, cancellationToken);
        try
        {
            if (readOnly)
            {
                await db.Database.ExecuteSqlAsync($"SET TRANSACTION READ ONLY", cancellationToken);
            }

            await db.Database.ExecuteSqlAsync(
                $"SELECT set_config('app.tenant_id', {tenantId}, true)", cancellationToken);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}
