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
}

/// <summary>
/// One estimate change for the timeline. It carries the estimate's number and version, and for a confirmed estimate its currency
/// and price limit. It never carries line text, a name or a note (ADR 0026, section 15).
/// </summary>
public sealed record EstimateTimelineEntry(
    EstimateTimelineKind Kind,
    int EstimateNumber,
    long EstimateVersion,
    string? Currency,
    decimal? PayableMax,
    int? SupersededNumber);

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

/// <summary>
/// The gates WorkOrders declares for its own status changes (ADR 0026, section 12). Estimates implements them; WorkOrders never
/// refers to Estimates' internals and never writes an estimate table. PR 1 has only <see cref="HasOpenEstimateAsync"/>; PR 2 adds
/// HasAuthorityAsync and EndAuthorityAsync.
/// </summary>
public interface IRepairAuthority
{
    /// <summary>
    /// Whether the work order has a Draft or a Confirmed estimate. Entering ReadyForCollection, with either outcome, is refused
    /// with estimate-open while this is true. Staff discard or withdraw the estimate first.
    /// </summary>
    Task<bool> HasOpenEstimateAsync(Guid workOrderId, CancellationToken cancellationToken);
}
