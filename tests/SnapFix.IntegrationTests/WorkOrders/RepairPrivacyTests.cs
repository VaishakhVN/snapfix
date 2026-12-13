using System.Net;
using System.Text.Json;
using SnapFix.Api.Modules.WorkOrders.Domain;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>What the repair records may say and where: never in a refusal, never on the timeline (ADR 0025, decision 4).</summary>
public sealed class RepairPrivacyTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task A_refusal_never_repeats_the_text_or_the_name_staff_sent()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);

        var longBody = "SECRET-BODY " + new string('b', WorkOrderNote.MaxBodyLength);
        var tooLong = await NoteAsync(owner, work.Id, "General", longBody, work.Version);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.DoesNotContain("SECRET-BODY", await tooLong.Content.ReadAsStringAsync(Ct));

        var returned = await WrittenNoteAsync(owner, work.Id, "General", "Returned unrepaired.", work.Version);
        var ready = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "ReadyForCollection", returned.Version, "NotRepaired"));

        var longName = "SECRET-NAME " + new string('n', WorkOrder.MaxCollectorNameLength);
        var badName = await TransitionAsync(owner, work.Id, "Collected", ready.Version, collectorName: longName);
        Assert.Equal(HttpStatusCode.BadRequest, badName.StatusCode);
        Assert.DoesNotContain("SECRET-NAME", await badName.Content.ReadAsStringAsync(Ct));

        var stale = await TransitionAsync(owner, work.Id, "Collected", work.Version, collectorName: "SECRET-NAME Ana");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.DoesNotContain("SECRET-NAME", await stale.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task The_timeline_holds_no_note_text_and_no_collector_name()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var note = await WrittenNoteAsync(owner, work.Id, "General", "TIMELINE-SECRET call back on Tuesday.", work.Version);
        var ready = await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "ReadyForCollection", note.Version, "NotRepaired"));
        await ExpectChangedAsync(await TransitionAsync(owner, work.Id, "Collected", ready.Version, collectorName: "Collector SECRET Name"));

        var raw = await owner.Http.GetStringAsync($"/api/work-orders/{work.Id}", Ct);
        using var document = JsonDocument.Parse(raw);
        var timeline = document.RootElement.GetProperty("events").GetRawText();
        Assert.DoesNotContain("TIMELINE-SECRET", timeline);
        Assert.DoesNotContain("Collector SECRET Name", timeline);

        // The detail itself holds both: staff see the notes and who collected the device.
        Assert.Contains("TIMELINE-SECRET", raw);
        Assert.Contains("Collector SECRET Name", raw);
    }
}
