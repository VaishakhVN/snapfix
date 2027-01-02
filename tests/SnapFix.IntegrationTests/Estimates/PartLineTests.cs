using System.Net;
using System.Net.Http.Json;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.Estimates.ApprovalScenario;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Estimates;

/// <summary>
/// Part lines on estimates (ADR 0027, F4): a line names a catalogue part, copies its name and SKU, and is refused for an archived or
/// foreign part. Each test starts its own shop.
/// </summary>
public sealed class PartLineTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_part_line_copies_the_part_name_and_sku_into_the_estimate()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "BRK-1", "Brake pad");
        var (work, draft) = await DraftWithPartLineAsync(fixture, shop, owner, part, quantity: 2, unitPrice: 15m);

        var line = Assert.Single(draft.Lines);
        Assert.Equal("Part", line.Kind);
        Assert.Equal(part, line.PartId);
        Assert.Equal("BRK-1", line.PartSku);
        Assert.Equal("Brake pad", line.Description);
        Assert.Equal(2, line.Quantity);
        Assert.Equal(15m, line.UnitMin);
        Assert.NotEqual(Guid.Empty, work);
    }

    [Fact]
    public async Task An_archived_part_takes_no_new_line()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var part = await CreatePartAsync(owner, "OLD-2", "Old part");
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsJsonAsync($"/api/inventory/parts/{part}/archive", new { }, Ct)).StatusCode);

        var refused = await TryDraftAsync(fixture, shop, owner, part, 1, 9m);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task A_part_of_another_shop_takes_no_line()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        await using var other = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        using var intruder = await other.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await intruder.RefreshAntiforgeryTokenAsync(Ct);
        var foreign = await CreatePartAsync(intruder, "FOR-3", "Foreign");

        var refused = await TryDraftAsync(fixture, shop, owner, foreign, 1, 9m);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task A_part_archived_after_the_draft_refuses_the_confirmation_until_it_is_restored()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        await SetTermsAsync(owner);
        var part = await CreatePartAsync(owner, "ARC-4", "Seal");
        var (work, draft) = await DraftWithPartLineAsync(fixture, shop, owner, part, quantity: 1, unitPrice: 5m);
        async Task<HttpResponseMessage> ConfirmAsync() => await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{draft.Id}/confirm",
            new ConfirmRequest(await VersionAsync(owner, work), draft.Version, DateTimeOffset.UtcNow.AddDays(7)),
            Ct);
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsync($"/api/inventory/parts/{part}/archive", null, Ct)).StatusCode);

        var refused = await ConfirmAsync();

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemTypes.PartArchived, await ProblemTypeAsync(refused));
        Assert.Equal("Draft", await fixture.ReadAsTenantAsync(shop.TenantId, "SELECT status FROM estimates", Ct));
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.PostAsync($"/api/inventory/parts/{part}/unarchive", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync()).StatusCode);
    }

    private static async Task<Guid> CreatePartAsync(ApiClient client, string sku, string name)
    {
        var response = await client.Http.PostAsJsonAsync("/api/inventory/parts", new CreatePartRequest(sku, name, null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PartResponse>(Ct))!.Id;
    }

    private static async Task<(Guid Work, EstimateResponse Draft)> DraftWithPartLineAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, Guid part, int quantity, decimal unitPrice)
    {
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosing = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        var draft = await DraftAsync(owner, diagnosing.Id);
        var edited = await ExpectOkAsync<EstimateResponse>(await owner.Http.PutAsJsonAsync(
            $"/api/estimates/{draft.Id}",
            new EditDraftRequest(await VersionAsync(owner, diagnosing.Id), draft.Version, "Charge", null, null,
                [new EstimateLineRequest("Part", null, null, quantity, unitPrice, unitPrice, part)]),
            Ct));
        return (diagnosing.Id, edited);
    }

    private static async Task<HttpResponseMessage> TryDraftAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, Guid part, int quantity, decimal unitPrice)
    {
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosing = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        var draft = await DraftAsync(owner, diagnosing.Id);
        return await owner.Http.PutAsJsonAsync(
            $"/api/estimates/{draft.Id}",
            new EditDraftRequest(await VersionAsync(owner, diagnosing.Id), draft.Version, "Charge", null, null,
                [new EstimateLineRequest("Part", null, null, quantity, unitPrice, unitPrice, part)]),
            Ct);
    }

    private static async Task<EstimateResponse> DraftAsync(ApiClient owner, Guid work)
    {
        var response = await owner.Http.PostAsJsonAsync($"/api/work-orders/{work}/estimates", new DraftRequest(await VersionAsync(owner, work)), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<EstimateResponse>(Ct))!;
    }
}
