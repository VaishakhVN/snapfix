using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// The shop's pricing terms (owner only to change) and the estimates of work orders (owners and staff, ADR 0026, section 9). A
/// counter device has no route here: the default policy admits owners and staff only.
/// </summary>
public static class EstimateEndpoints
{
    public static void MapEstimateEndpoints(this RouteGroupBuilder api)
    {
        var shop = api.MapGroup("/shop")
            .WithTags("Estimates")
            .RequireAuthorization()
            .RequireTenant();

        shop.MapGet("/pricing-terms", GetPricingTerms)
            .WithName("GetPricingTerms")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        shop.MapPut("/pricing-terms", SetPricingTerms)
            .WithName("SetPricingTerms")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var group = api.MapGroup("")
            .WithTags("Estimates")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/work-orders/{id:guid}/estimates", ListForWorkOrder)
            .WithName("GetWorkOrderEstimates")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/work-orders/{id:guid}/estimates", CreateDraft)
            .WithName("CreateEstimateDraft")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPut("/estimates/{id:guid}", EditDraft)
            .WithName("EditEstimateDraft")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        group.MapPost("/estimates/{id:guid}/discard", Discard)
            .WithName("DiscardEstimate")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/estimates/{id:guid}/confirm", Confirm)
            .WithName("ConfirmEstimate")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapPost("/estimates/{id:guid}/withdraw", Withdraw)
            .WithName("WithdrawEstimate")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/estimates/{id:guid}/approval-sessions", StartApprovalSession)
            .WithName("StartApprovalSession")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/estimates/{id:guid}/approval-sessions/cancel", CancelApprovalSession)
            .WithName("CancelApprovalSession")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // A counter device reads and decides only its own session (ADR 0026, section 16). These routes take no work order version: the
        // session and the digest bind the decision.
        var device = api.MapGroup("/counter/approval")
            .WithTags("Counter")
            .RequireAuthorization(AuthorizationPolicies.CounterDevice)
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        device.MapGet("", GetApprovalSession)
            .WithName("GetApprovalSession")
            .ProducesProblem(StatusCodes.Status404NotFound);
        device.MapPost("/{id:guid}/decision", RecordApprovalDecision)
            .WithName("RecordApprovalDecision")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        device.MapPost("/{id:guid}/close", CloseApprovalSession)
            .WithName("CloseApprovalSession")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    internal static async Task<Ok<PricingTermsResponse>> GetPricingTerms(
        PricingTermsCommands commands, IShopCurrencyReader currency, CancellationToken cancellationToken)
    {
        var terms = await commands.ReadAsync(cancellationToken);
        return TypedResults.Ok(await PricingResponseAsync(terms, currency, cancellationToken));
    }

    /// <summary>Records the pricing terms, or changes them. Owners only. The version must be the one the owner saw (0 to create).</summary>
    internal static async Task<Results<Ok<PricingTermsResponse>, ValidationProblem, ProblemHttpResult>> SetPricingTerms(
        PricingTermsRequest request,
        PricingTermsCommands commands,
        IShopCurrencyReader currency,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request.Version < 0)
        {
            errors["version"] = ["The version must be 0 or a positive whole number."];
        }

        if (!Enum.TryParse<TaxMode>(request.TaxMode, ignoreCase: false, out var mode) || !Enum.IsDefined(mode))
        {
            errors["taxMode"] = ["Choose Exclusive, Inclusive or None."];
        }

        var label = request.TaxLabel?.Trim() ?? string.Empty;
        foreach (var (key, messages) in EstimateRules.PricingTermsErrors(mode, request.TaxRateBasisPoints, label))
        {
            errors[key] = messages;
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await commands.ChangeAsync(
            new PricingTermsValues(mode, request.TaxRateBasisPoints, label), request.Version, UserId(user), cancellationToken);
        if (!result.Changed)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The pricing terms were changed since you opened them.",
                type: ProblemTypes.StaleEdit);
        }

        return TypedResults.Ok(await PricingResponseAsync(result.Terms, currency, cancellationToken));
    }

    internal static async Task<Results<Ok<EstimateList>, ProblemHttpResult>> ListForWorkOrder(
        Guid id,
        IWorkOrderTimeline timeline,
        AppDbContext db,
        ITenantContext tenant,
        IStaffDirectory staff,
        TimeProvider time,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!await timeline.ExistsAsync(id, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Work order not found.");
        }

        var tenantId = tenant.TenantId;
        var estimates = await db.Estimates.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.WorkOrderId == id)
            .OrderByDescending(e => e.Number)
            .ToListAsync(cancellationToken);
        var views = await ToViewsAsync(estimates, tenantId, db, staff, time.GetUtcNow(), cancellationToken);

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new EstimateList(views));
    }

    /// <summary>Starts a draft for a work order. Its assignee or an owner, while the work is being diagnosed or repaired.</summary>
    internal static async Task<Results<Created<EstimateResponse>, ValidationProblem, ProblemHttpResult>> CreateDraft(
        Guid id,
        DraftRequest request,
        EstimateCommands commands,
        ClaimsPrincipal user,
        AppDbContext db,
        ITenantContext tenant,
        IStaffDirectory staff,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (request.ExpectedVersion < 1)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["expectedVersion"] = ["The work order's version must be a positive whole number."],
            });
        }

        var result = await commands.CreateDraftAsync(id, request.ExpectedVersion, UserId(user), user.IsInRole(Roles.Owner), cancellationToken);
        if (result.Outcome != EstimateOutcome.Changed)
        {
            return Refusal(result);
        }

        var view = await ReadOneAsync(result.Estimate!.Id, tenant.TenantId, db, staff, time.GetUtcNow(), cancellationToken);
        return TypedResults.Created($"/api/estimates/{view.Id}", view);
    }

    /// <summary>Replaces a draft's charge and lines. Both the work order's version and the draft's version must be the ones seen.</summary>
    internal static async Task<Results<Ok<EstimateResponse>, ValidationProblem, ProblemHttpResult>> EditDraft(
        Guid id,
        EditDraftRequest request,
        EstimateCommands commands,
        ClaimsPrincipal user,
        AppDbContext db,
        ITenantContext tenant,
        IStaffDirectory staff,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var result = await commands.EditDraftAsync(
            id,
            request.ExpectedVersion,
            request.EstimateVersion,
            request.ChargeMode,
            request.NoChargeReason,
            request.NoChargeNote,
            request.Lines ?? [],
            UserId(user),
            user.IsInRole(Roles.Owner),
            cancellationToken);
        return await RespondAsync(result, id, tenant, db, staff, time, cancellationToken);
    }

    internal static async Task<Results<Ok<EstimateResponse>, ValidationProblem, ProblemHttpResult>> Discard(
        Guid id,
        VersionRequest request,
        EstimateCommands commands,
        ClaimsPrincipal user,
        AppDbContext db,
        ITenantContext tenant,
        IStaffDirectory staff,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var result = await commands.DiscardAsync(id, request.ExpectedVersion, request.EstimateVersion, UserId(user), cancellationToken);
        return await RespondAsync(result, id, tenant, db, staff, time, cancellationToken);
    }

    /// <summary>
    /// Confirms a draft. Any owner or staff account may confirm, while the work is being diagnosed or repaired. Outside development
    /// and testing it needs the pilot flags (ADR 0026, section 14).
    /// </summary>
    internal static async Task<Results<Ok<EstimateResponse>, ValidationProblem, ProblemHttpResult>> Confirm(
        Guid id,
        ConfirmRequest request,
        EstimateCommands commands,
        IOptions<EstimateOptions> options,
        IWebHostEnvironment environment,
        ClaimsPrincipal user,
        AppDbContext db,
        ITenantContext tenant,
        IStaffDirectory staff,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var pilotEnabled = options.Value.AllowsConfirmationIn(environment);
        var result = await commands.ConfirmAsync(
            id, request.ExpectedVersion, request.EstimateVersion, request.ValidUntil, pilotEnabled, UserId(user), cancellationToken);
        return await RespondAsync(result, id, tenant, db, staff, time, cancellationToken);
    }

    /// <summary>Withdraws a confirmed estimate, with a reason, as a recorded action by staff.</summary>
    internal static async Task<Results<Ok<EstimateResponse>, ValidationProblem, ProblemHttpResult>> Withdraw(
        Guid id,
        WithdrawRequest request,
        EstimateCommands commands,
        ClaimsPrincipal user,
        AppDbContext db,
        ITenantContext tenant,
        IStaffDirectory staff,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var result = await commands.WithdrawAsync(
            id, request.ExpectedVersion, request.EstimateVersion, request.Reason ?? string.Empty, UserId(user), cancellationToken);
        return await RespondAsync(result, id, tenant, db, staff, time, cancellationToken);
    }

    private static async Task<Results<Ok<EstimateResponse>, ValidationProblem, ProblemHttpResult>> RespondAsync(
        EstimateResult result,
        Guid estimateId,
        ITenantContext tenant,
        AppDbContext db,
        IStaffDirectory staff,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (result.Outcome == EstimateOutcome.Invalid)
        {
            return TypedResults.ValidationProblem(result.Errors!.ToDictionary(e => e.Key, e => e.Value));
        }

        if (result.Outcome != EstimateOutcome.Changed)
        {
            return Refusal(result);
        }

        return TypedResults.Ok(await ReadOneAsync(estimateId, tenant.TenantId, db, staff, time.GetUtcNow(), cancellationToken));
    }

    /// <summary>Maps a refused change to its problem. Every refusal names its ADR 0026 type and writes nothing.</summary>
    private static ProblemHttpResult Refusal(EstimateResult result) => result.Outcome switch
    {
        EstimateOutcome.NotFound => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "The estimate was not found."),
        EstimateOutcome.NotTheTechnician => Problem(
            StatusCodes.Status403Forbidden,
            "Only the assigned technician or an owner may change a draft.",
            ProblemTypes.NotTheTechnician),
        EstimateOutcome.StaleWorkOrder => Problem(
            StatusCodes.Status409Conflict,
            "The work order was changed since you opened it.",
            ProblemTypes.StaleWorkOrder,
            new Dictionary<string, object?> { ["currentVersion"] = result.CurrentVersion }),
        EstimateOutcome.WorkOrderClosed => Problem(
            StatusCodes.Status409Conflict,
            "The work order is no longer being diagnosed or repaired, so its estimates cannot change.",
            ProblemTypes.EstimateWorkOrderClosed),
        EstimateOutcome.StaleEstimate => Problem(
            StatusCodes.Status409Conflict,
            "The estimate was changed since you opened it.",
            ProblemTypes.StaleEstimate,
            new Dictionary<string, object?> { ["currentVersion"] = result.CurrentVersion }),
        EstimateOutcome.NotOpen => Problem(
            StatusCodes.Status409Conflict,
            "The estimate is not in a state that allows this change.",
            ProblemTypes.EstimateNotOpen),
        EstimateOutcome.DraftExists => Problem(
            StatusCodes.Status409Conflict,
            "The work order already has an open draft. Change that draft instead.",
            ProblemTypes.EstimateDraftExists),
        EstimateOutcome.PricingTermsRequired => Problem(
            StatusCodes.Status409Conflict,
            "Record the shop's pricing terms before confirming an estimate.",
            ProblemTypes.PricingTermsRequired),
        EstimateOutcome.ShopProfileMissing => Problem(
            StatusCodes.Status409Conflict,
            "The shop profile is missing.",
            ProblemTypes.ShopConfiguration),
        EstimateOutcome.Incomplete => Problem(
            StatusCodes.Status422UnprocessableEntity,
            "The estimate cannot be confirmed as it stands.",
            ProblemTypes.EstimateIncomplete,
            new Dictionary<string, object?> { ["errors"] = result.Errors }),
        EstimateOutcome.NotEnabled => Problem(
            StatusCodes.Status503ServiceUnavailable,
            "Confirming estimates is not yet enabled for this shop.",
            ProblemTypes.EstimatesNotEnabled),
        EstimateOutcome.PartArchived => Problem(
            StatusCodes.Status409Conflict,
            "A part on the estimate is archived. Change the draft, or ask the owner to restore the part.",
            ProblemTypes.PartArchived),
        _ => Problem(StatusCodes.Status500InternalServerError, "The estimate change could not be completed.", null),
    };

    private static ProblemHttpResult Problem(
        int statusCode, string title, string? type, Dictionary<string, object?>? extensions = null) =>
        TypedResults.Problem(statusCode: statusCode, title: title, type: type, extensions: extensions);

    private static async Task<PricingTermsResponse> PricingResponseAsync(
        PricingTerms? terms, IShopCurrencyReader currency, CancellationToken cancellationToken)
    {
        var code = await currency.ReadCurrencyAsync(cancellationToken);
        return terms is null
            ? new PricingTermsResponse(false, 0, null, null, null, code)
            : new PricingTermsResponse(
                true, terms.PricingVersion, terms.TaxMode.ToString(), terms.TaxRateBasisPoints, terms.TaxLabel, code);
    }

    private static async Task<EstimateResponse> ReadOneAsync(
        Guid estimateId, Guid tenantId, AppDbContext db, IStaffDirectory staff, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var estimate = await db.Estimates.AsNoTracking()
            .SingleAsync(e => e.TenantId == tenantId && e.Id == estimateId, cancellationToken);
        return (await ToViewsAsync([estimate], tenantId, db, staff, now, cancellationToken))[0];
    }

    private static async Task<IReadOnlyList<EstimateResponse>> ToViewsAsync(
        IReadOnlyList<Estimate> estimates,
        Guid tenantId,
        AppDbContext db,
        IStaffDirectory staff,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var ids = estimates.Select(e => e.Id).ToList();
        var lines = ids.Count == 0
            ? []
            : await db.EstimateLines.AsNoTracking()
                .Where(l => l.TenantId == tenantId && ids.Contains(l.EstimateId))
                .OrderBy(l => l.Position)
                .ToListAsync(cancellationToken);
        var people = estimates
            .SelectMany(e => new[] { (Guid?)e.CreatedByUserId, e.ConfirmedByUserId })
            .Where(p => p is not null)
            .Select(p => p!.Value)
            .Distinct()
            .ToList();
        var emails = await staff.ReadEmailsAsync(people, cancellationToken);
        // A session is open when it is unclosed and unexpired: the test the cancel path applies (ADR 0026, section 9).
        var openSessions = ids.Count == 0
            ? []
            : await db.CounterApprovalSessions.AsNoTracking()
                .Where(s => s.TenantId == tenantId && ids.Contains(s.EstimateId) && s.ClosedAt == null)
                .ToListAsync(cancellationToken);
        var approvalOpen = openSessions.Where(s => s.IsOpenAt(now)).Select(s => s.EstimateId).ToHashSet();

        return [.. estimates.Select(e => new EstimateResponse(
            e.Id,
            e.Number,
            e.Status.ToString(),
            e.Version,
            e.ChargeMode.ToString(),
            e.NoChargeReason?.ToString(),
            e.NoChargeNote,
            e.Currency,
            e.PricingVersion,
            e.TaxMode?.ToString(),
            e.TaxRateBasisPoints,
            e.TaxLabel,
            e.SubtotalMin,
            e.SubtotalMax,
            e.TaxMin,
            e.TaxMax,
            e.PayableMin,
            e.PayableMax,
            e.ValidUntil,
            e.IsExpiredAt(now),
            e.Digest,
            emails.GetValueOrDefault(e.CreatedByUserId),
            e.CreatedAt,
            e.ConfirmedByUserId is { } confirmer ? emails.GetValueOrDefault(confirmer) : null,
            e.ConfirmedAt,
            e.EndedAt,
            e.SupersededByEstimateId,
            e.WithdrawnReason,
            approvalOpen.Contains(e.Id),
            [.. lines.Where(l => l.EstimateId == e.Id).Select(l => new EstimateLineResponse(
                l.Position, l.Kind.ToString(), l.Description, l.ServiceId, l.Quantity, l.UnitMin, l.UnitMax, l.LineMin, l.LineMax, l.PartId, l.PartSku))]))];
    }

    internal static async Task<Results<Ok<ApprovalStartedResponse>, ProblemHttpResult>> StartApprovalSession(
        Guid id, StartApprovalRequest request, ApprovalCommands commands, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var result = await commands.StartAsync(id, request.ExpectedVersion, request.CounterDeviceUserId, UserId(user), cancellationToken);
        if (result.Outcome != ApprovalOutcome.Changed)
        {
            return ApprovalRefusal(result);
        }

        return TypedResults.Ok(result.Started!);
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> CancelApprovalSession(
        Guid id, CancelApprovalRequest request, ApprovalCommands commands, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var result = await commands.CancelAsync(id, request.ExpectedVersion, UserId(user), cancellationToken);
        if (result.Outcome != ApprovalOutcome.Changed)
        {
            return ApprovalRefusal(result);
        }

        return TypedResults.NoContent();
    }

    internal static async Task<Results<Ok<CounterApprovalResponse>, ProblemHttpResult>> GetApprovalSession(
        ApprovalCommands commands, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var view = await commands.ReadOpenAsync(UserId(user), cancellationToken);
        if (view is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound, title: "This approval has ended or does not exist.");
        }

        return TypedResults.Ok(view);
    }

    internal static async Task<Results<Ok<ApprovalDecisionResponse>, ValidationProblem, ProblemHttpResult>> RecordApprovalDecision(
        Guid id, ApprovalDecisionRequest request, ApprovalCommands commands, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var decision = request.Decision.ToLowerInvariant() switch
        {
            "approve" => DecisionKind.Approve,
            "decline" => DecisionKind.Decline,
            _ => (DecisionKind?)null,
        };
        if (decision is null)
        {
            return TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { ["decision"] = ["Say approve or decline."] });
        }

        var result = await commands.DecideAsync(
            id, UserId(user), decision.Value, request.Digest, request.SubmissionId, cancellationToken);
        if (result.Outcome is not (ApprovalOutcome.Changed or ApprovalOutcome.Replayed))
        {
            return ApprovalRefusal(result);
        }

        return TypedResults.Ok(result.Decision!);
    }

    internal static async Task<Results<NoContent, ProblemHttpResult>> CloseApprovalSession(
        Guid id, ApprovalCommands commands, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var result = await commands.CloseAsync(id, UserId(user), cancellationToken);
        if (result.Outcome != ApprovalOutcome.Changed)
        {
            return ApprovalRefusal(result);
        }

        return TypedResults.NoContent();
    }

    /// <summary>Maps an approval step's refusal to its problem. Every refusal names its ADR 0026 type and writes nothing.</summary>
    private static ProblemHttpResult ApprovalRefusal(ApprovalResult result) => result.Outcome switch
    {
        ApprovalOutcome.NotFound => TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound, title: "The approval was not found, or it has ended."),
        ApprovalOutcome.DeviceNotFound => Problem(
            StatusCodes.Status404NotFound,
            "That account is not a counter device of this shop.",
            ProblemTypes.CounterDeviceNotFound),
        ApprovalOutcome.StaleWorkOrder => Problem(
            StatusCodes.Status409Conflict,
            "The work order was changed since you opened it.",
            ProblemTypes.StaleWorkOrder,
            new Dictionary<string, object?> { ["currentVersion"] = result.CurrentVersion }),
        ApprovalOutcome.WorkOrderClosed => Problem(
            StatusCodes.Status409Conflict,
            "The work order is no longer being diagnosed or repaired, so its estimate cannot be approved.",
            ProblemTypes.EstimateWorkOrderClosed),
        ApprovalOutcome.NotOpen => Problem(
            StatusCodes.Status409Conflict,
            "The estimate is not open for approval.",
            ProblemTypes.EstimateNotOpen),
        ApprovalOutcome.Expired => Problem(
            StatusCodes.Status409Conflict,
            "The estimate has passed its validity date.",
            ProblemTypes.EstimateExpired),
        ApprovalOutcome.TermsChanged => Problem(
            StatusCodes.Status409Conflict,
            "The shop's currency or pricing terms changed after the estimate was confirmed.",
            ProblemTypes.EstimateTermsChanged),
        ApprovalOutcome.DigestChanged => Problem(
            StatusCodes.Status409Conflict,
            "The estimate changed since the device showed it.",
            ProblemTypes.EstimateChanged),
        ApprovalOutcome.PartArchived => Problem(
            StatusCodes.Status409Conflict,
            "A part on the estimate is archived, so it cannot be approved.",
            ProblemTypes.PartArchived),
        ApprovalOutcome.OmitsConsumedPart => Problem(
            StatusCodes.Status409Conflict,
            "The estimate leaves out parts that were already used, so it cannot be approved. Staff must revise it.",
            ProblemTypes.EstimateOmitsConsumedPart),
        _ => Problem(StatusCodes.Status500InternalServerError, "The approval could not be completed.", null),
    };

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
