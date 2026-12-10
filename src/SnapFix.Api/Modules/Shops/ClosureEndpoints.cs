using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Modules.Shops;

public static class ClosureEndpoints
{
    /// <summary>Maps onto the shop group, which already requires sign-in and a tenant.</summary>
    public static void MapClosureEndpoints(this RouteGroupBuilder shop)
    {
        var closures = shop.MapGroup("/closures")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        closures.MapGet("/", GetClosures).WithName("GetClosures");
        closures.MapPost("/", CreateClosure)
            .WithName("CreateClosure")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status409Conflict);
        closures.MapPut("/{id:guid}", UpdateClosure)
            .WithName("UpdateClosure")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        closures.MapDelete("/{id:guid}", DeleteClosure)
            .WithName("DeleteClosure")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>Returns every closure as entered, earliest first.</summary>
    /// <summary>Upcoming closures, and those of the last 90 days (ADR 0021).</summary>
    internal static async Task<Ok<List<ClosureResponse>>> GetClosures(
        AppDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        var since = Today(time).AddDays(-ListLimits.PastClosureDays);
        return TypedResults.Ok(await db.ShopClosures.AsNoTracking()
            .Where(c => c.LastDate >= since)
            .OrderBy(c => c.FirstDate).ThenBy(c => c.StartMinute ?? 0).ThenBy(c => c.Id)
            .Select(c => new ClosureResponse(
                c.Id, c.Version, c.FirstDate, c.LastDate, c.StartMinute, c.EndMinute, c.Reason))
            .ToListAsync(cancellationToken));
    }

    /// <summary>Adds a closure. Owner only. It may overlap others.</summary>
    internal static async Task<Results<Created<ClosureResponse>, ValidationProblem, ProblemHttpResult>> CreateClosure(
        CreateClosureRequest request, AppDbContext db, ITenantContext tenant, TimeProvider time, ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var errors = ClosureRules.Validate(
            request.FirstDate, request.LastDate, request.StartMinute, request.EndMinute, request.Reason);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var closure = ShopClosure.Create(
            tenant.TenantId, request.FirstDate, request.LastDate, request.StartMinute, request.EndMinute, request.Reason);
        await WaitForBookingsAsync(db, tenant, cancellationToken);
        if (await IsFullAsync(db, tenant, time, request.LastDate, null, cancellationToken))
        {
            return Full();
        }

        db.ShopClosures.Add(closure);
        db.ClosureChanges.Add(ClosureChange.Record(
            tenant.TenantId, closure.Id, ClosureChangeAction.Created, ActorId(user), time.GetUtcNow(),
            before: null, after: ClosureValues.Of(closure)));
        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Created(
            $"/api/shop/closures/{closure.Id}",
            new ClosureResponse(
                closure.Id, closure.Version, closure.FirstDate, closure.LastDate,
                closure.StartMinute, closure.EndMinute, closure.Reason));
    }

    /// <summary>Replaces one closure. Owner only. The version must be the one the edit was based on.</summary>
    internal static async Task<Results<Ok<ClosureResponse>, ValidationProblem, ProblemHttpResult>> UpdateClosure(
        Guid id, UpdateClosureRequest request, AppDbContext db, ITenantContext tenant, TimeProvider time,
        ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var errors = ClosureRules.Validate(
            request.FirstDate, request.LastDate, request.StartMinute, request.EndMinute, request.Reason);
        AddVersionError(errors, request.Version);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await WaitForBookingsAsync(db, tenant, cancellationToken);
        if (await IsFullAsync(db, tenant, time, request.LastDate, id, cancellationToken))
        {
            return Full();
        }

        // The lock makes a competing save wait, and then the version is checked again.
        var before = await LockCurrentAsync(db, id, request.Version, cancellationToken);
        if (before is null)
        {
            return await MissingOrStaleAsync(id, db, cancellationToken);
        }

        var reason = ClosureRules.NormalizeReason(request.Reason);
        var updated = await db.ShopClosures
            .Where(c => c.Id == id && c.Version == request.Version)
            .ExecuteUpdateAsync(
                c => c.SetProperty(x => x.FirstDate, request.FirstDate)
                    .SetProperty(x => x.LastDate, request.LastDate)
                    .SetProperty(x => x.StartMinute, request.StartMinute)
                    .SetProperty(x => x.EndMinute, request.EndMinute)
                    .SetProperty(x => x.Reason, reason)
                    .SetProperty(x => x.Version, x => x.Version + 1),
                cancellationToken);
        if (updated != 1)
        {
            throw new InvalidOperationException("A locked closure was not updated.");
        }

        var after = new ClosureValues(request.FirstDate, request.LastDate, request.StartMinute, request.EndMinute, reason);
        db.ClosureChanges.Add(ClosureChange.Record(
            tenant.TenantId, id, ClosureChangeAction.Updated, ActorId(user), time.GetUtcNow(), before, after));
        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Ok(new ClosureResponse(
            id, request.Version + 1, request.FirstDate, request.LastDate, request.StartMinute, request.EndMinute, reason));
    }

    /// <summary>Permanently removes one closure. Owner only. Other closures stay in force.</summary>
    internal static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> DeleteClosure(
        Guid id, int? version, AppDbContext db, ITenantContext tenant, TimeProvider time, ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        AddVersionError(errors, version);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await WaitForBookingsAsync(db, tenant, cancellationToken);
        var before = await LockCurrentAsync(db, id, version!.Value, cancellationToken);
        if (before is null)
        {
            return await MissingOrStaleAsync(id, db, cancellationToken);
        }

        var deleted = await db.ShopClosures
            .Where(c => c.Id == id && c.Version == version)
            .ExecuteDeleteAsync(cancellationToken);
        if (deleted != 1)
        {
            throw new InvalidOperationException("A locked closure was not deleted.");
        }

        db.ClosureChanges.Add(ClosureChange.Record(
            tenant.TenantId, id, ClosureChangeAction.Deleted, ActorId(user), time.GetUtcNow(), before, after: null));
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>Locks the closure at this version and returns its values, or null if it is missing or stale.</summary>
    private static async Task<ClosureValues?> LockCurrentAsync(
        AppDbContext db, Guid id, int version, CancellationToken cancellationToken)
    {
        var row = await db.ShopClosures
            .FromSql($"SELECT * FROM closures WHERE id = {id} AND version = {version} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : ClosureValues.Of(row);
    }

    private static Guid ActorId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(-1);

    /// <summary>Whether an upcoming closure would be one too many. Past ones never count. <paramref name="except"/> is being edited.</summary>
    private static async Task<bool> IsFullAsync(
        AppDbContext db, ITenantContext tenant, TimeProvider time, DateOnly lastDate, Guid? except,
        CancellationToken cancellationToken)
    {
        var today = Today(time);
        if (lastDate < today)
        {
            return false;
        }

        await ListLimits.LockAsync(db, tenant.TenantId, "closures", cancellationToken);
        return await db.ShopClosures.CountAsync(c => c.LastDate >= today && c.Id != except, cancellationToken)
            >= ListLimits.UpcomingClosures;
    }

    private static ProblemHttpResult Full() => ListLimits.Reached("upcoming closures", ListLimits.UpcomingClosures);

    /// <summary>A booking in progress has read the closures, so a save must come before or after it (ADR 0006).</summary>
    private static Task<int> WaitForBookingsAsync(
        AppDbContext db, ITenantContext tenant, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM shop_schedules WHERE tenant_id = {tenant.TenantId} FOR SHARE", cancellationToken);

    private static void AddVersionError(Dictionary<string, string[]> errors, int? version)
    {
        if (version is null or < 1)
        {
            errors["version"] = ["The version must be a positive whole number."];
        }
    }

    /// <summary>Another shop's closure looks exactly like one that does not exist.</summary>
    private static async Task<ProblemHttpResult> MissingOrStaleAsync(
        Guid id, AppDbContext db, CancellationToken cancellationToken) =>
        await db.ShopClosures.AnyAsync(c => c.Id == id, cancellationToken)
            ? TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The closure was changed since you opened it.",
                type: ProblemTypes.StaleEdit)
            : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Closure not found.");
}
