using System.Net;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>Changes that race for one work order: one is accepted, the rest are refused and write nothing (ADR 0025, decision 7).</summary>
public sealed class RepairConcurrencyTests(IntegrationFixture fixture)
{
    private const int Racers = 8;

    [Fact]
    public async Task Identical_transitions_race_and_exactly_one_is_accepted()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var assigned = await ExpectChangedAsync(
            await AssignAsync(owner, work.Id, await AccountIdAsync(owner, shop.Account.OwnerEmail), work.Version));

        var responses = await Task.WhenAll(
            Enumerable.Range(0, Racers).Select(_ => TransitionAsync(owner, work.Id, "Diagnosing", assigned.Version)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        foreach (var refused in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var type = await ProblemTypeAsync(refused);
            Assert.True(type is Problems.StaleWorkOrder or Problems.TransitionNotAllowed, $"Unexpected refusal {type}.");
        }

        var state = await ReadStateAsync(owner, work.Id);
        Assert.Equal("Diagnosing", state.Status);
        Assert.Equal(assigned.Version + 1, state.Version);
        var detail = await DetailAsync(owner, work.Id);
        Assert.Equal(Enumerable.Range(1, (int)state.Version).Select(v => (long)v), detail.Events.Select(e => e.Version));
    }

    [Fact]
    public async Task Notes_written_at_one_version_are_accepted_once()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, Racers).Select(i => NoteAsync(owner, work.Id, "General", $"Call {i}.", work.Version)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        foreach (var refused in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            await ExpectRefusalAsync(refused, HttpStatusCode.Conflict, Problems.StaleWorkOrder);
        }

        var detail = await DetailAsync(owner, work.Id);
        Assert.Equal(2L, detail.Version);
        Assert.Single(detail.Notes);
        Assert.Equal(2, detail.Events.Count);
    }

    [Fact]
    public async Task An_assignment_and_a_note_at_one_version_cannot_both_land()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var ownerId = await AccountIdAsync(owner, shop.Account.OwnerEmail);

        var assignment = AssignAsync(owner, work.Id, ownerId, work.Version);
        var note = NoteAsync(owner, work.Id, "General", "Parallel.", work.Version);
        var both = await Task.WhenAll(assignment, note);

        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await ExpectRefusalAsync(both.Single(r => !r.IsSuccessStatusCode), HttpStatusCode.Conflict, Problems.StaleWorkOrder);
        Assert.Equal(2L, (await ReadStateAsync(owner, work.Id)).Version);
    }

    [Fact]
    public async Task An_assignment_and_a_transition_at_one_version_cannot_both_land()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var ownerId = await AccountIdAsync(owner, shop.Account.OwnerEmail);

        // Without an assignee the transition is refused for its prerequisite; with one, it is stale. Either way the assignment is
        // the only change that can land, and the work order stays at intake.
        var assignment = AssignAsync(owner, work.Id, ownerId, work.Version);
        var transition = TransitionAsync(owner, work.Id, "Diagnosing", work.Version);
        var both = await Task.WhenAll(assignment, transition);

        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        var refused = both.Single(r => !r.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var type = await ProblemTypeAsync(refused);
        Assert.True(type is Problems.StaleWorkOrder or Problems.PrerequisiteMissing, $"Unexpected refusal {type}.");
        var state = await ReadStateAsync(owner, work.Id);
        Assert.Equal("Intake", state.Status);
        Assert.Equal(work.Version + 1, state.Version);
    }
}
