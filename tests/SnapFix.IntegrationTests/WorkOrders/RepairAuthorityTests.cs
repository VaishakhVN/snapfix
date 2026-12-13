using System.Net;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.Estimates.ApprovalScenario;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>
/// Repair authority (ADR 0026, sections 12 and 18; AC12): the transitions that need an approved estimate, what each one ends,
/// and a re-quote that leaves the status alone. A refused transition writes nothing.
/// </summary>
public sealed class RepairAuthorityTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Starting_repair_without_an_approved_estimate_is_refused_and_writes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosed = await DiagnosedAsync(shop, owner, technician, technicianEmail);

        // Nothing has been quoted.
        var withoutEstimate = await TransitionAsync(technician, diagnosed.Id, "InRepair", diagnosed.Version);
        await ExpectRefusalAsync(withoutEstimate, HttpStatusCode.Conflict, ProblemTypes.EstimateApprovalRequired);

        // A confirmed estimate is not an approval.
        await QuoteAsync(owner, diagnosed.Id);
        var quoted = await DetailAsync(owner, diagnosed.Id);
        var withConfirmed = await TransitionAsync(technician, diagnosed.Id, "InRepair", quoted.Version);
        await ExpectRefusalAsync(withConfirmed, HttpStatusCode.Conflict, ProblemTypes.EstimateApprovalRequired);

        var after = await DetailAsync(owner, diagnosed.Id);
        Assert.Equal("Diagnosing", after.Status);
        Assert.Equal(quoted.Version, after.Version);
        Assert.Equal(quoted.Events.Count, after.Events.Count);
    }

    [Fact]
    public async Task Returning_as_repaired_without_an_approved_estimate_is_refused_and_writes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosed = await DiagnosedAsync(shop, owner, technician, technicianEmail);
        var before = await DetailAsync(owner, diagnosed.Id);

        var repaired = await TransitionAsync(technician, diagnosed.Id, "ReadyForCollection", before.Version, outcome: "Repaired");
        await ExpectRefusalAsync(repaired, HttpStatusCode.Conflict, ProblemTypes.EstimateApprovalRequired);

        var after = await DetailAsync(owner, diagnosed.Id);
        Assert.Equal("Diagnosing", after.Status);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Events.Count, after.Events.Count);
    }

    [Fact]
    public async Task Returning_unrepaired_needs_no_authority()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosed = await DiagnosedAsync(shop, owner, technician, technicianEmail);

        var returned = await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosed.Id, "ReadyForCollection", diagnosed.Version, outcome: "NotRepaired"));

        Assert.Equal("ReadyForCollection", returned.Status);
        Assert.Equal("NotRepaired", returned.Outcome);
    }

    [Fact]
    public async Task Returning_unrepaired_ends_the_approved_estimate_and_the_event_names_it()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosed = await DiagnosedAsync(shop, owner, technician, technicianEmail);
        var estimate = await QuoteAsync(owner, diagnosed.Id);
        await ApproveAsync(fixture, shop, owner, diagnosed.Id, estimate);

        var returned = await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosed.Id, "ReadyForCollection", (await DetailAsync(owner, diagnosed.Id)).Version, outcome: "NotRepaired"));

        Assert.Equal("NotRepaired", returned.Outcome);
        var ended = await EstimateAsync(owner, diagnosed.Id, estimate.Id);
        Assert.Equal("Withdrawn", ended.Status);
        Assert.Equal("ReturnedUnrepaired", ended.WithdrawnReason);
        Assert.Equal("1", await StatusChangesNamingEstimateAsync(fixture, shop, diagnosed.Id));
    }

    [Fact]
    public async Task Reopening_after_not_repaired_is_refused_because_the_authority_has_ended()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosed = await DiagnosedAsync(shop, owner, technician, technicianEmail);
        var estimate = await QuoteAsync(owner, diagnosed.Id);
        await ApproveAsync(fixture, shop, owner, diagnosed.Id, estimate);
        await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosed.Id, "ReadyForCollection", (await DetailAsync(owner, diagnosed.Id)).Version, outcome: "NotRepaired"));
        var returned = await ReadStateAsync(owner, diagnosed.Id);

        var reopen = await TransitionAsync(technician, diagnosed.Id, "InRepair", returned.Version);

        await ExpectRefusalAsync(reopen, HttpStatusCode.Conflict, ProblemTypes.EstimateApprovalRequired);
        var after = await ReadStateAsync(owner, diagnosed.Id);
        Assert.Equal("ReadyForCollection", after.Status);
        Assert.Equal("NotRepaired", after.Outcome);
        Assert.Equal(returned.Version, after.Version);
    }

    [Fact]
    public async Task Closing_completes_the_approved_estimate_and_the_event_names_it()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosed = await DiagnosedAsync(shop, owner, technician, technicianEmail);
        var estimate = await QuoteAsync(owner, diagnosed.Id);
        await ApproveAsync(fixture, shop, owner, diagnosed.Id, estimate);
        var inRepair = await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosed.Id, "InRepair", (await DetailAsync(owner, diagnosed.Id)).Version));
        var repair = await WrittenNoteAsync(technician, diagnosed.Id, "Repair", "Replaced the port.", inRepair.Version);
        var ready = await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosed.Id, "ReadyForCollection", repair.Version, outcome: "Repaired"));
        var collected = await ExpectChangedAsync(await TransitionAsync(owner, diagnosed.Id, "Collected", ready.Version, collectorName: "Ana"));
        var closed = await ExpectChangedAsync(await TransitionAsync(owner, diagnosed.Id, "Closed", collected.Version));

        Assert.Equal("Closed", closed.Status);
        Assert.Equal("Completed", (await EstimateAsync(owner, diagnosed.Id, estimate.Id)).Status);
        Assert.Equal("1", await StatusChangesNamingEstimateAsync(fixture, shop, diagnosed.Id));
    }

    [Fact]
    public async Task A_superseded_approval_authorises_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosed = await DiagnosedAsync(shop, owner, technician, technicianEmail);
        var first = await QuoteAsync(owner, diagnosed.Id);
        await ApproveAsync(fixture, shop, owner, diagnosed.Id, first);
        var second = await QuoteAsync(owner, diagnosed.Id);
        await ApproveAsync(fixture, shop, owner, diagnosed.Id, second);
        Assert.Equal("Superseded", await StatusAsync(owner, diagnosed.Id, first.Id));

        // The unrepaired return ends the second estimate's authority. The superseded first one authorises nothing, so repair cannot restart.
        var returned = await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosed.Id, "ReadyForCollection", (await DetailAsync(owner, diagnosed.Id)).Version, outcome: "NotRepaired"));

        Assert.Equal("NotRepaired", returned.Outcome);
        Assert.Equal("Withdrawn", await StatusAsync(owner, diagnosed.Id, second.Id));
        Assert.Equal("Superseded", await StatusAsync(owner, diagnosed.Id, first.Id));
        await ExpectRefusalAsync(
            await TransitionAsync(technician, diagnosed.Id, "InRepair", returned.Version),
            HttpStatusCode.Conflict,
            ProblemTypes.EstimateApprovalRequired);
    }

    [Fact]
    public async Task A_requote_during_the_repair_does_not_change_the_status()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosed = await DiagnosedAsync(shop, owner, technician, technicianEmail);
        var approved = await QuoteAsync(owner, diagnosed.Id);
        await ApproveAsync(fixture, shop, owner, diagnosed.Id, approved);
        await ExpectChangedAsync(
            await TransitionAsync(technician, diagnosed.Id, "InRepair", (await DetailAsync(owner, diagnosed.Id)).Version));

        await QuoteAsync(owner, diagnosed.Id);

        var after = await ReadStateAsync(owner, diagnosed.Id);
        Assert.Equal("InRepair", after.Status);
        Assert.Null(after.Outcome);
        Assert.Equal("Approved", await StatusAsync(owner, diagnosed.Id, approved.Id));
    }

    /// <summary>
    /// Checks a work order in, assigns the technician, records a diagnosis, and sets the shop's pricing terms. The work order is
    /// diagnosing afterwards, and an estimate can be quoted.
    /// </summary>
    private static async Task<WorkOrderState> DiagnosedAsync(
        BookingTests.BookingShop shop, ApiClient owner, ApiClient technician, string technicianEmail)
    {
        var diagnosing = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await WrittenNoteAsync(technician, diagnosing.Id, "Diagnosis", "Port is loose.", diagnosing.Version);
        await SetTermsAsync(owner);
        return await ReadStateAsync(owner, diagnosing.Id);
    }

    private static async Task<EstimateResponse> EstimateAsync(ApiClient owner, Guid work, Guid estimate) =>
        (await ExpectOkAsync<EstimateList>(await owner.Http.GetAsync($"/api/work-orders/{work}/estimates", Ct)))
            .Items.Single(e => e.Id == estimate);

    /// <summary>The number of status changes that name an estimate, which is one for each ending that names it (ADR 0026, section 15).</summary>
    private static async Task<string> StatusChangesNamingEstimateAsync(IntegrationFixture fixture, BookingTests.BookingShop shop, Guid work) =>
        await fixture.ReadAsTenantAsync(
            shop.TenantId,
            $"SELECT count(*)::text FROM work_order_events WHERE work_order_id = '{work}' AND kind = 'StatusChanged' AND estimate_number IS NOT NULL",
            Ct);
}
