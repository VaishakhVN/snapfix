using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>
/// What a work order needs of one part, and how much of it is reserved, used or waived (ADR 0027, F1). There is one row per work order
/// and part for good: a revised estimate changes the row, so what was used under an earlier estimate still counts against the new one
/// (R5). A shortfall is what was approved but is none of the three; it is filled when stock arrives.
/// </summary>
/// <remarks>
/// Every change is made while the caller holds the work order's lock and then the part's lock. The database refuses a row whose
/// reserved, used and waived units add up to more than was approved.
/// </remarks>
public sealed class EstimatePartDemand : ITenantOwned
{
    private EstimatePartDemand(
        Guid id, Guid tenantId, Guid estimateId, Guid workOrderId, Guid partId, int approvedTotal, DateTimeOffset approvedAt)
    {
        Id = id;
        TenantId = tenantId;
        EstimateId = estimateId;
        WorkOrderId = workOrderId;
        PartId = partId;
        ApprovedTotal = approvedTotal;
        ApprovedAt = approvedAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>The approved estimate that needs the part, or the last one that did.</summary>
    public Guid EstimateId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    public Guid PartId { get; private set; }

    /// <summary>The quantity the approved estimate lists for the part, over all its lines.</summary>
    public int ApprovedTotal { get; private set; }

    /// <summary>The quantity reserved now and not yet used.</summary>
    public int ReservedTotal { get; private set; }

    /// <summary>The quantity used on the work order, under any of its estimates, less what was returned to stock.</summary>
    public int ConsumedTotal { get; private set; }

    /// <summary>The quantity the owner waived under the current approval (ADR 0027, D16). It is never used.</summary>
    public int WaivedTotal { get; private set; }

    /// <summary>When the current approval was given. Shortfalls are filled oldest approval first.</summary>
    public DateTimeOffset ApprovedAt { get; private set; }

    /// <summary>When the approval stopped holding the part. Null while it does.</summary>
    public DateTimeOffset? ReleasedAt { get; private set; }

    /// <summary>Counts the changes. A save that is not based on the last one is refused, so no change can be lost without its lock.</summary>
    public long Version { get; private set; } = 1;

    public bool IsOpen => ReleasedAt is null;

    /// <summary>What was approved but is not reserved, used or waived. Zero once released.</summary>
    public int Shortfall => IsOpen ? ApprovedTotal - ReservedTotal - ConsumedTotal - WaivedTotal : 0;

    /// <summary>The first approval that lists the part on this work order. Nothing is reserved yet.</summary>
    public static EstimatePartDemand Create(
        Guid tenantId, Guid estimateId, Guid workOrderId, Guid partId, int approvedTotal, DateTimeOffset approvedAt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(approvedTotal, 1);
        return new EstimatePartDemand(Guid.CreateVersion7(), tenantId, estimateId, workOrderId, partId, approvedTotal, approvedAt);
    }

    /// <summary>
    /// A later approval lists the part. The earlier one's reservation must have been released first, and its waiver ends with it. The
    /// new quantity covers what was already used (ADR 0027, R4).
    /// </summary>
    public void Revise(Guid estimateId, int approvedTotal, DateTimeOffset approvedAt)
    {
        if (IsOpen)
        {
            throw new InvalidOperationException("The earlier approval still holds the part.");
        }

        if (approvedTotal < 1 || approvedTotal < ConsumedTotal)
        {
            throw new InvalidOperationException("An approval covers what was already used.");
        }

        EstimateId = estimateId;
        ApprovedTotal = approvedTotal;
        ApprovedAt = approvedAt;
        ReleasedAt = null;
        Version++;
    }

    /// <summary>Records units reserved against the shortfall.</summary>
    public void Reserve(int quantity)
    {
        if (quantity < 1 || quantity > Shortfall)
        {
            throw new InvalidOperationException("Only an open shortfall can be reserved.");
        }

        ReservedTotal += quantity;
        Version++;
    }

    /// <summary>Records reserved units as used. Nothing but a reserved unit can be used.</summary>
    public void Consume(int quantity)
    {
        if (!IsOpen || quantity < 1 || quantity > ReservedTotal)
        {
            throw new InvalidOperationException("Only reserved units can be used.");
        }

        ReservedTotal -= quantity;
        ConsumedTotal += quantity;
        Version++;
    }

    /// <summary>
    /// Records used units that came back to stock. While the approval holds the part, the units are needed again and become a
    /// shortfall; after that they are simply no longer used (ADR 0027, R7).
    /// </summary>
    public void TakeBack(int quantity)
    {
        if (quantity < 1 || quantity > ConsumedTotal)
        {
            throw new InvalidOperationException("Only used units can come back.");
        }

        ConsumedTotal -= quantity;
        Version++;
    }

    /// <summary>Takes units of the shortfall out of what the repair needs, by the owner's decision (ADR 0027, D16).</summary>
    public void Waive(int quantity)
    {
        if (quantity < 1 || quantity > Shortfall)
        {
            throw new InvalidOperationException("Only an open shortfall can be waived.");
        }

        WaivedTotal += quantity;
        Version++;
    }

    /// <summary>
    /// The approval no longer holds the part: its reservation and its waiver end, and what was used stays used. Returns the units the
    /// caller gives back to stock.
    /// </summary>
    public int Release(DateTimeOffset at)
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("The demand is already released.");
        }

        var released = ReservedTotal;
        ReservedTotal = 0;
        WaivedTotal = 0;
        ReleasedAt = at;
        Version++;
        return released;
    }
}

/// <summary>An approved line of one part: its quantity, and how much of it was used under this same estimate.</summary>
public sealed record PartLineUse(Guid LineId, int Quantity, int Used)
{
    public int Free => Quantity - Used;
}

/// <summary>
/// Which lines of the approved estimate a use belongs to (ADR 0027, decision 15). The limit is per work order and part, not per line
/// (R5); the lines only say what an invoice cites, so a part listed on two lines fills them in order.
/// </summary>
public static class PartLines
{
    /// <summary>
    /// Spreads <paramref name="quantity"/> newly used units over the lines, in their order. Units used under an earlier estimate have
    /// no line on this one, so they take the first free units, and the new units take the next.
    /// </summary>
    /// <param name="lines">The approved estimate's lines for the part, in position order.</param>
    /// <param name="usedEarlier">Units used under earlier estimates of the work order, less what came back.</param>
    /// <param name="quantity">The units used now. The caller has checked them against what is approved.</param>
    public static IReadOnlyList<(Guid LineId, int Quantity)> Attribute(
        IReadOnlyList<PartLineUse> lines, int usedEarlier, int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quantity, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(usedEarlier);
        var taken = usedEarlier;
        var left = quantity;
        var uses = new List<(Guid, int)>();
        foreach (var line in lines)
        {
            var free = line.Free;
            var carried = Math.Min(free, taken);
            taken -= carried;
            var now = Math.Min(free - carried, left);
            if (now > 0)
            {
                uses.Add((line.LineId, now));
                left -= now;
            }
        }

        return left == 0 ? uses : throw new InvalidOperationException("More units were used than the lines list.");
    }
}
