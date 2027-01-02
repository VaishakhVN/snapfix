using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.WorkOrders.Domain;

public enum WorkOrderEventKind
{
    CheckedIn,
    TechnicianAssigned,
    NoteAdded,
    StatusChanged,
    EstimateDrafted,

    /// <summary>A draft was edited. Each edit writes one event, which carries the estimate's number and version, never its text.</summary>
    EstimateChanged,

    /// <summary>A draft was discarded. The event names the draft's number and version.</summary>
    EstimateDiscarded,
    EstimateConfirmed,
    EstimateApproved,
    EstimateDeclined,
    EstimateWithdrawn,
    ApprovalSent,

    /// <summary>A session closed without a decision, by the device or by staff.</summary>
    ApprovalClosed,

    /// <summary>Parts were used on the repair (ADR 0027, decision 6).</summary>
    PartsUsed,

    /// <summary>The owner put used parts back into stock (ADR 0027, decision 7).</summary>
    PartsReturned,

    /// <summary>The owner waived a shortfall, so the repair does not wait for it (ADR 0027, D16).</summary>
    ShortfallWaived,
}

/// <summary>
/// One change to a work order, in order by version. Append-only (a database trigger refuses changes), and it holds no free
/// text: a note is referenced by its ID and its words stay in the note (ADR 0025, decision 8). An estimate event carries the
/// estimate's number and version, and for a confirmed estimate its currency, its price limit and any number it superseded; an
/// approval event also names the counter device's account (ADR 0026, section 15). It never carries line text. A part event names the
/// stock movement it wrote, which holds the part, the quantity and the owner's reason (ADR 0027, D16).
/// </summary>
public sealed class WorkOrderEvent : ITenantOwned
{
    private WorkOrderEvent()
    {
    }

    private WorkOrderEvent(
        Guid tenantId, Guid workOrderId, long version, WorkOrderEventKind kind, Guid actorUserId, DateTimeOffset occurredAt,
        WorkOrderStatus? fromStatus, WorkOrderStatus? toStatus, Guid? technicianBefore, Guid? technicianAfter,
        RepairOutcome? outcome, Guid? noteId, int? estimateNumber, long? estimateVersion, string? estimateCurrency,
        decimal? estimatePayableMax, int? estimateSupersededNumber, Guid? counterDeviceUserId, ApprovalClosedReason? closedReason = null,
        Guid? partMovementId = null)
    {
        TenantId = tenantId;
        WorkOrderId = workOrderId;
        Version = version;
        Kind = kind;
        ActorUserId = actorUserId;
        OccurredAt = occurredAt;
        FromStatus = fromStatus;
        ToStatus = toStatus;
        TechnicianBefore = technicianBefore;
        TechnicianAfter = technicianAfter;
        Outcome = outcome;
        NoteId = noteId;
        EstimateNumber = estimateNumber;
        EstimateVersion = estimateVersion;
        EstimateCurrency = estimateCurrency;
        EstimatePayableMax = estimatePayableMax;
        EstimateSupersededNumber = estimateSupersededNumber;
        CounterDeviceUserId = counterDeviceUserId;
        ClosedReason = closedReason;
        PartMovementId = partMovementId;
    }

    public Guid TenantId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    public long Version { get; private set; }

    public WorkOrderEventKind Kind { get; private set; }

    public Guid ActorUserId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public WorkOrderStatus? FromStatus { get; private set; }

    public WorkOrderStatus? ToStatus { get; private set; }

    public Guid? TechnicianBefore { get; private set; }

    public Guid? TechnicianAfter { get; private set; }

    public RepairOutcome? Outcome { get; private set; }

    public Guid? NoteId { get; private set; }

    /// <summary>The estimate's number within the work order, for an estimate event.</summary>
    public int? EstimateNumber { get; private set; }

    /// <summary>The estimate's version when the event was written, for an estimate event.</summary>
    public long? EstimateVersion { get; private set; }

    /// <summary>The shop's currency, for an event about a confirmed estimate.</summary>
    public string? EstimateCurrency { get; private set; }

    /// <summary>The estimate's price limit, for an event about a confirmed estimate.</summary>
    public decimal? EstimatePayableMax { get; private set; }

    /// <summary>The number of the estimate a confirmation replaced, if it replaced one.</summary>
    public int? EstimateSupersededNumber { get; private set; }

    /// <summary>The counter device's account, for an approval event (PR 2 writes these).</summary>
    public Guid? CounterDeviceUserId { get; private set; }

    /// <summary>Why the approval was closed without a decision, for an ApprovalClosed event.</summary>
    public ApprovalClosedReason? ClosedReason { get; private set; }

    /// <summary>The stock movement a part event wrote: the use, the return or the waiver.</summary>
    public Guid? PartMovementId { get; private set; }

    /// <summary>The check-in, which is version 1.</summary>
    public static WorkOrderEvent CheckedIn(Guid tenantId, Guid workOrderId, Guid actorUserId, DateTimeOffset occurredAt) =>
        new(
            tenantId, workOrderId, 1, WorkOrderEventKind.CheckedIn, actorUserId, occurredAt,
            null, WorkOrderStatus.Intake, null, null, null, null, null, null, null, null, null, null);

    public static WorkOrderEvent Assigned(
        Guid tenantId, Guid workOrderId, long version, Guid actorUserId, DateTimeOffset occurredAt,
        Guid? technicianBefore, Guid? technicianAfter) =>
        new(
            tenantId, workOrderId, version, WorkOrderEventKind.TechnicianAssigned, actorUserId, occurredAt,
            null, null, technicianBefore, technicianAfter, null, null, null, null, null, null, null, null);

    public static WorkOrderEvent NoteAdded(
        Guid tenantId, Guid workOrderId, long version, Guid actorUserId, DateTimeOffset occurredAt, Guid noteId) =>
        new(
            tenantId, workOrderId, version, WorkOrderEventKind.NoteAdded, actorUserId, occurredAt,
            null, null, null, null, null, noteId, null, null, null, null, null, null);

    /// <summary>
    /// A status change. A return without repair or a closing names the estimate it ended, with its number, version, currency and
    /// price limit (ADR 0026, section 15); it never names a device.
    /// </summary>
    public static WorkOrderEvent StatusChanged(
        Guid tenantId, Guid workOrderId, long version, Guid actorUserId, DateTimeOffset occurredAt,
        WorkOrderStatus from, WorkOrderStatus to, RepairOutcome? outcome, EndedEstimate? endedEstimate = null) =>
        new(
            tenantId, workOrderId, version, WorkOrderEventKind.StatusChanged, actorUserId, occurredAt,
            from, to, null, null, outcome, null,
            endedEstimate?.Number, endedEstimate?.Version, endedEstimate?.Currency, endedEstimate?.PayableMax, null, null);

    /// <summary>
    /// An estimate event. A draft event carries no currency or price limit, because a draft has no terms. A confirmed estimate's
    /// events carry them; a confirmation also names the number it superseded. The database checks that each kind carries
    /// exactly those fields.
    /// </summary>
    public static WorkOrderEvent Estimate(
        Guid tenantId, Guid workOrderId, long version, WorkOrderEventKind kind, Guid actorUserId, DateTimeOffset occurredAt,
        int number, long estimateVersion, string? currency, decimal? payableMax, int? supersededNumber, Guid? counterDeviceUserId,
        ApprovalClosedReason? closedReason = null)
    {
        if ((kind == WorkOrderEventKind.ApprovalClosed) != (closedReason is not null))
        {
            throw new ArgumentException("Only an approval closed without a decision names why it closed.", nameof(closedReason));
        }

        return new(
            tenantId, workOrderId, version, kind, actorUserId, occurredAt,
            null, null, null, null, null, null, number, estimateVersion, currency, payableMax, supersededNumber,
            counterDeviceUserId, closedReason);
    }

    /// <summary>A part event: it names the stock movement and nothing else (ADR 0027, D16).</summary>
    public static WorkOrderEvent Parts(
        Guid tenantId, Guid workOrderId, long version, WorkOrderEventKind kind, Guid actorUserId, DateTimeOffset occurredAt,
        Guid movementId) =>
        new(
            tenantId, workOrderId, version, kind, actorUserId, occurredAt,
            null, null, null, null, null, null, null, null, null, null, null, null, closedReason: null, movementId);
}
