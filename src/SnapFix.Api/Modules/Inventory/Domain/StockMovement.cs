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

    /// <summary>Reserved stock used on a work order: on hand and reserved both fall, at the average cost (ADR 0027, decision 6).</summary>
    Consume,

    /// <summary>Used stock that came back: on hand rises, at the cost of the consumption it names (ADR 0027, R10 and F14).</summary>
    Return,

    /// <summary>
    /// A shortfall the owner waived (ADR 0027, D16). It is the record of a decision: it changes no stock, no reservation and no value.
    /// </summary>
    Waive,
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
        Guid? workOrderId, Guid? estimateId, Guid? estimateLineId, Guid? consumptionId)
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
        EstimateLineId = estimateLineId;
        ConsumptionId = consumptionId;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid PartId { get; private set; }

    public StockMovementKind Kind { get; private set; }

    /// <summary>Always positive. The kind gives the direction.</summary>
    public int Quantity { get; private set; }

    /// <summary>
    /// The unit cost entered for a receipt or an upward adjustment; for a consumption, the average cost it was made at; for a return,
    /// the unit cost of its consumption. Null for the others.
    /// </summary>
    public decimal? UnitCost { get; private set; }

    /// <summary>The signed change in the stock's value.</summary>
    public decimal ValueDelta { get; private set; }

    public decimal ValueAfter { get; private set; }

    public int OnHandAfter { get; private set; }

    public string? Reason { get; private set; }

    /// <summary>Who made the change. Null only for a reservation that a background job (a fill) made.</summary>
    public Guid? ActorUserId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>The work order the stock was reserved, released, used, returned or waived for. Null for every other kind.</summary>
    public Guid? WorkOrderId { get; private set; }

    /// <summary>The approved estimate it was for. Set with <see cref="WorkOrderId"/>.</summary>
    public Guid? EstimateId { get; private set; }

    /// <summary>The estimate line a consumption used, which a return repeats: what an invoice cites (ADR 0027, decision 15).</summary>
    public Guid? EstimateLineId { get; private set; }

    /// <summary>The consumption a return reverses (ADR 0027, F14). Null for every other kind.</summary>
    public Guid? ConsumptionId { get; private set; }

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
        Linked(balance, partId, StockMovementKind.Reserve, quantity, reason: null, workOrderId, estimateId, actor, now);

    /// <summary>A release the balance has already made (<see cref="StockBalance.Release"/>). It always has an actor.</summary>
    public static StockMovement Released(
        StockBalance balance, Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid actor, DateTimeOffset now) =>
        Linked(balance, partId, StockMovementKind.Release, quantity, reason: null, workOrderId, estimateId, actor, now);

    /// <summary>A waiver. The balance is only read, for the amounts every movement records: a waiver changes none of them.</summary>
    public static StockMovement Waived(
        StockBalance balance, Guid partId, int quantity, string reason, Guid workOrderId, Guid estimateId, Guid actor, DateTimeOffset now) =>
        Linked(balance, partId, StockMovementKind.Waive, quantity, reason, workOrderId, estimateId, actor, now);

    /// <summary>Uses reserved units on a work order, and records the average cost they left at.</summary>
    public static StockMovement Consumed(
        StockBalance balance, Guid partId, int quantity, Guid workOrderId, Guid estimateId, Guid estimateLineId, Guid actor, DateTimeOffset now)
    {
        var unitCost = balance.AverageCost;
        var removed = balance.Consume(quantity);
        return new StockMovement(
            Guid.CreateVersion7(), balance.TenantId, partId, StockMovementKind.Consume, quantity, unitCost, -removed, balance.Value,
            balance.OnHand, reason: null, actor, now, workOrderId, estimateId, estimateLineId, consumptionId: null);
    }

    /// <summary>
    /// Puts units of one consumption back, at the value they left with. Of what is still out, a part gives back its share and the
    /// rest gives back what is left, so a full return reverses the cost exactly (ADR 0027, R10).
    /// </summary>
    /// <param name="balance">The part's locked balance.</param>
    /// <param name="consumption">The consumption the units belong to.</param>
    /// <param name="outstanding">How many of its units are still out. The caller read it under the part's lock.</param>
    /// <param name="outstandingValue">The value those units left with, less what earlier returns gave back.</param>
    /// <param name="quantity">How many come back: 1 to <paramref name="outstanding"/>.</param>
    /// <param name="reason">Why, as the owner entered it.</param>
    /// <param name="actor">The owner.</param>
    /// <param name="now">When.</param>
    public static StockMovement Returned(
        StockBalance balance, StockMovement consumption, int outstanding, decimal outstandingValue, int quantity, string reason,
        Guid actor, DateTimeOffset now)
    {
        if (consumption.Kind != StockMovementKind.Consume)
        {
            throw new InvalidOperationException("Only a consumption can be returned.");
        }

        var value = StockValuation.ValueRemoved(outstanding, outstandingValue, quantity);
        balance.TakeBack(quantity, value);
        return new StockMovement(
            Guid.CreateVersion7(), balance.TenantId, consumption.PartId, StockMovementKind.Return, quantity, consumption.UnitCost, value,
            balance.Value, balance.OnHand, reason, actor, now, consumption.WorkOrderId, consumption.EstimateId,
            consumption.EstimateLineId, consumption.Id);
    }

    private static StockMovement Linked(
        StockBalance balance, Guid partId, StockMovementKind kind, int quantity, string? reason, Guid workOrderId, Guid estimateId,
        Guid? actor, DateTimeOffset now) =>
        new(
            Guid.CreateVersion7(), balance.TenantId, partId, kind, quantity, unitCost: null, valueDelta: 0m, balance.Value,
            balance.OnHand, reason, actor, now, workOrderId, estimateId, estimateLineId: null, consumptionId: null);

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
            balance.OnHand, reason, actor, now, workOrderId: null, estimateId: null, estimateLineId: null, consumptionId: null);
    }
}
