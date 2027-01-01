namespace SnapFix.Api.Modules.Inventory.Contracts;

/// <summary>A part's stock as an estimate sees it, read under the part's lock.</summary>
public sealed record PartStock(Guid PartId, string Sku, bool Archived, int OnHand, int Reserved)
{
    public int Available => OnHand - Reserved;
}

/// <summary>A part as an estimate copies it: its name and SKU, and whether it is archived. Read without a lock.</summary>
public sealed record PartInfo(Guid PartId, string Name, string Sku, bool Archived);

/// <summary>
/// What Estimates needs from stock (ADR 0027, R7 and R2). Callers lock a part before they change its balance, and lock the work order
/// before any part. Every method works inside the caller's transaction.
/// </summary>
public interface IStockLedger
{
    /// <summary>Reads a part of this shop without a lock, or null when there is none.</summary>
    Task<PartInfo?> FindPartAsync(Guid partId, CancellationToken cancellationToken);

    /// <summary>Takes the part's balance lock (FOR UPDATE) and reads the part. Null when the tenant has no such part.</summary>
    Task<PartStock?> LockPartAsync(Guid partId, CancellationToken cancellationToken);

    /// <summary>
    /// Reserves up to <paramref name="requested"/> units of the part for an estimate, and returns how many were reserved: the
    /// lesser of the request and what is available. The caller holds the part's lock.
    /// </summary>
    Task<int> ReserveAsync(
        Guid partId, int requested, Guid workOrderId, Guid estimateId, Guid? actorUserId, CancellationToken cancellationToken);

    /// <summary>Releases reserved units of the part for an estimate. The caller holds the part's lock.</summary>
    Task ReleaseAsync(
        Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid? actorUserId, CancellationToken cancellationToken);

    /// <summary>Asks for the part's shortfalls to be filled, in a job of the caller's own transaction (ADR 0027, D14).</summary>
    Task RequestFillAsync(Guid partId, CancellationToken cancellationToken);
}

/// <summary>The job kind that fills a part's shortfalls. Inventory enqueues it; Estimates handles it.</summary>
public static class StockFill
{
    public const string Kind = "inventory.fill-part";
}
