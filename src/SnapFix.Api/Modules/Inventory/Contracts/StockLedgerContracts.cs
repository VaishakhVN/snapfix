namespace SnapFix.Api.Modules.Inventory.Contracts;

/// <summary>A part's stock as an estimate sees it, read under the part's lock.</summary>
public sealed record PartStock(Guid PartId, string Sku, bool Archived, int OnHand, int Reserved)
{
    public int Available => OnHand - Reserved;
}

/// <summary>A part as an estimate copies it: its name and SKU, and whether it is archived.</summary>
public sealed record PartInfo(Guid PartId, string Name, string Sku, bool Archived);

/// <summary>
/// What Estimates needs from stock (ADR 0027, R7 and R2). Callers lock the work order before any part, and lock every part they touch
/// in <see cref="PartOrder"/> before they change one. Every method works inside the caller's transaction, and the caller saves.
/// </summary>
public interface IStockLedger
{
    /// <summary>
    /// Reads parts of this shop and holds their archived flag until the transaction ends: each balance row is locked FOR SHARE, in
    /// <see cref="PartOrder"/>, and an archive takes the same row FOR UPDATE (ADR 0027, F7). A part the shop does not have is left out.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, PartInfo>> ReadPartsSharedAsync(IReadOnlyCollection<Guid> partIds, CancellationToken cancellationToken);

    /// <summary>Takes the part's balance lock (FOR UPDATE) and reads the part. Null when the tenant has no such part.</summary>
    Task<PartStock?> LockPartAsync(Guid partId, CancellationToken cancellationToken);

    /// <summary>
    /// Reserves up to <paramref name="requested"/> units of the part for an estimate, and returns how many were reserved: the
    /// lesser of the request and what is available. The caller holds the part's lock. Only a fill has no actor.
    /// </summary>
    Task<int> ReserveAsync(
        Guid partId, int requested, Guid workOrderId, Guid estimateId, Guid? actorUserId, CancellationToken cancellationToken);

    /// <summary>Releases reserved units of the part for an estimate. The caller holds the part's lock.</summary>
    Task ReleaseAsync(
        Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid actorUserId, CancellationToken cancellationToken);

    /// <summary>
    /// Uses reserved units on a work order, for one line of its approved estimate, and returns the movement (ADR 0027, decisions 6 and
    /// 15). The caller holds the part's lock and has checked what is approved and reserved for the work order.
    /// </summary>
    Task<Guid> ConsumeAsync(
        Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid estimateLineId, Guid actorUserId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Puts units of one consumption back on the shelf at the cost they left with, and returns the movement (ADR 0027, R10 and F14).
    /// Null when more units were asked for than are still out; nothing is changed then. The caller holds the part's lock.
    /// </summary>
    Task<Guid?> ReturnAsync(
        Guid consumptionId, int quantity, string reason, Guid actorUserId, CancellationToken cancellationToken);

    /// <summary>
    /// Records a waived shortfall in the movement history, and returns the movement (ADR 0027, D16). It changes no stock. The caller
    /// holds the part's lock.
    /// </summary>
    Task<Guid> RecordWaiverAsync(
        Guid partId, int quantity, Guid workOrderId, Guid estimateId, string reason, Guid actorUserId, CancellationToken cancellationToken);

    /// <summary>Asks for the part's shortfalls to be filled, in a job of the caller's own transaction (ADR 0027, D14).</summary>
    Task RequestFillAsync(Guid partId, CancellationToken cancellationToken);
}

/// <summary>What happened to a part on a work order.</summary>
public enum PartMovementKind
{
    /// <summary>Units were used.</summary>
    Used,

    /// <summary>Used units came back. It names the use it reverses.</summary>
    Returned,

    /// <summary>The owner waived a shortfall.</summary>
    Waived,
}

/// <summary>
/// One use, return or waiver on a work order, as its timeline and its parts list show it. It has no cost, average or value, so no reader
/// can pass one on to staff (ADR 0027, F5 and R11). Owners read costs in Inventory's own history.
/// </summary>
public sealed record WorkOrderPartMovement(
    Guid Id,
    PartMovementKind Kind,
    Guid PartId,
    string Sku,
    string Name,
    int Quantity,
    Guid EstimateId,
    Guid? EstimateLineId,
    Guid? ConsumptionId,
    string? Reason,
    Guid ActorUserId,
    DateTimeOffset OccurredAt);

/// <summary>Reads what happened to parts on a work order, for the modules that show it.</summary>
public interface IWorkOrderParts
{
    /// <summary>The work order's uses, returns and waivers, oldest first.</summary>
    Task<IReadOnlyList<WorkOrderPartMovement>> ReadMovementsAsync(Guid workOrderId, CancellationToken cancellationToken);

    /// <summary>The shop's parts by ID, archived ones included. Reads without a lock, for display.</summary>
    Task<IReadOnlyDictionary<Guid, PartInfo>> ReadPartsAsync(IReadOnlyCollection<Guid> partIds, CancellationToken cancellationToken);
}

/// <summary>
/// What a work order needs of a part, as Estimates records it, for the reconciliation with the ledger (ADR 0027, R9 and F10).
/// </summary>
/// <param name="WorkOrderId">The work order.</param>
/// <param name="PartId">The part.</param>
/// <param name="EstimateId">The estimate the record is for, or was last for.</param>
/// <param name="Open">Whether that estimate's approval still holds the part.</param>
/// <param name="Approved">The approved quantity.</param>
/// <param name="Listed">The quantity that the estimate's own lines list for the part.</param>
/// <param name="Reserved">The quantity reserved.</param>
/// <param name="Consumed">The quantity used, less what came back.</param>
/// <param name="Waived">The quantity the owner waived.</param>
public sealed record PartDemandRecord(
    Guid WorkOrderId, Guid PartId, Guid EstimateId, bool Open, int Approved, int Listed, int Reserved, int Consumed, int Waived);

/// <summary>Lets the reconciliation read what work orders need. Estimates implements it; Inventory never reads its tables.</summary>
public interface IPartDemands
{
    Task<IReadOnlyList<PartDemandRecord>> ReadAllAsync(CancellationToken cancellationToken);
}

/// <summary>The job kind that fills a part's shortfalls. Inventory enqueues it; Estimates handles it.</summary>
public static class StockFill
{
    public const string Kind = "inventory.fill-part";
}

/// <summary>
/// The one order in which every transaction locks parts: PostgreSQL's byte order for uuid values. Two transactions that lock the same
/// parts in it cannot wait for each other in a cycle (ADR 0027, R7).
/// </summary>
public static class PartOrder
{
    public static IEnumerable<Guid> Sort(IEnumerable<Guid> partIds) =>
        partIds.Distinct().OrderBy(id => id.ToString("D"), StringComparer.Ordinal);
}
