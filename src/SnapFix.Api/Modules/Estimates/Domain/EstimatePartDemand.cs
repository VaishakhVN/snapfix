using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>
/// What an approved estimate needs of one part, and how much of it is reserved (ADR 0027, F1). One open row exists per work order and
/// part, for the approved estimate. A shortfall is what was approved but could not be reserved; it is filled when stock arrives.
/// A released row keeps its history and holds nothing.
/// </summary>
public sealed class EstimatePartDemand : ITenantOwned
{
    private EstimatePartDemand(
        Guid id, Guid tenantId, Guid estimateId, Guid workOrderId, Guid partId, int approvedTotal, int reservedTotal, DateTimeOffset approvedAt)
    {
        Id = id;
        TenantId = tenantId;
        EstimateId = estimateId;
        WorkOrderId = workOrderId;
        PartId = partId;
        ApprovedTotal = approvedTotal;
        ReservedTotal = reservedTotal;
        ApprovedAt = approvedAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid EstimateId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    public Guid PartId { get; private set; }

    /// <summary>The quantity the approved estimate lists for the part.</summary>
    public int ApprovedTotal { get; private set; }

    /// <summary>The quantity reserved for it now. Never more than <see cref="ApprovedTotal"/>.</summary>
    public int ReservedTotal { get; private set; }

    /// <summary>When the estimate was approved. Shortfalls are filled oldest approval first.</summary>
    public DateTimeOffset ApprovedAt { get; private set; }

    /// <summary>When the reservation was released. Null while the estimate's approval holds the part.</summary>
    public DateTimeOffset? ReleasedAt { get; private set; }

    public bool IsOpen => ReleasedAt is null;

    /// <summary>What was approved but is not reserved. Zero once released.</summary>
    public int Shortfall => IsOpen ? ApprovedTotal - ReservedTotal : 0;

    public static EstimatePartDemand Create(
        Guid tenantId, Guid estimateId, Guid workOrderId, Guid partId, int approvedTotal, int reservedTotal, DateTimeOffset approvedAt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(approvedTotal, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedTotal);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(reservedTotal, approvedTotal);
        return new EstimatePartDemand(
            Guid.CreateVersion7(), tenantId, estimateId, workOrderId, partId, approvedTotal, reservedTotal, approvedAt);
    }

    /// <summary>Records units reserved against the shortfall.</summary>
    public void Reserve(int quantity)
    {
        if (!IsOpen || quantity < 1 || quantity > Shortfall)
        {
            throw new InvalidOperationException("Only an open shortfall can be reserved.");
        }

        ReservedTotal += quantity;
    }

    /// <summary>Gives every reserved unit back and closes the row. The caller releases the stock.</summary>
    public int Release(DateTimeOffset at)
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("The demand is already released.");
        }

        var released = ReservedTotal;
        ReservedTotal = 0;
        ReleasedAt = at;
        return released;
    }
}
