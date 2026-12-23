using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>
/// Why an approval session ended (ADR 0026, section 10). The list is the approval table's own: the intake sessions' reasons are
/// not reused.
/// </summary>
public enum ApprovalCloseReason
{
    /// <summary>An approve or decline was recorded.</summary>
    Decided,

    /// <summary>The device closed it without a decision.</summary>
    Closed,

    /// <summary>Staff cancelled it.</summary>
    Cancelled,

    /// <summary>A later start on the device, or for the same estimate, took its place.</summary>
    Replaced,

    /// <summary>The estimate was superseded or withdrawn while the session was open.</summary>
    EstimateEnded,
}

/// <summary>
/// One counter approval session: one confirmed estimate shown on one counter device (ADR 0026, section 10). Its expiry comes from
/// the stored times, and reading it never extends it.
/// </summary>
public sealed class CounterApprovalSession : ITenantOwned
{
    private CounterApprovalSession()
    {
    }

    public CounterApprovalSession(
        Guid id,
        Guid tenantId,
        Guid counterDeviceUserId,
        Guid workOrderId,
        Guid estimateId,
        Guid startedByUserId,
        DateTimeOffset startedAt,
        TimeSpan idleTimeout,
        TimeSpan absoluteTimeout)
    {
        Id = id;
        TenantId = tenantId;
        CounterDeviceUserId = counterDeviceUserId;
        WorkOrderId = workOrderId;
        EstimateId = estimateId;
        StartedByUserId = startedByUserId;
        StartedAt = startedAt;
        IdleExpiresAt = startedAt + idleTimeout;
        AbsoluteExpiresAt = startedAt + absoluteTimeout;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid CounterDeviceUserId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    public Guid EstimateId { get; private set; }

    /// <summary>The staff account that started the session.</summary>
    public Guid StartedByUserId { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset IdleExpiresAt { get; private set; }

    public DateTimeOffset AbsoluteExpiresAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public ApprovalCloseReason? ClosedReason { get; private set; }

    /// <summary>Open, and neither timeout has passed.</summary>
    public bool IsOpenAt(DateTimeOffset now) => ClosedAt is null && now < IdleExpiresAt && now < AbsoluteExpiresAt;

    public void Close(ApprovalCloseReason reason, DateTimeOffset at)
    {
        if (ClosedAt is not null)
        {
            throw new InvalidOperationException("The approval session is already closed.");
        }

        ClosedAt = at;
        ClosedReason = reason;
    }
}
