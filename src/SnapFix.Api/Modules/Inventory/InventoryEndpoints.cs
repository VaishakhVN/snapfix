using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Inventory.Domain;

namespace SnapFix.Api.Modules.Inventory;

/// <summary>
/// Parts and stock (ADR 0027). Owners and staff read stock quantities and record receipts. Only owners see a cost, change a part,
/// count stock down, write off or archive. A counter device reaches no route here: the default policy admits owners and staff only.
/// </summary>
public static class InventoryEndpoints
{
    public static void MapInventoryEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/inventory")
            .WithTags("Inventory")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // Read by owners and staff: quantities only, never a cost.
        group.MapGet("/parts", ListParts).WithName("GetParts");
        group.MapGet("/stock", ListStock).WithName("GetStock");
        group.MapGet("/stock/low", ListLowStock).WithName("GetLowStock");
        group.MapPost("/receipts", Receive)
            .WithName("ReceiveStock")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem();

        // Owners only: parts, counts, write-offs and every cost.
        group.MapPost("/parts", CreatePart)
            .WithName("CreatePart")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem();
        group.MapPut("/parts/{id:guid}", UpdatePart)
            .WithName("UpdatePart")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem();
        group.MapPost("/parts/{id:guid}/archive", ArchivePart)
            .WithName("ArchivePart")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/parts/{id:guid}/unarchive", UnarchivePart)
            .WithName("UnarchivePart")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/parts/{id:guid}/count-up", CountUp)
            .WithName("CountStockUp")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem();
        group.MapPost("/parts/{id:guid}/count-down", CountDown)
            .WithName("CountStockDown")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem();
        group.MapPost("/parts/{id:guid}/write-off", WriteOff)
            .WithName("WriteOffStock")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem();
        group.MapGet("/parts/{id:guid}/movements", ListMovements)
            .WithName("GetStockMovements")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapGet("/stock/costs", ListStockWithCost)
            .WithName("GetStockWithCost")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration);
        group.MapGet("/reconciliation", Reconcile)
            .WithName("ReconcileStock")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration);
    }

    /// <summary>The shop's active parts or, with <paramref name="archived"/>, its archived ones, by SKU. It never has a cost.</summary>
    internal static async Task<Ok<List<PartResponse>>> ListParts(bool? archived, AppDbContext db, CancellationToken ct)
    {
        var onlyArchived = archived == true;
        var parts = await db.Parts.AsNoTracking()
            .Where(p => (p.ArchivedAt != null) == onlyArchived)
            .OrderBy(p => p.Sku).ThenBy(p => p.Id)
            .Take(ListLimits.ActiveParts)
            .ToListAsync(ct);
        return TypedResults.Ok(parts.Select(ToPart).ToList());
    }

    /// <summary>Stock quantities of every active part. Staff shape: no cost.</summary>
    internal static async Task<Ok<List<StockLevelResponse>>> ListStock(AppDbContext db, CancellationToken ct) =>
        TypedResults.Ok((await ReadStockAsync(db, ct)).Select(r => ToStaffLevel(r.Part, r.Balance)).ToList());

    internal static async Task<Ok<List<StockLevelResponse>>> ListLowStock(AppDbContext db, CancellationToken ct) =>
        TypedResults.Ok((await ReadStockAsync(db, ct))
            .Where(r => IsLow(r.Part, r.Balance))
            .Select(r => ToStaffLevel(r.Part, r.Balance)).ToList());

    /// <summary>Stock with value and average cost. Owner only.</summary>
    internal static async Task<Ok<List<OwnerStockLevelResponse>>> ListStockWithCost(AppDbContext db, CancellationToken ct) =>
        TypedResults.Ok((await ReadStockAsync(db, ct)).Select(r => ToOwnerLevel(r.Part, r.Balance)).ToList());

    /// <summary>Records a receipt. The response carries the stock level without any cost, so staff never see one (ADR 0027, R11).</summary>
    internal static async Task<Results<Ok<StockLevelResponse>, ValidationProblem, ProblemHttpResult>> Receive(
        ReceiveStockRequest request, InventoryCommands commands, ClaimsPrincipal user, CancellationToken ct)
    {
        var errors = StockErrors(request.SubmissionId, request.Quantity, request.UnitCost);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await commands.RecordAsync(
            ShelfChange.Receipt(request.SubmissionId, request.PartId, request.Quantity, request.UnitCost, UserId(user)), ct);
        if (!result.Succeeded)
        {
            return Refusal(result.Refusal!.Value);
        }

        var (part, balance) = result.Value;
        return TypedResults.Ok(ToStaffLevel(part, balance));
    }

    /// <summary>Adds a part. Owners only. A part has no price and no cost; the SKU is unique within the shop, ignoring case.</summary>
    internal static async Task<Results<Created<PartResponse>, ValidationProblem, ProblemHttpResult>> CreatePart(
        CreatePartRequest request, InventoryCommands commands, CancellationToken ct)
    {
        var errors = PartErrors(request.Name, request.ReorderLevel);
        if (!Part.IsValidSku(request.Sku))
        {
            errors["sku"] = ["Use 1-40 letters, digits or hyphens, starting with a letter or digit."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await commands.CreatePartAsync(request.Sku, request.Name, request.ReorderLevel, ct);
        if (!result.Succeeded)
        {
            return Refusal(result.Refusal!.Value);
        }

        var part = result.Value!;
        return TypedResults.Created($"/api/inventory/parts/{part.Id}", ToPart(part));
    }

    internal static async Task<Results<Ok<PartResponse>, ValidationProblem, ProblemHttpResult>> UpdatePart(
        Guid id, UpdatePartRequest request, InventoryCommands commands, CancellationToken ct)
    {
        var errors = PartErrors(request.Name, request.ReorderLevel);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await commands.UpdatePartAsync(id, request.Version, request.Name, request.ReorderLevel, ct);
        if (!result.Succeeded)
        {
            return Refusal(result.Refusal!.Value);
        }

        return TypedResults.Ok(ToPart(result.Value!));
    }

    internal static async Task<Results<Ok<PartResponse>, ProblemHttpResult>> ArchivePart(
        Guid id, InventoryCommands commands, CancellationToken ct)
    {
        var result = await commands.ArchivePartAsync(id, ct);
        if (!result.Succeeded)
        {
            return Refusal(result.Refusal!.Value);
        }

        return TypedResults.Ok(ToPart(result.Value!));
    }

    /// <summary>Restores the normal rules for an archived part (ADR 0027, R8). Owners only.</summary>
    internal static async Task<Results<Ok<PartResponse>, ProblemHttpResult>> UnarchivePart(
        Guid id, InventoryCommands commands, CancellationToken ct)
    {
        var result = await commands.UnarchivePartAsync(id, ct);
        if (!result.Succeeded)
        {
            return Refusal(result.Refusal!.Value);
        }

        return TypedResults.Ok(ToPart(result.Value!));
    }

    internal static Task<Results<Ok<OwnerStockLevelResponse>, ValidationProblem, ProblemHttpResult>> CountUp(
        Guid id, AdjustStockRequest request, InventoryCommands commands, ClaimsPrincipal user, CancellationToken ct) =>
        AdjustAsync(
            request, requireCost: true,
            reason => ShelfChange.CountUp(request.SubmissionId, id, request.Quantity, request.UnitCost!.Value, reason, UserId(user)), commands, ct);

    internal static Task<Results<Ok<OwnerStockLevelResponse>, ValidationProblem, ProblemHttpResult>> CountDown(
        Guid id, AdjustStockRequest request, InventoryCommands commands, ClaimsPrincipal user, CancellationToken ct) =>
        AdjustAsync(
            request, requireCost: false,
            reason => ShelfChange.CountDown(request.SubmissionId, id, request.Quantity, reason, UserId(user)), commands, ct);

    internal static Task<Results<Ok<OwnerStockLevelResponse>, ValidationProblem, ProblemHttpResult>> WriteOff(
        Guid id, AdjustStockRequest request, InventoryCommands commands, ClaimsPrincipal user, CancellationToken ct) =>
        AdjustAsync(
            request, requireCost: false,
            reason => ShelfChange.WriteOff(request.SubmissionId, id, request.Quantity, reason, UserId(user)), commands, ct);

    /// <summary>Checks the owner's entry, then records the change that <paramref name="change"/> makes of it and its trimmed reason.</summary>
    private static async Task<Results<Ok<OwnerStockLevelResponse>, ValidationProblem, ProblemHttpResult>> AdjustAsync(
        AdjustStockRequest request, bool requireCost, Func<string, ShelfChange> change, InventoryCommands commands, CancellationToken ct)
    {
        var errors = AdjustErrors(request, requireCost);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await commands.RecordAsync(change(request.Reason.Trim()), ct);
        if (!result.Succeeded)
        {
            return Refusal(result.Refusal!.Value);
        }

        var (part, balance) = result.Value;
        return TypedResults.Ok(ToOwnerLevel(part, balance));
    }

    /// <summary>The movement history of one part, newest first, with cost and with who made each change. Owner only.</summary>
    internal static async Task<Results<Ok<List<OwnerMovementResponse>>, ProblemHttpResult>> ListMovements(
        Guid id, AppDbContext db, IStaffDirectory staff, CancellationToken ct)
    {
        if (!await db.Parts.AnyAsync(p => p.Id == id, ct))
        {
            return Refusal(InventoryRefusal.NotFound);
        }

        var movements = await db.StockMovements.AsNoTracking()
            .Where(m => m.PartId == id)
            .OrderByDescending(m => m.OccurredAt).ThenByDescending(m => m.Id)
            .Take(200)
            .ToListAsync(ct);
        var emails = await staff.ReadEmailsAsync([.. movements.Select(m => m.ActorUserId).OfType<Guid>().Distinct()], ct);
        return TypedResults.Ok(movements.Select(m => new OwnerMovementResponse(
            m.Id, m.Kind.ToString(), m.Quantity, m.UnitCost, m.ValueDelta, m.ValueAfter, m.OnHandAfter, m.Reason, m.OccurredAt,
            m.ActorUserId is { } actor ? emails.GetValueOrDefault(actor) : null, m.WorkOrderId, m.ConsumptionId)).ToList());
    }

    /// <summary>
    /// Checks each balance, and each work order's record of what it needs, against the movements (ADR 0027, R9). Owner only.
    /// </summary>
    internal static async Task<Ok<ReconciliationResponse>> Reconcile(StockReconciliation reconciliation, CancellationToken ct) =>
        TypedResults.Ok(await reconciliation.CheckAsync(ct));

    private static async Task<List<(Part Part, StockBalance? Balance)>> ReadStockAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await (from p in db.Parts.AsNoTracking()
                          where p.ArchivedAt == null
                          join b in db.StockBalances.AsNoTracking() on p.Id equals b.PartId into balances
                          from b in balances.DefaultIfEmpty()
                          orderby p.Sku, p.Id
                          select new { Part = p, Balance = (StockBalance?)b })
            .Take(ListLimits.ActiveParts)
            .ToListAsync(ct);
        return rows.Select(r => (r.Part, (StockBalance?)r.Balance)).ToList();
    }

    private static bool IsLow(Part part, StockBalance? balance) =>
        part.ReorderLevel is { } level && (balance?.Available ?? 0) <= level;

    private static StockLevelResponse ToStaffLevel(Part part, StockBalance? balance) =>
        new(part.Id, part.Sku, part.Name, balance?.OnHand ?? 0, balance?.Reserved ?? 0, balance?.Available ?? 0, part.ReorderLevel,
            IsLow(part, balance));

    private static OwnerStockLevelResponse ToOwnerLevel(Part part, StockBalance? balance) =>
        new(part.Id, part.Sku, part.Name, balance?.OnHand ?? 0, balance?.Reserved ?? 0, balance?.Available ?? 0, part.ReorderLevel,
            IsLow(part, balance), balance?.Value ?? 0m, balance?.AverageCost ?? 0m);

    private static PartResponse ToPart(Part part) =>
        new(part.Id, part.Sku, part.Name, part.ReorderLevel, part.Version, part.IsArchived);

    private static Dictionary<string, string[]> PartErrors(string? name, int? reorderLevel)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Part.IsValidName(name))
        {
            errors["name"] = [$"Enter a name of 1-{Part.MaxNameLength} characters, on one line."];
        }

        if (reorderLevel is < 0)
        {
            errors["reorderLevel"] = ["Enter a reorder level of zero or more."];
        }

        return errors;
    }

    /// <summary>What is wrong with a quantity and, where there is one, a unit cost. The problem names the limits, never the amounts.</summary>
    private static Dictionary<string, string[]> StockErrors(Guid submissionId, int quantity, decimal? unitCost)
    {
        var errors = new Dictionary<string, string[]>();
        if (submissionId == Guid.Empty)
        {
            errors["submissionId"] = ["A submission ID is required."];
        }

        if (!StockLimits.IsQuantity(quantity))
        {
            errors["quantity"] = [$"Enter a quantity from 1 to {StockLimits.MaxOnHand}."];
        }

        if (unitCost is { } cost && !StockLimits.IsUnitCost(cost))
        {
            errors["unitCost"] = [$"Enter a unit cost from 0 to {StockLimits.MaxUnitCost}, with at most two decimals."];
        }

        return errors;
    }

    private static Dictionary<string, string[]> AdjustErrors(AdjustStockRequest request, bool requireCost)
    {
        var errors = StockErrors(request.SubmissionId, request.Quantity, request.UnitCost);
        if (!StockReason.IsValid(request.Reason))
        {
            errors["reason"] = [$"Enter a reason of 1-{StockReason.MaxLength} characters, on one line."];
        }

        if (requireCost && request.UnitCost is null)
        {
            errors["unitCost"] = ["Enter the unit cost of the stock found."];
        }

        return errors;
    }

    private static ProblemHttpResult Refusal(InventoryRefusal refusal) => refusal switch
    {
        InventoryRefusal.NotFound => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such part."),
        InventoryRefusal.Stale => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "The part changed since you opened it. Reload it and try again.",
            type: ProblemTypes.StaleEdit),
        InventoryRefusal.SkuTaken => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "This shop already has a part with that SKU.",
            type: ProblemTypes.SkuTaken),
        InventoryRefusal.PartArchived => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "This part is archived, so it takes no new stock.",
            type: ProblemTypes.PartArchived),
        InventoryRefusal.InsufficientStock => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "There is not enough stock on hand for that change.",
            type: ProblemTypes.InsufficientStock),
        InventoryRefusal.TooMuchStock => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: $"A part can have at most {StockLimits.MaxOnHand} units on hand."),
        InventoryRefusal.SubmissionReused => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "This entry was already saved with other details. Check the stock before you enter it again.",
            type: ProblemTypes.SubmissionReused),
        InventoryRefusal.ListFull => ListLimits.Reached("active parts", ListLimits.ActiveParts),
        _ => throw new ArgumentOutOfRangeException(nameof(refusal)),
    };

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
