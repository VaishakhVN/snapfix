using System.Net;
using System.Net.Http.Json;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>Who may act on a repair, which accounts may be given it, and that another shop never sees it (ADR 0025, ADR 0013).</summary>
public sealed class RepairAccessTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Only_the_assignee_or_an_owner_acts_as_the_technician()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var assigneeEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        var otherEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var assignee = await shop.SignInAsync(assigneeEmail);
        await assignee.RefreshAntiforgeryTokenAsync(Ct);
        using var other = await shop.SignInAsync(otherEmail);
        await other.RefreshAntiforgeryTokenAsync(Ct);
        var assigned = await ExpectChangedAsync(await AssignAsync(owner, work.Id, await AccountIdAsync(owner, assigneeEmail), work.Version));

        // Before any general note, the desk has nothing it may do with this work order.
        Assert.Empty((await DetailAsync(other, work.Id)).AvailableTransitions);

        // Another staff account may not start the repair or write its diagnosis.
        await ExpectRefusalAsync(
            await TransitionAsync(other, work.Id, "Diagnosing", assigned.Version), HttpStatusCode.Forbidden, Problems.NotTheTechnician);
        await ExpectRefusalAsync(
            await NoteAsync(other, work.Id, "Diagnosis", "Not mine.", assigned.Version), HttpStatusCode.Forbidden, Problems.NotTheTechnician);

        // The desk, any staff account, may write a general note; the detail then offers only what that account may do.
        var general = await WrittenNoteAsync(other, work.Id, "General", "Customer rang about the device.", assigned.Version);
        var deskView = await DetailAsync(other, work.Id);
        Assert.Equal(["General"], deskView.CanAddNote);
        Assert.Equal(["ReadyForCollection"], deskView.AvailableTransitions);

        // The assignee moves the repair on and sees the diagnosis it must write.
        var diagnosing = await ExpectChangedAsync(await TransitionAsync(assignee, work.Id, "Diagnosing", general.Version));
        var assigneeView = await DetailAsync(assignee, work.Id);
        Assert.Equal(["Diagnosis", "General"], assigneeView.CanAddNote);
        Assert.Equal(["Diagnosis"], assigneeView.NotesNeeded);

        // An owner may act as the technician too.
        var ownerNote = await WrittenNoteAsync(owner, work.Id, "Diagnosis", "Checked by the owner.", diagnosing.Version);
        Assert.Equal("Diagnosis", ownerNote.Kind);
        Assert.Empty((await DetailAsync(owner, work.Id)).NotesNeeded);
    }

    [Fact]
    public async Task A_counter_device_cannot_read_or_change_work_orders()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var counterEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        using var counter = await shop.SignInAsync(counterEmail);
        await counter.RefreshAntiforgeryTokenAsync(Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await counter.Http.GetAsync("/api/work-orders", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await counter.Http.GetAsync($"/api/work-orders/{work.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await counter.Http.GetAsync("/api/technicians", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await NoteAsync(counter, work.Id, "General", "Walk-in.", work.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AssignAsync(counter, work.Id, null, work.Version)).StatusCode);

        Assert.Equal(work.Version, (await ReadStateAsync(owner, work.Id)).Version);
    }

    [Fact]
    public async Task Assignment_takes_only_an_active_owner_or_staff_account_of_this_shop()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);

        var counterEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var disabledEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        await shop.SqlAsync($"UPDATE users SET disabled_at = now() WHERE email = '{disabledEmail}'");
        var pendingEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        await shop.SqlAsync($"UPDATE users SET must_change_password = true WHERE email = '{pendingEmail}'");

        await using var other = await BookingTests.StartAsync(fixture);
        var foreignEmail = await other.Account.AddStaffAsync(fixture.Api.Services);

        Guid[] refused =
        [
            await IdOfAsync(fixture, counterEmail),
            await IdOfAsync(fixture, disabledEmail),
            await IdOfAsync(fixture, pendingEmail),
            await IdOfAsync(fixture, foreignEmail),
            Guid.NewGuid(),
        ];
        foreach (var candidate in refused)
        {
            await ExpectInvalidAsync(await AssignAsync(owner, work.Id, candidate, work.Version), "technicianUserId");
        }

        var unchanged = await ReadStateAsync(owner, work.Id);
        Assert.Equal(work.Version, unchanged.Version);
        Assert.Null(unchanged.Technician);

        // An owner of the shop is assignable, and assigning the same person again changes nothing.
        var ownerId = await AccountIdAsync(owner, shop.Account.OwnerEmail);
        var assigned = await ExpectChangedAsync(await AssignAsync(owner, work.Id, ownerId, work.Version));
        var again = await ExpectChangedAsync(await AssignAsync(owner, work.Id, ownerId, assigned.Version));
        Assert.Equal(assigned.Version, again.Version);
    }

    [Fact]
    public async Task Another_shops_work_orders_are_not_found_and_not_listed()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);

        await using var other = await BookingTests.StartAsync(fixture);
        using var otherOwner = await other.SignInAsync();
        await otherOwner.RefreshAntiforgeryTokenAsync(Ct);

        Assert.Equal(HttpStatusCode.NotFound, (await otherOwner.Http.GetAsync($"/api/work-orders/{work.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AssignAsync(otherOwner, work.Id, null, work.Version)).StatusCode);
        var list = await otherOwner.Http.GetFromJsonAsync<WorkOrderList>("/api/work-orders", Ct);
        Assert.DoesNotContain(list!.Items, w => w.Id == work.Id);
        Assert.Equal(work.Version, (await ReadStateAsync(owner, work.Id)).Version);
    }
}
