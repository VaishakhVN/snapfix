using System.Net;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>
/// Assignment is owner-only (ADR 0025, decision 5). A staff account may not assign, reassign or unassign, itself included, and
/// a refused attempt writes nothing: the version, the technician and the timeline stay exactly as the owner left them.
/// </summary>
public sealed class AssignmentAuthorizationTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task A_staff_account_cannot_assign_itself_reassign_or_unassign_and_nothing_is_written()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var staffEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        var colleagueEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var staff = await shop.SignInAsync(staffEmail);
        await staff.RefreshAntiforgeryTokenAsync(Ct);
        var staffId = await AccountIdAsync(owner, staffEmail);
        var colleagueId = await AccountIdAsync(owner, colleagueEmail);

        // The owner assigns a colleague. That is the state every refused attempt must leave alone.
        var assigned = await ExpectChangedAsync(await AssignAsync(owner, work.Id, colleagueId, work.Version));
        var before = await DetailAsync(owner, work.Id);

        // Staff may not make themselves the technician, name a colleague, or clear the assignment. The version sent is the
        // current one, so each refusal is the authorization, not a stale version.
        await ExpectRefusalAsync(
            await AssignAsync(staff, work.Id, staffId, assigned.Version), HttpStatusCode.Forbidden, Problems.AssignmentRequiresOwner);
        await ExpectRefusalAsync(
            await AssignAsync(staff, work.Id, colleagueId, assigned.Version), HttpStatusCode.Forbidden, Problems.AssignmentRequiresOwner);
        await ExpectRefusalAsync(
            await AssignAsync(staff, work.Id, null, assigned.Version), HttpStatusCode.Forbidden, Problems.AssignmentRequiresOwner);

        // A stale version is refused as unauthorized: the owner check comes before the version check.
        await ExpectRefusalAsync(
            await AssignAsync(staff, work.Id, staffId, work.Version), HttpStatusCode.Forbidden, Problems.AssignmentRequiresOwner);

        // Nothing was written: the version, the technician and the timeline are exactly as the owner left them.
        var after = await DetailAsync(owner, work.Id);
        Assert.Equal(assigned.Version, after.Version);
        Assert.Equal(colleagueId, after.Technician?.Id);
        Assert.Equal(before.Events.Select(e => e.Version).ToArray(), after.Events.Select(e => e.Version).ToArray());
        Assert.Equal(before.Notes.Count, after.Notes.Count);
    }

    [Fact]
    public async Task The_detail_offers_assignment_to_an_owner_only()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var staffEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var staff = await shop.SignInAsync(staffEmail);
        await staff.RefreshAntiforgeryTokenAsync(Ct);

        // The status accepts assignment, so the only thing that differs is who is asking.
        Assert.True((await DetailAsync(owner, work.Id)).CanAssign);
        Assert.False((await DetailAsync(staff, work.Id)).CanAssign);
    }
}
