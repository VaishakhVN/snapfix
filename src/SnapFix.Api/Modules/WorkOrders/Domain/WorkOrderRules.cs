namespace SnapFix.Api.Modules.WorkOrders.Domain;

/// <summary>
/// Who may request a transition. <c>Technician</c> means the assignee or an owner; <c>Desk</c> means any owner or staff
/// account (ADR 0025, decision 6).
/// </summary>
public enum TransitionActor
{
    Technician,
    Desk,
}

/// <summary>One permitted transition and what it requires (ADR 0025, decision 1).</summary>
/// <param name="From">The status the work order is in.</param>
/// <param name="To">The status it moves to.</param>
/// <param name="Actor">Who may request it.</param>
/// <param name="NeedsAssignee">An assignee must be set. The actor rule still applies.</param>
/// <param name="NeedsNote">A note of this kind must be written in the current phase.</param>
/// <param name="NeedsOutcome">An outcome must be given.</param>
/// <param name="Outcomes">The outcomes allowed here, when fewer than both.</param>
/// <param name="NeedsCollectorName">A collector's name must be given.</param>
public sealed record TransitionRule(
    WorkOrderStatus From,
    WorkOrderStatus To,
    TransitionActor Actor,
    bool NeedsAssignee = false,
    NoteKind? NeedsNote = null,
    bool NeedsOutcome = false,
    RepairOutcome[]? Outcomes = null,
    bool NeedsCollectorName = false);

/// <summary>The permitted transitions and the rules around assignment and notes (ADR 0025).</summary>
public static class WorkOrderRules
{
    private static readonly RepairOutcome[] AnyOutcome = [RepairOutcome.Repaired, RepairOutcome.NotRepaired];

    /// <summary>Every transition the system permits. Anything else is refused.</summary>
    public static readonly IReadOnlyList<TransitionRule> Transitions =
    [
        new(WorkOrderStatus.Intake, WorkOrderStatus.Diagnosing, TransitionActor.Technician, NeedsAssignee: true),
        new(WorkOrderStatus.Diagnosing, WorkOrderStatus.InRepair, TransitionActor.Technician, NeedsNote: NoteKind.Diagnosis),
        new(
            WorkOrderStatus.Diagnosing,
            WorkOrderStatus.ReadyForCollection,
            TransitionActor.Technician,
            NeedsNote: NoteKind.Diagnosis,
            NeedsOutcome: true,
            Outcomes: AnyOutcome),
        new(
            WorkOrderStatus.InRepair,
            WorkOrderStatus.ReadyForCollection,
            TransitionActor.Technician,
            NeedsNote: NoteKind.Repair,
            NeedsOutcome: true,
            Outcomes: AnyOutcome),

        // Reopening: the next repair records its own repair note before it is ready again.
        new(WorkOrderStatus.ReadyForCollection, WorkOrderStatus.InRepair, TransitionActor.Technician),

        // Returned without work (a mistaken or withdrawn check-in): the reason is a general note in this phase.
        new(
            WorkOrderStatus.Intake,
            WorkOrderStatus.ReadyForCollection,
            TransitionActor.Desk,
            NeedsNote: NoteKind.General,
            NeedsOutcome: true,
            Outcomes: [RepairOutcome.NotRepaired]),
        new(
            WorkOrderStatus.ReadyForCollection,
            WorkOrderStatus.Collected,
            TransitionActor.Desk,
            NeedsCollectorName: true),
        new(WorkOrderStatus.Collected, WorkOrderStatus.Closed, TransitionActor.Desk),
    ];

    /// <summary>The rule for a transition, or null when it is not permitted.</summary>
    public static TransitionRule? Find(WorkOrderStatus from, WorkOrderStatus to) =>
        Transitions.FirstOrDefault(rule => rule.From == from && rule.To == to);

    /// <summary>Assignment is open until the device is collected.</summary>
    public static bool AcceptsAssignment(WorkOrderStatus status) =>
        status is not (WorkOrderStatus.Collected or WorkOrderStatus.Closed);

    /// <summary>A note's kind must fit the status: diagnosis while diagnosing, repair while in repair, general until closed.</summary>
    public static bool AcceptsNote(WorkOrderStatus status, NoteKind kind) => kind switch
    {
        NoteKind.Diagnosis => status == WorkOrderStatus.Diagnosing,
        NoteKind.Repair => status == WorkOrderStatus.InRepair,
        NoteKind.General => status != WorkOrderStatus.Closed,
        _ => false,
    };

    /// <summary>Diagnosis and repair notes are the technician's; general notes are the desk's.</summary>
    public static TransitionActor ActorForNote(NoteKind kind) =>
        kind == NoteKind.General ? TransitionActor.Desk : TransitionActor.Technician;
}
