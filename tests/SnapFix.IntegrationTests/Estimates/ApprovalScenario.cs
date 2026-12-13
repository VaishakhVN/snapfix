using System.Net;
using System.Net.Http.Json;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Estimates;

/// <summary>
/// Shared steps for estimates and counter approval (ADR 0026): pricing terms, quotes, a diagnosing work order, and the counter's
/// approval. Tests that need an approved estimate use these instead of repeating the device flow.
/// </summary>
internal static class ApprovalScenario
{
    /// <summary>Sets the shop's pricing terms (exclusive VAT at 20 percent). Call once per shop, before the first quote.</summary>
    internal static async Task SetTermsAsync(ApiClient owner)
    {
        var response = await owner.Http.PutAsJsonAsync("/api/shop/pricing-terms", new PricingTermsRequest(0, "Exclusive", 2000, "VAT"), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Drafts, prices and confirms one line for the work order. The validity is the given span, or a week.</summary>
    internal static async Task<EstimateResponse> QuoteAsync(ApiClient owner, Guid work, TimeSpan? validFor = null)
    {
        var draft = await owner.Http.PostAsJsonAsync($"/api/work-orders/{work}/estimates", new DraftRequest(await VersionAsync(owner, work)), Ct);
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var created = (await draft.Content.ReadFromJsonAsync<EstimateResponse>(Ct))!;
        var edited = await ExpectOkAsync<EstimateResponse>(await owner.Http.PutAsJsonAsync(
            $"/api/estimates/{created.Id}",
            new EditDraftRequest(await VersionAsync(owner, work), created.Version, "Charge", null, null, [Screen(40m, "Screen")]),
            Ct));
        return await ExpectOkAsync<EstimateResponse>(await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{edited.Id}/confirm",
            new ConfirmRequest(
                await VersionAsync(owner, work),
                edited.Version,
                validFor is { } span ? DateTimeOffset.UtcNow + span : DateTimeOffset.UtcNow.AddDays(7)),
            Ct));
    }

    /// <summary>A work order checked in, assigned to the technician, and diagnosing.</summary>
    internal static async Task<WorkOrderState> DiagnosingAsync(
        BookingTests.BookingShop shop, ApiClient owner, ApiClient technician, string technicianEmail, int hour = 10)
    {
        var work = await CheckedInAsync(shop, owner, hour);
        var assigned = await ExpectChangedAsync(await AssignAsync(owner, work.Id, await AccountIdAsync(owner, technicianEmail), work.Version));
        return await ExpectChangedAsync(await TransitionAsync(technician, work.Id, "Diagnosing", assigned.Version));
    }

    /// <summary>A work order diagnosing, with its pricing terms set and one priced estimate confirmed. The hour is the appointment's.</summary>
    internal static async Task<(Guid Work, EstimateResponse Estimate)> ConfirmedAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, TimeSpan? validFor = null, int hour = 10)
    {
        await SetTermsAsync(owner);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var diagnosing = await DiagnosingAsync(shop, owner, technician, technicianEmail, hour);
        return (diagnosing.Id, await QuoteAsync(owner, diagnosing.Id, validFor));
    }

    /// <summary>Starts an approval session for the estimate on the device account, and signs the device in.</summary>
    internal static async Task<(Guid Session, ApiClient Device)> StartSessionAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, Guid work, EstimateResponse estimate, string deviceEmail)
    {
        var device = await shop.SignInAsync(deviceEmail);
        await device.RefreshAntiforgeryTokenAsync(Ct);
        var started = await ExpectOkAsync<ApprovalStartedResponse>(await owner.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/approval-sessions",
            new StartApprovalRequest(await VersionAsync(owner, work), await IdOfAsync(fixture, deviceEmail)),
            Ct));
        return (started.SessionId, device);
    }

    /// <summary>Approves a confirmed estimate at the counter: a new counter device starts a session, reads the terms, and approves them.</summary>
    internal static async Task<ApprovalDecisionResponse> ApproveAsync(
        IntegrationFixture fixture, BookingTests.BookingShop shop, ApiClient owner, Guid work, EstimateResponse estimate)
    {
        var deviceEmail = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var (session, device) = await StartSessionAsync(fixture, shop, owner, work, estimate, deviceEmail);
        var view = await ExpectOkAsync<CounterApprovalResponse>(await device.Http.GetAsync("/api/counter/approval", Ct));
        return await ExpectOkAsync<ApprovalDecisionResponse>(await DecideAsync(device, session, "approve", view.Digest, Guid.NewGuid()));
    }

    internal static Task<HttpResponseMessage> DecideAsync(ApiClient client, Guid session, string decision, string digest, Guid submission) =>
        client.Http.PostAsJsonAsync($"/api/counter/approval/{session}/decision", new ApprovalDecisionRequest(decision, digest, submission), Ct);

    internal static async Task<string> StatusAsync(ApiClient owner, Guid work, Guid estimate) =>
        (await ExpectOkAsync<EstimateList>(await owner.Http.GetAsync($"/api/work-orders/{work}/estimates", Ct)))
            .Items.Single(e => e.Id == estimate).Status;

    internal static async Task<long> VersionAsync(ApiClient client, Guid work) => (await DetailAsync(client, work)).Version;

    internal static async Task<T> ExpectOkAsync<T>(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new Xunit.Sdk.XunitException(
                $"Expected 200, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        }

        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    internal static EstimateLineRequest Screen(decimal price, string description) =>
        new("Other", null, description, 1, price, price);
}
