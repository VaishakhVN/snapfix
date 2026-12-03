using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Modules.Shops;

public static class HoursEndpoints
{
    /// <summary>Maps onto the shop group, which already requires sign-in and a tenant.</summary>
    public static void MapHoursEndpoints(this RouteGroupBuilder shop)
    {
        shop.MapGet("/hours", GetWeeklyHours)
            .WithName("GetWeeklyHours")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
        shop.MapPut("/hours", UpdateWeeklyHours)
            .WithName("UpdateWeeklyHours")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    /// <summary>Returns the complete week, in order.</summary>
    internal static async Task<Results<Ok<WeeklyHoursResponse>, ProblemHttpResult>> GetWeeklyHours(
        AppDbContext db, ITenantContext tenant, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        // Two statements, one snapshot: a tenant GET runs in a Repeatable Read transaction.
        var schedule = await db.ShopSchedules.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (schedule is null)
        {
            return MissingHeader(tenant, loggers);
        }

        var periods = await db.OpeningPeriods.AsNoTracking()
            .OrderBy(p => p.Weekday).ThenBy(p => p.OpensMinute)
            .Select(p => new WeeklyPeriod(p.Weekday, p.OpensMinute, p.ClosesMinute))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new WeeklyHoursResponse(schedule.Version, periods));
    }

    /// <summary>
    /// Replaces the complete week. Owner only. The version must be the one the edit was based on.
    /// </summary>
    internal static async Task<Results<Ok<WeeklyHoursResponse>, ValidationProblem, ProblemHttpResult>> UpdateWeeklyHours(
        UpdateWeeklyHoursRequest request,
        AppDbContext db,
        ITenantContext tenant,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Check and advance the version first. This locks the header, so a competing save waits here and
        // re-evaluates the condition once this transaction commits or rolls back.
        var advanced = await db.ShopSchedules
            .Where(s => s.Version == request.Version)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, x => x.Version + 1), cancellationToken);
        if (advanced == 0)
        {
            return await db.ShopSchedules.AnyAsync(cancellationToken)
                ? TypedResults.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "The weekly hours were changed since you opened them.",
                    type: ProblemTypes.StaleEdit)
                : MissingHeader(tenant, loggers);
        }

        // Same transaction: if anything below fails, the version and the old week both come back.
        await db.OpeningPeriods.ExecuteDeleteAsync(cancellationToken);
        var periods = request.Periods.OrderBy(p => p.Weekday).ThenBy(p => p.OpensMinute).ToList();
        db.OpeningPeriods.AddRange(periods.Select(
            p => new OpeningPeriodRow(tenant.TenantId, p.Weekday, p.OpensMinute, p.ClosesMinute)));
        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Ok(new WeeklyHoursResponse(request.Version + 1, periods));
    }

    private static Dictionary<string, string[]> Validate(UpdateWeeklyHoursRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Version < 1)
        {
            errors["version"] = ["The version must be a positive whole number."];
        }

        // JSON can still carry null here, whatever the C# annotation says.
        var problems = request.Periods is null ? ["Periods are required."] : WeeklyHoursRules.Problems(request.Periods);
        if (problems.Count > 0)
        {
            errors["periods"] = [.. problems];
        }

        return errors;
    }

    private static ProblemHttpResult MissingHeader(ITenantContext tenant, ILoggerFactory loggers)
    {
        loggers.CreateLogger(typeof(HoursEndpoints)).LogError("Shop {TenantId} has no schedule header.", tenant.TenantId);
        return TypedResults.Problem(
            statusCode: StatusCodes.Status500InternalServerError,
            title: "This shop's schedule is not set up correctly.",
            type: ProblemTypes.ShopConfiguration);
    }
}
