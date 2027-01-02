using Microsoft.EntityFrameworkCore;
using Npgsql;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Inventory.Domain;
using SnapFix.Api.Modules.Inventory.Persistence;

namespace SnapFix.Api.Modules.Inventory;

/// <summary>Why a stock or part change was refused. Nothing is written on a refusal.</summary>
public enum InventoryRefusal
{
    NotFound,
    Stale,
    SkuTaken,
    PartArchived,
    InsufficientStock,
    TooMuchStock,
    SubmissionReused,
    ListFull,
}

/// <summary>A command's result: the value, or the refusal that stopped it.</summary>
public sealed record InventoryResult<T>(T? Value, InventoryRefusal? Refusal)
{
    public bool Succeeded => Refusal is null;
}

/// <summary>Factories for <see cref="InventoryResult{T}"/>.</summary>
public static class InventoryResult
{
    public static InventoryResult<T> Success<T>(T value) => new(value, null);

    public static InventoryResult<T> Refused<T>(InventoryRefusal refusal) => new(default, refusal);
}

/// <summary>
/// The stock rules (ADR 0027). Every change to a part's stock first locks its balance row (FOR UPDATE), then re-reads the part
/// under that lock, so that an archive and a receipt cannot interleave. The database backs each rule with a CHECK or a trigger.
/// </summary>
public sealed class InventoryCommands(AppDbContext db, ITenantContext tenant, TimeProvider time, JobEnqueuer jobs)
{
    /// <summary>Adds a part. Owners only, enforced by the route. The count of active parts is checked under a list lock.</summary>
    public async Task<InventoryResult<Part>> CreatePartAsync(string sku, string name, int? reorderLevel, CancellationToken ct)
    {
        await ListLimits.LockAsync(db, tenant.TenantId, "parts", ct);
        if (await db.Parts.CountAsync(p => p.ArchivedAt == null, ct) >= ListLimits.ActiveParts)
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.ListFull);
        }

        var part = Part.Create(tenant.TenantId, sku, name, reorderLevel, time.GetUtcNow());
        db.Parts.Add(part);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_parts_sku_ci"))
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.SkuTaken);
        }

        return InventoryResult.Success(part);
    }

    /// <summary>Changes a part's name and reorder level. The version must be the one the edit was based on. The SKU never changes (D17).</summary>
    public async Task<InventoryResult<Part>> UpdatePartAsync(Guid id, long version, string name, int? reorderLevel, CancellationToken ct)
    {
        var part = await db.Parts.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (part is null)
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.NotFound);
        }

        if (part.Version != version)
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.Stale);
        }

        part.Update(name, reorderLevel);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.Stale);
        }

        return InventoryResult.Success(part);
    }

    /// <summary>
    /// Archives a part (ADR 0027, R8): it takes no new receipt, estimate line or reservation, and its stock, its reservations and its
    /// history stay. Repeating it changes nothing. It takes the balance lock, so whoever is already relying on the part's status (a
    /// receipt, a confirmation, an approval) finishes first.
    /// </summary>
    public async Task<InventoryResult<Part>> ArchivePartAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Parts.AnyAsync(p => p.Id == id, ct))
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.NotFound);
        }

        await StockBalanceLock.LockAsync(db, tenant.TenantId, id, ct);
        var part = await db.Parts.SingleAsync(p => p.Id == id, ct);
        if (part.IsArchived)
        {
            return InventoryResult.Success(part);
        }

        part.Archive(time.GetUtcNow());
        return await SaveStatusAsync(part, ct);
    }

    /// <summary>
    /// Restores the normal rules for an archived part (ADR 0027, R8). Repeating it changes nothing. The part counts toward the shop's
    /// limit again, and its open shortfalls may be filled again, so it asks for a fill.
    /// </summary>
    public async Task<InventoryResult<Part>> UnarchivePartAsync(Guid id, CancellationToken ct)
    {
        await ListLimits.LockAsync(db, tenant.TenantId, "parts", ct);
        if (!await db.Parts.AnyAsync(p => p.Id == id, ct))
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.NotFound);
        }

        await StockBalanceLock.LockAsync(db, tenant.TenantId, id, ct);
        var part = await db.Parts.SingleAsync(p => p.Id == id, ct);
        if (!part.IsArchived)
        {
            return InventoryResult.Success(part);
        }

        if (await db.Parts.CountAsync(p => p.ArchivedAt == null, ct) >= ListLimits.ActiveParts)
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.ListFull);
        }

        part.Unarchive();
        var saved = await SaveStatusAsync(part, ct);
        if (saved.Succeeded)
        {
            await jobs.EnqueueAsync(StockFill.Kind, id, orderingKey: null, delay: TimeSpan.Zero, ct);
        }

        return saved;
    }

    /// <summary>Saves an archive or its undo. An edit of the part's name takes no balance lock, so it can still win the race.</summary>
    private async Task<InventoryResult<Part>> SaveStatusAsync(Part part, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return InventoryResult.Success(part);
        }
        catch (DbUpdateConcurrencyException)
        {
            return InventoryResult.Refused<Part>(InventoryRefusal.Stale);
        }
    }

    /// <summary>
    /// Records a receipt, a count correction or a write-off once, and returns the stock as it is now (ADR 0027, decisions 2, 3 and 8, and
    /// C1). Only a receipt is refused for an archived part. Stock that goes out must leave on hand at or above what is reserved (AC-C).
    /// </summary>
    public async Task<InventoryResult<(Part Part, StockBalance Balance)>> RecordAsync(ShelfChange change, CancellationToken ct)
    {
        if (!await db.Parts.AnyAsync(p => p.Id == change.PartId, ct))
        {
            return Refused(InventoryRefusal.NotFound);
        }

        var balance = await StockBalanceLock.LockAsync(db, tenant.TenantId, change.PartId, ct);
        var part = await db.Parts.SingleAsync(p => p.Id == change.PartId, ct);

        // A repeat is answered before any rule is judged. The first request was accepted, and the stock or the part may have changed
        // since, for example because that very change used the room that was left.
        var recorded = await db.StockMovements.AsNoTracking()
            .SingleOrDefaultAsync(m => m.TenantId == tenant.TenantId && m.SubmissionId == change.SubmissionId, ct);
        if (recorded is not null)
        {
            return recorded.Records(change) ? InventoryResult.Success((part, balance)) : Refused(InventoryRefusal.SubmissionReused);
        }

        if (change.Kind == StockMovementKind.Receipt && part.IsArchived)
        {
            return Refused(InventoryRefusal.PartArchived);
        }

        if (!change.AddsStock && change.Quantity > balance.Available)
        {
            return Refused(InventoryRefusal.InsufficientStock);
        }

        if (change.AddsStock && balance.OnHand > StockLimits.MaxOnHand - change.Quantity)
        {
            return Refused(InventoryRefusal.TooMuchStock);
        }

        db.StockMovements.Add(StockMovement.Shelf(balance, change, time.GetUtcNow()));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_stock_movements_submission"))
        {
            // The ID was used for another part at the same moment. That request held another part's lock, so only the index sees both.
            return Refused(InventoryRefusal.SubmissionReused);
        }

        if (change.AddsStock)
        {
            // New stock may cover a shortfall of an approved estimate. The fill runs in a job of this transaction (ADR 0027, D14).
            await jobs.EnqueueAsync(StockFill.Kind, change.PartId, orderingKey: null, delay: TimeSpan.Zero, ct);
        }

        return InventoryResult.Success((part, balance));

        static InventoryResult<(Part, StockBalance)> Refused(InventoryRefusal refusal) =>
            InventoryResult.Refused<(Part, StockBalance)>(refusal);
    }

    private static bool IsUniqueViolation(DbUpdateException error, string constraint) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: var name } && name == constraint;
}
