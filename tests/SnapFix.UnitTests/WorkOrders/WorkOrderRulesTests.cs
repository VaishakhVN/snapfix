using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.UnitTests.WorkOrders;

/// <summary>The permitted transitions and the rules around assignment and notes (ADR 0025, decisions 1, 5 and 6).</summary>
public sealed class WorkOrderRulesTests
{
    [Theory]
    [InlineData(WorkOrderStatus.Intake, WorkOrderStatus.Diagnosing)]
    [InlineData(WorkOrderStatus.Diagnosing, WorkOrderStatus.InRepair)]
    [InlineData(WorkOrderStatus.Diagnosing, WorkOrderStatus.ReadyForCollection)]
    [InlineData(WorkOrderStatus.InRepair, WorkOrderStatus.ReadyForCollection)]
    [InlineData(WorkOrderStatus.ReadyForCollection, WorkOrderStatus.InRepair)]
    [InlineData(WorkOrderStatus.Intake, WorkOrderStatus.ReadyForCollection)]
    [InlineData(WorkOrderStatus.ReadyForCollection, WorkOrderStatus.Collected)]
    [InlineData(WorkOrderStatus.Collected, WorkOrderStatus.Closed)]
    public void The_permitted_transitions_are_in_the_table(WorkOrderStatus from, WorkOrderStatus to) =>
        Assert.NotNull(WorkOrderRules.Find(from, to));

    [Theory]
    [InlineData(WorkOrderStatus.Intake, WorkOrderStatus.Intake)]
    [InlineData(WorkOrderStatus.Intake, WorkOrderStatus.InRepair)]
    [InlineData(WorkOrderStatus.Intake, WorkOrderStatus.Collected)]
    [InlineData(WorkOrderStatus.Intake, WorkOrderStatus.Closed)]
    [InlineData(WorkOrderStatus.Diagnosing, WorkOrderStatus.Collected)]
    [InlineData(WorkOrderStatus.Diagnosing, WorkOrderStatus.Closed)]
    [InlineData(WorkOrderStatus.InRepair, WorkOrderStatus.Diagnosing)]
    [InlineData(WorkOrderStatus.InRepair, WorkOrderStatus.Collected)]
    [InlineData(WorkOrderStatus.ReadyForCollection, WorkOrderStatus.Diagnosing)]
    [InlineData(WorkOrderStatus.ReadyForCollection, WorkOrderStatus.Closed)]
    [InlineData(WorkOrderStatus.Collected, WorkOrderStatus.ReadyForCollection)]
    [InlineData(WorkOrderStatus.Collected, WorkOrderStatus.Intake)]
    [InlineData(WorkOrderStatus.Closed, WorkOrderStatus.Collected)]
    [InlineData(WorkOrderStatus.Closed, WorkOrderStatus.Intake)]
    public void Everything_else_is_refused(WorkOrderStatus from, WorkOrderStatus to) =>
        Assert.Null(WorkOrderRules.Find(from, to));

    [Fact]
    public void Only_the_collection_takes_a_collectors_name() =>
        Assert.All(WorkOrderRules.Transitions, rule => Assert.Equal(rule.To == WorkOrderStatus.Collected, rule.NeedsCollectorName));

    [Fact]
    public void Only_a_transition_into_ready_for_collection_asks_for_an_outcome() =>
        Assert.All(WorkOrderRules.Transitions, rule => Assert.Equal(rule.To == WorkOrderStatus.ReadyForCollection, rule.NeedsOutcome));

    [Theory]
    [InlineData(WorkOrderStatus.Intake, true)]
    [InlineData(WorkOrderStatus.Diagnosing, true)]
    [InlineData(WorkOrderStatus.InRepair, true)]
    [InlineData(WorkOrderStatus.ReadyForCollection, true)]
    [InlineData(WorkOrderStatus.Collected, false)]
    [InlineData(WorkOrderStatus.Closed, false)]
    public void Assignment_stays_open_until_the_device_is_collected(WorkOrderStatus status, bool open) =>
        Assert.Equal(open, WorkOrderRules.AcceptsAssignment(status));

    [Theory]
    [InlineData(WorkOrderStatus.Diagnosing, NoteKind.Diagnosis, true)]
    [InlineData(WorkOrderStatus.InRepair, NoteKind.Diagnosis, false)]
    [InlineData(WorkOrderStatus.InRepair, NoteKind.Repair, true)]
    [InlineData(WorkOrderStatus.Diagnosing, NoteKind.Repair, false)]
    [InlineData(WorkOrderStatus.Intake, NoteKind.General, true)]
    [InlineData(WorkOrderStatus.Collected, NoteKind.General, true)]
    [InlineData(WorkOrderStatus.Closed, NoteKind.General, false)]
    public void A_note_kind_belongs_to_its_status(WorkOrderStatus status, NoteKind kind, bool accepted) =>
        Assert.Equal(accepted, WorkOrderRules.AcceptsNote(status, kind));

    [Fact]
    public void Diagnosis_and_repair_notes_are_the_technicians_and_general_notes_are_the_desks()
    {
        Assert.Equal(TransitionActor.Technician, WorkOrderRules.ActorForNote(NoteKind.Diagnosis));
        Assert.Equal(TransitionActor.Technician, WorkOrderRules.ActorForNote(NoteKind.Repair));
        Assert.Equal(TransitionActor.Desk, WorkOrderRules.ActorForNote(NoteKind.General));
    }
}
