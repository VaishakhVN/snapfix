using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>What a stock movement did.</summary>
public enum StockMovementKind
{
    /// <summary>Goods received: on hand rises, at a unit cost.</summary>
    Receipt,

    /// <summary>A count correction upward: on hand rises, at a unit cost the owner enters.</summary>
    AdjustIn,

    /// <summary>A count correction downward: on hand falls, with a reason.</summary>
    AdjustOut,

    /// <summary>Stock lost or discarded: on hand falls, with a reason.</summary>
    WriteOff,

    /// <summary>Stock set aside for an approved estimate: reserved rises, on hand does not change (ADR 0027, R1).</summary>
    Reserve,

    /// <summary>A reservation given back: reserved falls, on hand does not change.</summary>
    Release,
}

/// <summary>
/// One change to a part's stock (ADR 0027, decision 3). Movements are append-only: a database trigger refuses any update, delete or
/// truncation. A movement holds no customer identity or message text. Costs are owner-only on every read; see the contracts.
/// </summary>
public sealed class StockMovement : ITenantOwned
{
    private StockMovement(
        Guid id, Guid tenantId, Guid partId, StockMovementKind kind, int quantity, decimal? unitCost, decimal valueDelta,
        decimal valueAfter, int onHandAfter, string? reason, Guid? actorUserId, DateTimeOffset occurredAt,
        Guid? workOrderId, Guid? estimateId)
    {
        Id = id;
        TenantId = tenantId;
        PartId = partId;
        Kind = kind;
        Quantity = quantity;
        UnitCost = unitCost;
        ValueDelta = valueDelta;
        ValueAfter = valueAfter;
        OnHandAfter = onHandAfter;
        Reason = reason;
        ActorUserId = actorUserId;
        OccurredAt = occurredAt;
        WorkOrderId = workOrderId;
        EstimateId = estimateId;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid PartId { get; private set; }

    public StockMovementKind Kind { get; private set; }

    /// <summary>Always positive. The kind gives the direction.</summary>
    public int Quantity { get; private set; }

    /// <summary>The unit cost entered for a receipt or an upward adjustment. Null for the others.</summary>
    public decimal? UnitCost { get; private set; }

    /// <summary>The signed change in the stock's value.</summary>
    public decimal ValueDelta { get; private set; }

    public decimal ValueAfter { get; private set; }

    public int OnHandAfter { get; private set; }

    public string? Reason { get; private set; }

    /// <summary>Who made the change. Null for a change made by a background job (a fill).</summary>
    public Guid? ActorUserId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>The work order a reservation or release is for. Null for every other kind.</summary>
    public Guid? WorkOrderId { get; private set; }

    /// <summary>The estimate a reservation or release is for. Null for every other kind.</summary>
    public Guid? EstimateId { get; private set; }

    public static StockMovement Receipt(StockBalance before, Guid partId, int quantity, decimal unitCost, Guid actor, DateTimeOffset now) =>
        Create(before, partId, StockMovementKind.Receipt, quantity, unitCost, reason: null, actor, now);

    public static StockMovement AdjustIn(StockBalance before, Guid partId, int quantity, decimal unitCost, string reason, Guid actor, DateTimeOffset now) =>
        Create(before, partId, StockMovementKind.AdjustIn, quantity, unitCost, reason, actor, now);

    public static StockMovement AdjustOut(StockBalance before, Guid partId, int quantity, string reason, Guid actor, DateTimeOffset now) =>
        Create(before, partId, StockMovementKind.AdjustOut, quantity, unitCost: null, reason, actor, now);

    public static StockMovement WriteOff(StockBalance before, Guid partId, int quantity, string reason, Guid actor, DateTimeOffset now) =>
        Create(before, partId, StockMovementKind.WriteOff, quantity, unitCost: null, reason, actor, now);

    /// <summary>A reservation the balance has already made (<see cref="StockBalance.Reserve"/>). The quantity is the amount reserved.</summary>
    public static StockMovement Reserved(
        StockBalance balance, Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid? actor, DateTimeOffset now) =>
        Linked(balance, partId, StockMovementKind.Reserve, quantity, workOrderId, estimateId, actor, now);

    /// <summary>A release the balance has already made (<see cref="StockBalance.Release"/>).</summary>
    public static StockMovement Released(
        StockBalance balance, Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid? actor, DateTimeOffset now) =>
        Linked(balance, partId, StockMovementKind.Release, quantity, workOrderId, estimateId, actor, now);

    private static StockMovement Linked(
        StockBalance balance, Guid partId, StockMovementKind kind, int quantity, Guid workOrderId, Guid estimateId, Guid? actor, DateTimeOffset now) =>
        new(
            Guid.CreateVersion7(), balance.TenantId, partId, kind, quantity, unitCost: null, valueDelta: 0m, balance.Value,
            balance.OnHand, reason: null, actor, now, workOrderId, estimateId);

    /// <summary>
    /// Applies the change to the balance and records it. The balance must be locked by the caller, and the change must already have
    /// passed the stock rules (the database refuses anything that would break them).
    /// </summary>
    private static StockMovement Create(
        StockBalance balance, Guid partId, StockMovementKind kind, int quantity, decimal? unitCost, string? reason, Guid? actor, DateTimeOffset now)
    {
        var before = balance.Value;
        if (kind is StockMovementKind.Receipt or StockMovementKind.AdjustIn)
        {
            balance.Receive(quantity, unitCost!.Value);
        }
        else
        {
            balance.Remove(quantity);
        }

        return new StockMovement(
            Guid.CreateVersion7(), balance.TenantId, partId, kind, quantity, unitCost, balance.Value - before, balance.Value,
            balance.OnHand, reason, actor, now, workOrderId: null, estimateId: null);
    }
}
