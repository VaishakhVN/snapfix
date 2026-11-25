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

    public async Task<IDbContextTransaction> BeginAsync(CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId.ToString();
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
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
