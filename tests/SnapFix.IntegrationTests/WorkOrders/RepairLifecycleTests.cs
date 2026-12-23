using System.Net;
using SnapFix.Api.Modules.WorkOrders.Domain;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.Estimates.ApprovalScenario;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>The repair lifecycle from check-in to closure: permitted transitions, prerequisites and the timeline (ADR 0025).</summary>
public sealed class RepairLifecycleTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task The_permitted_path_runs_from_check_in_to_closed_and_every_change_is_on_the_timeline()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var staffEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var staff = await shop.SignInAsync(staffEmail);
        await staff.RefreshAntiforgeryTokenAsync(Ct);

        var assigned = await ExpectChangedAsync(await AssignAsync(owner, work.Id, await AccountIdAsync(owner, staffEmail), work.Version));
        var diagnosing = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "Diagnosing", assigned.Version));
        await WrittenNoteAsync(staff, work.Id, "Diagnosis", "Charging port is loose.", diagnosing.Version);

        // The repair starts only under an approved estimate (ADR 0026, section 12).
        await SetTermsAsync(owner);
        await ApproveAsync(fixture, shop, owner, work.Id, await QuoteAsync(owner, work.Id));
        var inRepair = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "InRepair", (await DetailAsync(owner, work.Id)).Version));
        var repair = await WrittenNoteAsync(staff, work.Id, "Repair", "Replaced the port.", inRepair.Version);
        var ready = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "ReadyForCollection", repair.Version, "Repaired"));
        var collected = await ExpectChangedAsync(
            await TransitionAsync(owner, work.Id, "Collected", ready.Version, collectorName: "  Ana Example  "));
        var closed = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "Closed", collected.Version));

        Assert.Equal("Closed", closed.Status);
        Assert.Equal(14L, closed.Version);
        Assert.Equal("Repaired", closed.Outcome);

        // The quote and its approval are on the timeline too (ADR 0026, section 15), so the repair's events come later.
        var detail = await DetailAsync(owner, work.Id);
        Assert.Equal(
            [
                "CheckedIn", "TechnicianAssigned", "StatusChanged", "NoteAdded",
                "EstimateDrafted", "EstimateChanged", "EstimateConfirmed", "ApprovalSent", "EstimateApproved",
                "StatusChanged", "NoteAdded", "StatusChanged", "StatusChanged", "StatusChanged",
            ],
            detail.Events.Select(e => e.Kind));
        Assert.Equal(Enumerable.Range(1, 14).Select(v => (long)v), detail.Events.Select(e => e.Version));
        Assert.Equal(["Diagnosis", "Repair"], detail.Notes.Select(n => n.Kind));
        Assert.Equal([4L, 11L], detail.Notes.Select(n => n.Version));
        Assert.Equal("Ana Example", detail.CollectedBy);
        Assert.Equal(staffEmail, detail.Technician?.Email);
        Assert.NotNull(detail.CollectedAt);
    }

    [Fact]
    public async Task A_transition_the_table_does_not_permit_is_refused_and_writes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);

        foreach (var to in new[] { "InRepair", "Collected", "Closed", "Intake" })
        {
            var response = await TransitionAsync(owner, work.Id, to, work.Version, outcome: "Repaired", collectorName: "Ana");
            await ExpectRefusalAsync(response, HttpStatusCode.Conflict, Problems.TransitionNotAllowed);
        }

        var after = await ReadStateAsync(owner, work.Id);
        Assert.Equal("Intake", after.Status);
        Assert.Equal(work.Version, after.Version);
    }

    [Fact]
    public async Task Each_phase_needs_its_own_note_and_a_reopened_repair_needs_a_new_one()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var technician = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var staff = await shop.SignInAsync(technician);
        await staff.RefreshAntiforgeryTokenAsync(Ct);
        var assigned = await ExpectChangedAsync(await AssignAsync(owner, work.Id, await AccountIdAsync(owner, technician), work.Version));
        var diagnosing = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "Diagnosing", assigned.Version));

        var noDiagnosis = await TransitionAsync(staff, work.Id, "InRepair", diagnosing.Version);
        await ExpectRefusalAsync(noDiagnosis, HttpStatusCode.Conflict, Problems.PrerequisiteMissing, ("missing", "diagnosis-note"));

        await WrittenNoteAsync(staff, work.Id, "Diagnosis", "Battery swollen.", diagnosing.Version);

        // The repair starts only under an approved estimate (ADR 0026, section 12).
        await SetTermsAsync(owner);
        await ApproveAsync(fixture, shop, owner, work.Id, await QuoteAsync(owner, work.Id));
        var inRepair = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "InRepair", (await DetailAsync(owner, work.Id)).Version));

        var noRepair = await TransitionAsync(staff, work.Id, "ReadyForCollection", inRepair.Version, "Repaired");
        await ExpectRefusalAsync(noRepair, HttpStatusCode.Conflict, Problems.PrerequisiteMissing, ("missing", "repair-note"));

        var repair = await WrittenNoteAsync(staff, work.Id, "Repair", "Fitted a new battery.", inRepair.Version);
        var ready = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "ReadyForCollection", repair.Version, "Repaired"));

        var reopened = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "InRepair", ready.Version));
        Assert.Null(reopened.Outcome);

        // The repair note above belongs to the earlier phase, so the next repair needs one of its own.
        var withoutNewRepair = await TransitionAsync(staff, work.Id, "ReadyForCollection", reopened.Version, "NotRepaired");
        await ExpectRefusalAsync(withoutNewRepair, HttpStatusCode.Conflict, Problems.PrerequisiteMissing, ("missing", "repair-note"));
    }

    [Fact]
    public async Task A_device_returned_without_work_needs_a_reason_and_only_the_not_repaired_outcome()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);

        var noReason = await TransitionAsync(owner, work.Id, "ReadyForCollection", work.Version, "NotRepaired");
        await ExpectRefusalAsync(noReason, HttpStatusCode.Conflict, Problems.PrerequisiteMissing, ("missing", "general-note"));

        var reason = await WrittenNoteAsync(owner, work.Id, "General", "Customer withdrew at the counter.", work.Version);

        var wrongOutcome = await TransitionAsync(owner, work.Id, "ReadyForCollection", reason.Version, "Repaired");
        await ExpectInvalidAsync(wrongOutcome, "outcome");

        var returned = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "ReadyForCollection", reason.Version, "NotRepaired"));
        Assert.Equal("ReadyForCollection", returned.Status);
        Assert.Equal("NotRepaired", returned.Outcome);
    }

    [Fact]
    public async Task Collection_needs_a_valid_collector_and_only_the_transitions_that_take_an_outcome_take_one()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var technician = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var staff = await shop.SignInAsync(technician);
        await staff.RefreshAntiforgeryTokenAsync(Ct);
        var assigned = await ExpectChangedAsync(await AssignAsync(owner, work.Id, await AccountIdAsync(owner, technician), work.Version));
        var diagnosing = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "Diagnosing", assigned.Version));
        var diagnosis = await WrittenNoteAsync(staff, work.Id, "Diagnosis", "No fault found.", diagnosing.Version);

        // Finished work needs an outcome; the refusal names the field that is missing.
        var noOutcome = await TransitionAsync(staff, work.Id, "ReadyForCollection", diagnosis.Version);
        await ExpectInvalidAsync(noOutcome, "outcome");

        var ready = await ExpectChangedAsync(await TransitionAsync(staff, work.Id, "ReadyForCollection", diagnosis.Version, "NotRepaired"));

        // Collection takes a name and no outcome.
        var outcomeOnCollection = await TransitionAsync(owner, work.Id, "Collected", ready.Version, "Repaired", "Ana");
        await ExpectInvalidAsync(outcomeOnCollection, "outcome");

        foreach (var name in new[] { null, "   ", new string('x', WorkOrder.MaxCollectorNameLength + 1) })
        {
            var refused = await TransitionAsync(owner, work.Id, "Collected", ready.Version, collectorName: name);
            await ExpectInvalidAsync(refused, "collectorName");
        }

        var collected = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "Collected", ready.Version, collectorName: "Ana"));
        Assert.Equal("Collected", collected.Status);
    }

    [Fact]
    public async Task Closed_is_final_and_takes_no_assignment_no_note_and_no_transition()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var reason = await WrittenNoteAsync(owner, work.Id, "General", "Returned at the counter.", work.Version);
        var ready = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "ReadyForCollection", reason.Version, "NotRepaired"));
        var collected = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "Collected", ready.Version, collectorName: "Ana"));
        var closed = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "Closed", collected.Version));

        var assign = await AssignAsync(owner, work.Id, await AccountIdAsync(owner, shop.Account.OwnerEmail), closed.Version);
        await ExpectRefusalAsync(assign, HttpStatusCode.Conflict, Problems.WorkOrderFinished);

        var note = await NoteAsync(owner, work.Id, "General", "Too late.", closed.Version);
        await ExpectRefusalAsync(note, HttpStatusCode.Conflict, Problems.WorkOrderClosed);

        var again = await TransitionAsync(owner, work.Id, "Collected", closed.Version, collectorName: "Ana");
        await ExpectRefusalAsync(again, HttpStatusCode.Conflict, Problems.TransitionNotAllowed);
    }
}
