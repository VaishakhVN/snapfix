using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// The parts of a work order (ADR 0027, decisions 6, 7, 9 and 12, and D16). Owners and staff read them and never see a cost; the
/// assigned technician or an owner uses them; only an owner puts them back or waives a shortfall. A counter device has no route here: the
/// default policy admits owners and staff only.
/// </summary>
public static class PartUseEndpoints
{
    public static void MapPartUseEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/work-orders/{id:guid}/parts")
            .WithTags("WorkOrderParts")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("", Get)
            .WithName("GetWorkOrderParts");
        group.MapPost("/consumptions", Use)
            .WithName("UseWorkOrderParts")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/consumptions/{consumptionId:guid}/returns", Return)
            .WithName("ReturnWorkOrderParts")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/waivers", Waive)
            .WithName("WaiveWorkOrderShortfall")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>What the work order needs of each part, what is missing, and each use with what can still come back.</summary>
    internal static async Task<Results<Ok<WorkOrderPartsResponse>, ProblemHttpResult>> Get(
        Guid id, WorkOrderPartsView view, HttpResponse response, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        return await view.ReadAsync(id, cancellationToken) is { } parts ? TypedResults.Ok(parts) : Refusal(new(PartUseOutcome.NotFound));
    }

    /// <summary>Uses reserved parts. Only while the work is InRepair, and never more than the customer approved.</summary>
    internal static async Task<Results<Ok<WorkOrderPartsResponse>, ValidationProblem, ProblemHttpResult>> Use(
        Guid id,
        UsePartsRequest request,
        PartUseCommands commands,
        WorkOrderPartsView view,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var errors = Errors(request.Quantity, request.ExpectedVersion);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await commands.UseAsync(
            id, request.ExpectedVersion, request.PartId, request.Quantity, UserId(user), user.IsInRole(Roles.Owner), cancellationToken);
        return result.Outcome == PartUseOutcome.Changed
            ? TypedResults.Ok((await view.ReadAsync(id, cancellationToken))!)
            : Refusal(result);
    }

    /// <summary>Puts units of one use back into stock, at the cost they left with. Owners only, in any status.</summary>
    internal static async Task<Results<Ok<WorkOrderPartsResponse>, ValidationProblem, ProblemHttpResult>> Return(
        Guid id,
        Guid consumptionId,
        ReturnPartsRequest request,
        PartUseCommands commands,
        WorkOrderPartsView view,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var errors = Errors(request.Quantity, request.ExpectedVersion, request.Reason);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await commands.ReturnAsync(
            id, consumptionId, request.ExpectedVersion, request.Quantity, request.Reason.Trim(), UserId(user), cancellationToken);
        return result.Outcome == PartUseOutcome.Changed
            ? TypedResults.Ok((await view.ReadAsync(id, cancellationToken))!)
            : Refusal(result);
    }

    /// <summary>Waives units that are missing, so that the repair does not wait for them. Owners only. It adds no stock.</summary>
    internal static async Task<Results<Ok<WorkOrderPartsResponse>, ValidationProblem, ProblemHttpResult>> Waive(
        Guid id,
        WaiveShortfallRequest request,
        PartUseCommands commands,
        WorkOrderPartsView view,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var errors = Errors(request.Quantity, request.ExpectedVersion, request.Reason);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await commands.WaiveAsync(
            id, request.ExpectedVersion, request.PartId, request.Quantity, request.Reason.Trim(), UserId(user), cancellationToken);
        return result.Outcome == PartUseOutcome.Changed
            ? TypedResults.Ok((await view.ReadAsync(id, cancellationToken))!)
            : Refusal(result);
    }

    private static Dictionary<string, string[]> Errors(int quantity, long expectedVersion)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (quantity < 1)
        {
            errors["quantity"] = ["Enter a quantity above zero."];
        }

        if (expectedVersion < 1)
        {
            errors["expectedVersion"] = ["Send the version you saw, 1 or more."];
        }

        return errors;
    }

    private static Dictionary<string, string[]> Errors(int quantity, long expectedVersion, string? reason)
    {
        var errors = Errors(quantity, expectedVersion);
        if (!StockReason.IsValid(reason))
        {
            // The problem names the limit, never the text.
            errors["reason"] = [$"Enter a reason of 1-{StockReason.MaxLength} characters, on one line."];
        }

        return errors;
    }

    private static ProblemHttpResult Refusal(PartUseResult result) => result.Outcome switch
    {
        PartUseOutcome.NotFound => TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound, title: "The work order, or the use of a part on it, was not found."),
        PartUseOutcome.NotTheTechnician => Problem(
            StatusCodes.Status403Forbidden,
            "Only the assigned technician or an owner can use parts on this work order.",
            ProblemTypes.NotTheTechnician),
        PartUseOutcome.StaleWorkOrder => Problem(
            StatusCodes.Status409Conflict,
            "The work order changed since you last saw it. Refresh it and try again.",
            ProblemTypes.StaleWorkOrder,
            new Dictionary<string, object?> { ["currentVersion"] = result.CurrentVersion }),
        PartUseOutcome.NotInRepair => Problem(
            StatusCodes.Status409Conflict,
            "Parts are used only while the device is being repaired.",
            ProblemTypes.WorkOrderNotInRepair),
        PartUseOutcome.DeviceCollected => Problem(
            StatusCodes.Status409Conflict,
            "The device has been collected, so its repair no longer waits for parts.",
            ProblemTypes.WorkOrderFinished),
        PartUseOutcome.PartNotApproved => Problem(
            StatusCodes.Status409Conflict,
            "That part is not on the approved estimate. Revise the estimate and have the customer approve it first.",
            ProblemTypes.PartNotApproved),
        PartUseOutcome.ExceedsApproval => Problem(
            StatusCodes.Status409Conflict,
            "That is more than the customer approved. Revise the estimate and have the customer approve it first.",
            ProblemTypes.PartsExceedApproval),
        PartUseOutcome.NotReserved => Problem(
            StatusCodes.Status409Conflict,
            "Those units are approved but not in stock for this work order. Receive them first.",
            ProblemTypes.PartsNotReserved),
        PartUseOutcome.ExceedsUse => Problem(
            StatusCodes.Status409Conflict,
            "That is more than is still out from this use.",
            ProblemTypes.ReturnExceedsUse),
        PartUseOutcome.ExceedsShortfall => Problem(
            StatusCodes.Status409Conflict,
            "That is more than is missing for this work order.",
            ProblemTypes.WaiverExceedsShortfall),
        _ => throw new ArgumentOutOfRangeException(nameof(result), result.Outcome, "Not a refusal."),
    };

    private static ProblemHttpResult Problem(
        int statusCode, string title, string type, Dictionary<string, object?>? extensions = null) =>
        TypedResults.Problem(statusCode: statusCode, title: title, type: type, extensions: extensions);

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}

/// <summary>A work order's parts as staff and owners see them. It reads no cost, so it cannot show one (ADR 0027, F5).</summary>
internal sealed class WorkOrderPartsView(
    AppDbContext db, ITenantContext tenant, IWorkOrderTimeline timeline, IWorkOrderParts history, IStaffDirectory staff)
{
    /// <summary>The parts and their uses, or null when the shop has no such work order.</summary>
    public async Task<WorkOrderPartsResponse?> ReadAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        if (await timeline.ReadVersionAsync(workOrderId, cancellationToken) is not { } version)
        {
            return null;
        }

        var tenantId = tenant.TenantId;
        var demands = await db.EstimatePartDemands.AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.WorkOrderId == workOrderId)
            .ToListAsync(cancellationToken);
        var parts = await history.ReadPartsAsync([.. demands.Select(d => d.PartId)], cancellationToken);
        var movements = await history.ReadMovementsAsync(workOrderId, cancellationToken);
        var returned = movements
            .Where(m => m.Kind == PartMovementKind.Returned)
            .GroupBy(m => m.ConsumptionId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(m => m.Quantity));
        var uses = movements.Where(m => m.Kind == PartMovementKind.Used).ToList();
        var emails = await staff.ReadEmailsAsync([.. uses.Select(u => u.ActorUserId).Distinct()], cancellationToken);

        return new WorkOrderPartsResponse(
            workOrderId,
            version,
            [.. demands
                .Select(d => new WorkOrderPartResponse(
                    d.PartId, parts[d.PartId].Sku, parts[d.PartId].Name, parts[d.PartId].Archived, d.IsOpen, d.ApprovedTotal,
                    d.ReservedTotal, d.ConsumedTotal, d.WaivedTotal, d.Shortfall))
                .OrderBy(p => p.Sku, StringComparer.OrdinalIgnoreCase)],
            [.. uses.Select(u => new PartUseResponse(
                u.Id, u.PartId, u.Sku, u.Name, u.Quantity, returned.GetValueOrDefault(u.Id),
                u.Quantity - returned.GetValueOrDefault(u.Id), emails.GetValueOrDefault(u.ActorUserId), u.OccurredAt))]);
    }
}
