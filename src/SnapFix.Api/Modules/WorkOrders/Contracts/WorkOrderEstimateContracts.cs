namespace SnapFix.Api.Modules.WorkOrders.Contracts;

/// <summary>A work order as the Estimates module needs it, read under the work order's row lock (ADR 0025, lock order).</summary>
/// <param name="Id">The work order.</param>
/// <param name="Version">The version a caller must name to change it.</param>
/// <param name="AcceptsEstimateChanges">Whether drafting, editing, discarding, confirming and withdrawing are allowed now (Diagnosing or InRepair).</param>
/// <param name="TechnicianUserId">The assignee, or none.</param>
public sealed record LockedWorkOrder(Guid Id, long Version, bool AcceptsEstimateChanges, Guid? TechnicianUserId);

/// <summary>The kinds of estimate change that appear on a work order's timeline (ADR 0026, section 15).</summary>
public enum EstimateTimelineKind
{
    /// <summary>A draft was created.</summary>
    Drafted,

    /// <summary>A draft was edited.</summary>
    Changed,

    /// <summary>A draft was discarded.</summary>
    Discarded,

    /// <summary>An estimate was confirmed. It names the number it superseded, if any.</summary>
    Confirmed,

    /// <summary>A confirmed estimate was withdrawn.</summary>
    Withdrawn,

    /// <summary>The customer approved the estimate at the counter. It names the number it superseded, if any.</summary>
    Approved,

    /// <summary>The customer declined the estimate at the counter.</summary>
    Declined,

    /// <summary>An approval session was started for a counter device.</summary>
    ApprovalSent,

    /// <summary>An approval session was closed without a decision, by the device or by staff. It names why (<see cref="ApprovalClosedReason"/>).</summary>
    ApprovalClosed,
}

/// <summary>Why an approval session was closed without a decision. The same vocabulary as the session's closed reason (ADR 0026, section 15).</summary>
public enum ApprovalClosedReason
{
    /// <summary>The counter device closed its session.</summary>
    Closed,

    /// <summary>Staff cancelled the session.</summary>
    Cancelled,
}

/// <summary>
/// One estimate change for the timeline. It carries the estimate's number and version, and for a confirmed estimate its currency
/// and price limit. A device's change carries the device account. An approval closed without a decision carries its reason.
/// It never carries line text, a name or a note (ADR 0026, section 15).
/// </summary>
public sealed record EstimateTimelineEntry(
    EstimateTimelineKind Kind,
    int EstimateNumber,
    long EstimateVersion,
    string? Currency,
    decimal? PayableMax,
    int? SupersededNumber,
    Guid? CounterDeviceUserId = null,
    ApprovalClosedReason? ClosedReason = null);

/// <summary>
/// What the Estimates module asks of a work order: its lock, and the timeline. The work order's rules stay with WorkOrders, so
/// it locks and records through this interface.
/// </summary>
public interface IWorkOrderTimeline
{
    /// <summary>
    /// Takes the work order's row lock (FOR UPDATE) and reads it as it now stands. Null when the tenant has no such work order.
    /// Every M9 write takes this lock first, then the estimate rows (ADR 0026, lock order).
    /// </summary>
    Task<LockedWorkOrder?> LockAsync(Guid workOrderId, CancellationToken cancellationToken);

    /// <summary>Whether the tenant has the work order. Reads without a lock.</summary>
    Task<bool> ExistsAsync(Guid workOrderId, CancellationToken cancellationToken);

    /// <summary>
    /// Adds one estimate entry to the timeline and advances the work order's version by one. The caller holds the lock and saves.
    /// </summary>
    Task RecordEstimateAsync(Guid workOrderId, EstimateTimelineEntry entry, Guid actorUserId, CancellationToken cancellationToken);
}

/// <summary>Why a work order's approved estimate ends (ADR 0026, section 12).</summary>
public enum AuthorityEnd
{
    /// <summary>The work order was returned not repaired, so the approved estimate is withdrawn.</summary>
    ReturnedUnrepaired,

    /// <summary>The work order closed, so the approved estimate is completed.</summary>
    Completed,
}

/// <summary>
/// The approved estimate that a status change ended. The work order's event names it with these fields; it carries no line text
/// and no customer data (ADR 0026, section 15).
/// </summary>
public sealed record EndedEstimate(int Number, long Version, string Currency, decimal PayableMax);

/// <summary>
/// Which work orders have an open estimate: a Confirmed one, which the customer has been given and has not decided (ADR 0026,
/// section 6). The work order list filters on it, so the list stays one query; Estimates implements it.
/// </summary>
public interface IOpenEstimates
{
    /// <summary>The shop's work orders that have a Confirmed estimate.</summary>
    Task<IReadOnlyList<Guid>> ReadWorkOrderIdsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The gates WorkOrders declares for its own status changes (ADR 0026, section 12). Estimates implements them; WorkOrders never
/// refers to Estimates' internals and never writes an estimate table.
/// </summary>
public interface IRepairAuthority
{
    /// <summary>
    /// Whether the work order has a Draft or a Confirmed estimate. Entering ReadyForCollection, with either outcome, is refused
    /// with estimate-open while this is true. Staff discard or withdraw the estimate first.
    /// </summary>
    Task<bool> HasOpenEstimateAsync(Guid workOrderId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the work order has an approved estimate. Repair may start, and a repaired return may be made, only while this is true.
    /// </summary>
    Task<bool> HasAuthorityAsync(Guid workOrderId, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the work order's approved estimate, if it has one, in the caller's transaction: it becomes Withdrawn for an unrepaired
    /// return, or Completed when the work order closes. Returns the estimate it ended, or null when there was none. The caller
    /// holds the work order's lock and records the event that names the estimate.
    /// </summary>
    Task<EndedEstimate?> EndAuthorityAsync(Guid workOrderId, AuthorityEnd reason, CancellationToken cancellationToken);
}
