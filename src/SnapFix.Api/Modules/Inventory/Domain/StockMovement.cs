using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Inventory.Domain;

/// <summary>What a stock movement did. PR 3 adds the reservation kinds.</summary>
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
}

/// <summary>
/// One change to a part's stock (ADR 0027, decision 3). Movements are append-only: a database trigger refuses any update, delete or
/// truncation. A movement holds no customer identity or message text. Costs are owner-only on every read; see the contracts.
/// </summary>
public sealed class StockMovement : ITenantOwned
{
    private StockMovement(
        Guid id, Guid tenantId, Guid partId, StockMovementKind kind, int quantity, decimal? unitCost, decimal valueDelta,
        decimal valueAfter, int onHandAfter, string? reason, Guid actorUserId, DateTimeOffset occurredAt)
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

    public Guid ActorUserId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public static StockMovement Receipt(StockBalance before, Guid partId, int quantity, decimal unitCost, Guid actor, DateTimeOffset now) =>
        Create(before, partId, StockMovementKind.Receipt, quantity, unitCost, reason: null, actor, now);

    public static StockMovement AdjustIn(StockBalance before, Guid partId, int quantity, decimal unitCost, string reason, Guid actor, DateTimeOffset now) =>
        Create(before, partId, StockMovementKind.AdjustIn, quantity, unitCost, reason, actor, now);

    public static StockMovement AdjustOut(StockBalance before, Guid partId, int quantity, string reason, Guid actor, DateTimeOffset now) =>
        Create(before, partId, StockMovementKind.AdjustOut, quantity, unitCost: null, reason, actor, now);

    public static StockMovement WriteOff(StockBalance before, Guid partId, int quantity, string reason, Guid actor, DateTimeOffset now) =>
        Create(before, partId, StockMovementKind.WriteOff, quantity, unitCost: null, reason, actor, now);

    /// <summary>
    /// Applies the change to the balance and records it. The balance must be locked by the caller, and the change must already have
    /// passed the stock rules (the database refuses anything that would break them).
    /// </summary>
    private static StockMovement Create(
        StockBalance balance, Guid partId, StockMovementKind kind, int quantity, decimal? unitCost, string? reason, Guid actor, DateTimeOffset now)
    {
        var before = balance.Value;
        decimal delta;
        if (kind is StockMovementKind.Receipt or StockMovementKind.AdjustIn)
        {
            balance.Receive(quantity, unitCost!.Value);
            delta = balance.Value - before;
        }
        else
        {
            balance.Remove(quantity);
            delta = balance.Value - before;
        }

        return new StockMovement(
            Guid.CreateVersion7(), balance.TenantId, partId, kind, quantity, unitCost, delta, balance.Value, balance.OnHand, reason,
            actor, now);
    }
}
