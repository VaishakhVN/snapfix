using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.WorkOrders.Domain;

/// <summary>Where a work order is in its repair (ADR 0025). Transitions are listed in <see cref="WorkOrderRules"/>.</summary>
public enum WorkOrderStatus
{
    Intake,
    Diagnosing,
    InRepair,
    ReadyForCollection,
    Collected,
    Closed,
}

/// <summary>What became of the device, set when the work is ready for collection (ADR 0025).</summary>
public enum RepairOutcome
{
    Repaired,
    NotRepaired,
}

/// <summary>
/// The shop's work for one device (ADR 0024, ADR 0025). It links what staff reviewed and copies none of the customer's text:
/// its intake is read as it counted at <see cref="ReviewedThroughSequence"/>. Every change adds one to
/// <see cref="Version"/>, writes one event and, for a note, one note; the command holds the row lock while it does so.
/// </summary>
public sealed class WorkOrder : ITenantOwned
{
    /// <summary>The longest name recorded for whoever collects the device.</summary>
    public const int MaxCollectorNameLength = 100;

    private WorkOrder()
    {
    }

    public WorkOrder(
        Guid id, Guid tenantId, Guid appointmentId, Guid conversationId, Guid customerId, long reviewedThroughSequence,
        Guid checkedInByUserId, DateTimeOffset checkedInAt)
    {
        if (checkedInByUserId == Guid.Empty)
        {
            throw new ArgumentException("Only a person can check in.", nameof(checkedInByUserId));
        }

        if (reviewedThroughSequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reviewedThroughSequence), "A review is 0 or a revision.");
        }

        Id = id;
        TenantId = tenantId;
        AppointmentId = appointmentId;
        ConversationId = conversationId;
        CustomerId = customerId;
        ReviewedThroughSequence = reviewedThroughSequence;
        Status = WorkOrderStatus.Intake;
        CheckedInByUserId = checkedInByUserId;
        CheckedInAt = checkedInAt;
        Version = 1;
        StatusVersion = 1;
        LastChangedAt = checkedInAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>Unique within the shop: one work order per appointment.</summary>
    public Guid AppointmentId { get; private set; }

    public Guid ConversationId { get; private set; }

    public Guid CustomerId { get; private set; }

    /// <summary>The highest intake revision staff reviewed; 0 if the intake was empty.</summary>
    public long ReviewedThroughSequence { get; private set; }

    public WorkOrderStatus Status { get; private set; }

    public Guid CheckedInByUserId { get; private set; }

    public DateTimeOffset CheckedInAt { get; private set; }

    /// <summary>How many changes the work order has had, starting at 1 for the check-in. Callers name the version they saw.</summary>
    public long Version { get; private set; }

    /// <summary>The version at which the current status was entered. Prerequisite notes must come after it (ADR 0025).</summary>
    public long StatusVersion { get; private set; }

    public DateTimeOffset LastChangedAt { get; private set; }

    /// <summary>The owner or staff account responsible for the repair, or none.</summary>
    public Guid? TechnicianUserId { get; private set; }

    /// <summary>Set when the work is ready for collection; cleared on reopen.</summary>
    public RepairOutcome? Outcome { get; private set; }

    /// <summary>Who collected the device. Personal data (ADR 0025).</summary>
    public string? CollectedByName { get; private set; }

    public DateTimeOffset? CollectedAt { get; private set; }

    /// <summary>Sets or clears the technician. The caller has checked the rules and the lock.</summary>
    public WorkOrderChange Assign(Guid? technicianUserId, Guid actorUserId, DateTimeOffset at)
    {
        var before = TechnicianUserId;
        TechnicianUserId = technicianUserId;
        var version = Advance(at);
        return new WorkOrderChange(WorkOrderEvent.Assigned(TenantId, Id, version, actorUserId, at, before, technicianUserId));
    }

    /// <summary>Adds a note. Its version is the one this change makes, so a later phase can tell it apart.</summary>
    public WorkOrderChange AddNote(NoteKind kind, string body, Guid actorUserId, DateTimeOffset at)
    {
        // The note is built first, so a refused body leaves the work order as it was.
        var version = Version + 1;
        var note = new WorkOrderNote(Guid.CreateVersion7(), TenantId, Id, version, kind, body, actorUserId, at);
        Advance(at);
        return new WorkOrderChange(WorkOrderEvent.NoteAdded(TenantId, Id, version, actorUserId, at, note.Id), note);
    }

    /// <summary>
    /// One staff change to one of the work order's estimates: it adds exactly one event and advances the version by one
    /// (ADR 0026, section 15). The estimate's rules are checked by the Estimates module before this is called.
    /// </summary>
    public WorkOrderChange RecordEstimateChange(
        WorkOrderEventKind kind, int number, long estimateVersion, string? currency, decimal? payableMax, int? supersededNumber,
        Guid actorUserId, DateTimeOffset at, Guid? counterDeviceUserId = null, ApprovalClosedReason? closedReason = null)
    {
        if (kind is WorkOrderEventKind.CheckedIn or WorkOrderEventKind.TechnicianAssigned
            or WorkOrderEventKind.NoteAdded or WorkOrderEventKind.StatusChanged || IsPartEvent(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Only an estimate event can be recorded this way.");
        }

        var version = Advance(at);
        return new WorkOrderChange(WorkOrderEvent.Estimate(
            TenantId, Id, version, kind, actorUserId, at, number, estimateVersion, currency, payableMax, supersededNumber,
            counterDeviceUserId, closedReason));
    }

    /// <summary>
    /// One change to the work order's parts: a use, a return or a waiver. It adds exactly one event, which names the stock movement,
    /// and advances the version by one (ADR 0027, D16). The Estimates module checks the rules first. A return may come after the work
    /// order closed, because the part itself has come back (R7), so this does not ask for a status.
    /// </summary>
    public WorkOrderChange RecordPartChange(WorkOrderEventKind kind, Guid movementId, Guid actorUserId, DateTimeOffset at)
    {
        if (!IsPartEvent(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Only a part event can be recorded this way.");
        }

        var version = Advance(at);
        return new WorkOrderChange(WorkOrderEvent.Parts(TenantId, Id, version, kind, actorUserId, at, movementId));
    }

    /// <summary>
    /// Moves the work order along a permitted transition. The caller checks the actor, the assignee, the notes and the
    /// allowed outcomes first (WorkOrderCommands). This refuses what the work order can judge alone: a transition the table
    /// does not list, a missing outcome for ready-for-collection, and a collector's name that is missing or too long.
    /// </summary>
    public WorkOrderChange MoveTo(
        WorkOrderStatus to, RepairOutcome? outcome, string? collectorName, Guid actorUserId, DateTimeOffset at,
        EndedEstimate? endedEstimate = null)
    {
        var rule = WorkOrderRules.Find(Status, to)
            ?? throw new InvalidOperationException($"The transition {Status} to {to} is not permitted.");

        // Everything is checked before anything changes, so a refused move leaves the work order as it was.
        if (to == WorkOrderStatus.ReadyForCollection && outcome is null)
        {
            throw new InvalidOperationException("Finished work needs an outcome.");
        }

        var name = collectorName?.Trim();
        if (to == WorkOrderStatus.Collected && (string.IsNullOrEmpty(name) || name.Length > MaxCollectorNameLength))
        {
            throw new InvalidOperationException($"Collection needs a name of 1 to {MaxCollectorNameLength} characters.");
        }

        var from = Status;
        Status = to;
        var version = Advance(at);
        StatusVersion = version;

        if (to == WorkOrderStatus.ReadyForCollection)
        {
            Outcome = outcome;
        }
        else if (rule.To == WorkOrderStatus.InRepair)
        {
            Outcome = null;
        }

        if (to == WorkOrderStatus.Collected)
        {
            CollectedByName = name;
            CollectedAt = at;
        }

        return new WorkOrderChange(
            WorkOrderEvent.StatusChanged(TenantId, Id, version, actorUserId, at, from, to, Outcome, endedEstimate));
    }

    private static bool IsPartEvent(WorkOrderEventKind kind) =>
        kind is WorkOrderEventKind.PartsUsed or WorkOrderEventKind.PartsReturned or WorkOrderEventKind.ShortfallWaived;

    private long Advance(DateTimeOffset at)
    {
        Version++;
        LastChangedAt = at;
        return Version;
    }
}

/// <summary>What one change did: its event, and the note it added, if it added one.</summary>
public sealed record WorkOrderChange(WorkOrderEvent Event, WorkOrderNote? Note = null);

/// <summary>A photo linked to a work order, in the order it was sent. The file is never named here (ADR 0022).</summary>
public sealed class WorkOrderPhoto : ITenantOwned
{
    private WorkOrderPhoto()
    {
    }

    public WorkOrderPhoto(Guid tenantId, Guid workOrderId, Guid photoId, int position, int width, int height)
    {
        TenantId = tenantId;
        WorkOrderId = workOrderId;
        PhotoId = photoId;
        Position = position;
        Width = width;
        Height = height;
    }

    public Guid TenantId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    public Guid PhotoId { get; private set; }

    /// <summary>From 0, in the order sent.</summary>
    public int Position { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }
}
