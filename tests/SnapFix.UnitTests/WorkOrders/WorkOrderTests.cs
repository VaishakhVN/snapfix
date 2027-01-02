using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.UnitTests.WorkOrders;

/// <summary>The work order aggregate: versions, the status and its prerequisites, and that a refused change leaves nothing behind.</summary>
public sealed class WorkOrderTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    private static WorkOrder NewWorkOrder(long reviewed = 3) => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), reviewed, Guid.NewGuid(), At);

    [Fact]
    public void A_new_work_order_starts_at_intake_and_version_one()
    {
        var work = NewWorkOrder();

        Assert.Equal(WorkOrderStatus.Intake, work.Status);
        Assert.Equal(1L, work.Version);
        Assert.Equal(1L, work.StatusVersion);
        Assert.Equal(At, work.LastChangedAt);
        Assert.Equal(3L, work.ReviewedThroughSequence);
    }

    [Fact]
    public void A_work_order_needs_a_person_who_checked_it_in_and_a_valid_review()
    {
        Assert.Throws<ArgumentException>(() => new WorkOrder(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0, Guid.Empty, At));
        Assert.Throws<ArgumentOutOfRangeException>(() => NewWorkOrder(reviewed: -1));
    }

    [Fact]
    public void Each_change_adds_one_version_and_a_note_takes_the_version_it_makes()
    {
        var work = NewWorkOrder();
        var technician = Guid.NewGuid();

        work.Assign(technician, Guid.NewGuid(), At.AddMinutes(1));
        Assert.Equal(2L, work.Version);
        Assert.Equal(technician, work.TechnicianUserId);

        var note = work.AddNote(NoteKind.General, "  Customer called.  ", Guid.NewGuid(), At.AddMinutes(2)).Note!;
        Assert.Equal(3L, work.Version);
        Assert.Equal(3L, note.Version);
        Assert.Equal("Customer called.", note.Body);
        Assert.Equal(At.AddMinutes(2), work.LastChangedAt);
    }

    [Fact]
    public void A_refused_note_changes_nothing()
    {
        var work = NewWorkOrder();

        Assert.ThrowsAny<ArgumentException>(() =>
            work.AddNote(NoteKind.General, new string('x', WorkOrderNote.MaxBodyLength + 1), Guid.NewGuid(), At.AddMinutes(1)));
        Assert.ThrowsAny<ArgumentException>(() => work.AddNote(NoteKind.General, "   ", Guid.NewGuid(), At.AddMinutes(1)));

        Assert.Equal(1L, work.Version);
        Assert.Equal(At, work.LastChangedAt);
    }

    [Fact]
    public void A_move_the_table_does_not_permit_is_refused_and_changes_nothing()
    {
        var work = NewWorkOrder();

        Assert.Throws<InvalidOperationException>(() => work.MoveTo(WorkOrderStatus.InRepair, null, null, Guid.NewGuid(), At));

        Assert.Equal(WorkOrderStatus.Intake, work.Status);
        Assert.Equal(1L, work.Version);
    }

    [Fact]
    public void Finished_work_needs_an_outcome_and_a_collection_needs_a_name_before_anything_changes()
    {
        var work = NewWorkOrder();
        Assert.Throws<InvalidOperationException>(() => work.MoveTo(WorkOrderStatus.ReadyForCollection, null, null, Guid.NewGuid(), At));
        Assert.Equal(WorkOrderStatus.Intake, work.Status);
        Assert.Equal(1L, work.Version);

        work.MoveTo(WorkOrderStatus.ReadyForCollection, RepairOutcome.NotRepaired, null, Guid.NewGuid(), At.AddMinutes(1));
        Assert.Throws<InvalidOperationException>(() =>
            work.MoveTo(WorkOrderStatus.Collected, null, "   ", Guid.NewGuid(), At.AddMinutes(2)));
        Assert.Equal(WorkOrderStatus.ReadyForCollection, work.Status);
        Assert.Equal(2L, work.Version);
    }

    [Fact]
    public void Reopening_clears_the_outcome_and_collection_keeps_the_trimmed_name_and_the_time()
    {
        var work = NewWorkOrder();
        var actor = Guid.NewGuid();

        work.MoveTo(WorkOrderStatus.ReadyForCollection, RepairOutcome.Repaired, null, actor, At.AddMinutes(1));
        work.MoveTo(WorkOrderStatus.InRepair, null, null, actor, At.AddMinutes(2));
        Assert.Null(work.Outcome);
        Assert.Equal(3L, work.StatusVersion);

        work.MoveTo(WorkOrderStatus.ReadyForCollection, RepairOutcome.NotRepaired, null, actor, At.AddMinutes(3));
        work.MoveTo(WorkOrderStatus.Collected, null, "  Ana  ", actor, At.AddMinutes(4));

        Assert.Equal(WorkOrderStatus.Collected, work.Status);
        Assert.Equal(RepairOutcome.NotRepaired, work.Outcome);
        Assert.Equal("Ana", work.CollectedByName);
        Assert.Equal(At.AddMinutes(4), work.CollectedAt);
        Assert.Equal(5L, work.Version);
    }

    [Theory]
    [InlineData(WorkOrderEventKind.PartsUsed)]
    [InlineData(WorkOrderEventKind.PartsReturned)]
    [InlineData(WorkOrderEventKind.ShortfallWaived)]
    public void A_part_change_adds_one_version_and_one_event_that_names_its_movement(WorkOrderEventKind kind)
    {
        var work = NewWorkOrder();
        var (movement, actor) = (Guid.NewGuid(), Guid.NewGuid());

        var change = work.RecordPartChange(kind, movement, actor, At.AddMinutes(1));

        Assert.Equal((kind, 2L, movement, actor), (change.Event.Kind, change.Event.Version, change.Event.PartMovementId, change.Event.ActorUserId));
        Assert.Equal((2L, WorkOrderStatus.Intake), (work.Version, work.Status));
    }

    [Theory]
    [InlineData(WorkOrderEventKind.StatusChanged)]
    [InlineData(WorkOrderEventKind.NoteAdded)]
    [InlineData(WorkOrderEventKind.EstimateApproved)]
    public void Only_a_part_event_is_recorded_as_a_part_change(WorkOrderEventKind kind)
    {
        var work = NewWorkOrder();

        Assert.Throws<ArgumentOutOfRangeException>(() => work.RecordPartChange(kind, Guid.NewGuid(), Guid.NewGuid(), At));
        Assert.Throws<ArgumentOutOfRangeException>(() => work.RecordEstimateChange(
            WorkOrderEventKind.PartsUsed, 1, 1, null, null, null, Guid.NewGuid(), At, null, null));
        Assert.Equal(1L, work.Version);
    }
}
