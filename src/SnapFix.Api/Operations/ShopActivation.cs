using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Operations;

/// <summary>What deactivating or reactivating a shop did.</summary>
public enum ShopActivationOutcome
{
    Done,
    NotFound,
    AlreadySo,
}

/// <summary>
/// Deactivates and reactivates a shop (ADR 0021), only through the admin command on the shop's computer. Deactivating is one
/// transaction: the shop's row; the assistant switch's version, so that no turn from before applies again (each turn is bound
/// to it); every account's security stamp, so that no sign-in from before survives a later reactivation; then every reply
/// still queued, withdrawn as staff withdraw one, so that none is sent after a reactivation. Reactivating changes the shop's
/// row only: it revives no turn, sign-in or reply.
/// </summary>
public sealed class ShopActivation(AppDbContext db, TenantContext tenant, TenantUnitOfWork unitOfWork)
{
    public async Task<(ShopActivationOutcome Outcome, int WithdrawnReplies)> DeactivateAsync(
        Guid tenantId, CancellationToken cancellationToken)
    {
        tenant.Set(tenantId);
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        if (await LockAsync(tenantId, cancellationToken) is not { } isActive)
        {
            return (ShopActivationOutcome.NotFound, 0);
        }

        if (!isActive)
        {
            return (ShopActivationOutcome.AlreadySo, 0);
        }

        await db.Database.ExecuteSqlAsync(
            $"UPDATE tenants SET is_active = false WHERE id = {tenantId}", cancellationToken);

        // Waits for a turn that holds the switch (TurnEndings.ReadSettingsAsync) to commit, so that a reply it queued is
        // withdrawn below. Any later turn check sees the new version, or the inactive shop, and stops.
        await db.Database.ExecuteSqlAsync(
            $"UPDATE assistant_settings SET version = version + 1 WHERE tenant_id = {tenantId}", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE users SET security_stamp = upper(replace(gen_random_uuid()::text, '-', '')),
                             concurrency_stamp = gen_random_uuid()::text
            WHERE tenant_id = {tenantId}
            """,
            cancellationToken);

        // messages has row-level security: the transaction is the shop's. A reply whose earlier attempt failed is withdrawn
        // too: its next attempt then asks the channel instead of sending. Only an attempt already past its check, and
        // handing over now, can still go out: the accepted in-flight window (ADR 0021).
        var withdrawn = await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE messages SET withdrawn_at = clock_timestamp()
            WHERE direction = 'Outbound' AND status = 'Queued' AND withdrawn_at IS NULL
            """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (ShopActivationOutcome.Done, withdrawn);
    }

    public async Task<ShopActivationOutcome> ReactivateAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        tenant.Set(tenantId);
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        if (await LockAsync(tenantId, cancellationToken) is not { } isActive)
        {
            return ShopActivationOutcome.NotFound;
        }

        if (isActive)
        {
            return ShopActivationOutcome.AlreadySo;
        }

        await db.Database.ExecuteSqlAsync($"UPDATE tenants SET is_active = true WHERE id = {tenantId}", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ShopActivationOutcome.Done;
    }

    /// <summary>
    /// The shop's row, locked, so that two commands cannot interleave. Null if there is no such shop. Not FOR UPDATE: a row
    /// that references the shop takes a key share of it, and a turn may insert one while it holds the switch, which
    /// deactivation waits for.
    /// </summary>
    private async Task<bool?> LockAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await db.Database.SqlQuery<bool>(
                $"SELECT is_active AS \"Value\" FROM tenants WHERE id = {tenantId} FOR NO KEY UPDATE")
            .ToListAsync(cancellationToken))
        .Cast<bool?>().SingleOrDefault();
}
