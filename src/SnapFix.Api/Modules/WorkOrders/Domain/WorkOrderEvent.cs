using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.WorkOrders.Domain;

public enum WorkOrderEventKind
{
    CheckedIn,
    TechnicianAssigned,
    NoteAdded,
    StatusChanged,
}

/// <summary>
/// One change to a work order, in order by version. Append-only (a database trigger refuses changes), and it holds no free
/// text: a note is referenced by its ID and its words stay in the note (ADR 0025, decision 8).
/// </summary>
public sealed class WorkOrderEvent : ITenantOwned
{
    private WorkOrderEvent()
    {
    }

    private WorkOrderEvent(
        Guid tenantId, Guid workOrderId, long version, WorkOrderEventKind kind, Guid actorUserId, DateTimeOffset occurredAt,
        WorkOrderStatus? fromStatus, WorkOrderStatus? toStatus, Guid? technicianBefore, Guid? technicianAfter,
        RepairOutcome? outcome, Guid? noteId)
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

    /// <summary>The check-in, which is version 1.</summary>
    public static WorkOrderEvent CheckedIn(Guid tenantId, Guid workOrderId, Guid actorUserId, DateTimeOffset occurredAt) =>
        new(
            tenantId, workOrderId, 1, WorkOrderEventKind.CheckedIn, actorUserId, occurredAt,
            null, WorkOrderStatus.Intake, null, null, null, null);

    public static WorkOrderEvent Assigned(
        Guid tenantId, Guid workOrderId, long version, Guid actorUserId, DateTimeOffset occurredAt,
        Guid? technicianBefore, Guid? technicianAfter) =>
        new(
            tenantId, workOrderId, version, WorkOrderEventKind.TechnicianAssigned, actorUserId, occurredAt,
            null, null, technicianBefore, technicianAfter, null, null);

    public static WorkOrderEvent NoteAdded(
        Guid tenantId, Guid workOrderId, long version, Guid actorUserId, DateTimeOffset occurredAt, Guid noteId) =>
        new(tenantId, workOrderId, version, WorkOrderEventKind.NoteAdded, actorUserId, occurredAt, null, null, null, null, null, noteId);

    public static WorkOrderEvent StatusChanged(
        Guid tenantId, Guid workOrderId, long version, Guid actorUserId, DateTimeOffset occurredAt,
        WorkOrderStatus from, WorkOrderStatus to, RepairOutcome? outcome) =>
        new(
            tenantId, workOrderId, version, WorkOrderEventKind.StatusChanged, actorUserId, occurredAt,
            from, to, null, null, outcome, null);
}
