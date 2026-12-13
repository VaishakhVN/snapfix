using System.Net.Http.Json;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>The repair queue's views: its filters and ordering, and what a detail says the phase still needs (ADR 0025).</summary>
public sealed class RepairViewTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task The_list_filters_by_status_and_by_technician_and_refuses_combinations()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var staffEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var staff = await shop.SignInAsync(staffEmail);
        await staff.RefreshAntiforgeryTokenAsync(Ct);
        var staffId = await AccountIdAsync(owner, staffEmail);
        var ownerId = await AccountIdAsync(owner, shop.Account.OwnerEmail);

        // Checked in in this order, so newest first the list reads: owned, unassigned, diagnosing.
        var diagnosing = await CheckedInAsync(shop, owner, hour: 10, conversation: await shop.AddConversationAsync());
        var unassigned = await CheckedInAsync(shop, owner, hour: 11, conversation: await shop.AddConversationAsync());
        var owned = await CheckedInAsync(shop, owner, hour: 12, conversation: await shop.AddConversationAsync());
        var assigned = await ExpectChangedAsync(await AssignAsync(owner, diagnosing.Id, staffId, diagnosing.Version));
        await ExpectChangedAsync(await TransitionAsync(staff, diagnosing.Id, "Diagnosing", assigned.Version));
        await ExpectChangedAsync(await AssignAsync(owner, owned.Id, ownerId, owned.Version));

        Assert.Equal([owned.Id, unassigned.Id, diagnosing.Id], Ids(await ListAsync(owner, string.Empty)));
        Assert.Equal([diagnosing.Id], Ids(await ListAsync(owner, "?status=Diagnosing")));
        Assert.Equal([owned.Id, unassigned.Id], Ids(await ListAsync(owner, "?status=Intake")));
        Assert.Equal([diagnosing.Id], Ids(await ListAsync(owner, $"?technicianId={staffId}")));
        Assert.Equal([unassigned.Id], Ids(await ListAsync(owner, "?unassigned=true")));
        Assert.Equal([diagnosing.Id], Ids(await ListAsync(staff, "?assignedToMe=true")));
        Assert.Equal([owned.Id], Ids(await ListAsync(owner, "?assignedToMe=true")));

        var everything = await ListAsync(owner, string.Empty);
        Assert.False(everything.HasMore);
        Assert.Equal("Diagnosing", everything.Items.Single(w => w.Id == diagnosing.Id).Status);

        await ExpectInvalidAsync(
            await owner.Http.GetAsync($"/api/work-orders?technicianId={staffId}&unassigned=true", Ct), "technicianId");
        await ExpectInvalidAsync(await owner.Http.GetAsync("/api/work-orders?status=Lost", Ct), "status");
    }

    [Fact]
    public async Task The_detail_says_which_note_the_phase_still_needs()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var assigned = await ExpectChangedAsync(
            await AssignAsync(owner, work.Id, await AccountIdAsync(owner, shop.Account.OwnerEmail), work.Version));
        var diagnosing = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "Diagnosing", assigned.Version));

        var before = await DetailAsync(owner, work.Id);
        Assert.Equal(["Diagnosis"], before.NotesNeeded);
        Assert.Empty(before.AvailableTransitions);

        await WrittenNoteAsync(owner, work.Id, "Diagnosis", "Board is dead.", diagnosing.Version);

        var after = await DetailAsync(owner, work.Id);
        Assert.Empty(after.NotesNeeded);
        Assert.Equal(["InRepair", "ReadyForCollection"], after.AvailableTransitions);
        Assert.Equal(["Diagnosis", "General"], after.CanAddNote);
    }

    private static async Task<WorkOrderList> ListAsync(ApiClient client, string query) =>
        (await client.Http.GetFromJsonAsync<WorkOrderList>($"/api/work-orders{query}", Ct))!;

    private static Guid[] Ids(WorkOrderList list) => [.. list.Items.Select(w => w.Id)];
}
