using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.Shops.Domain;
using SnapFix.Api.Modules.Shops.Persistence;

namespace SnapFix.Api.Modules.Shops;

public static class ShopEndpoints
{
    public static RouteGroupBuilder MapShopEndpoints(this RouteGroupBuilder api)
    {
        var shop = api.MapGroup("/shop")
            .WithTags("Shop")
            .RequireAuthorization()
            .RequireTenant();

        shop.MapGet("/", GetCurrentShop)
            .WithName("GetCurrentShop")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        shop.MapPut("/", UpdateCurrentShop)
            .WithName("UpdateCurrentShop")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        shop.MapHoursEndpoints();
        shop.MapClosureEndpoints();
        shop.MapServiceEndpoints();
        return shop;
    }

    /// <summary>Returns the signed-in user's shop. The tenant comes from the auth cookie, never from input.</summary>
    internal static async Task<Results<Ok<ShopResponse>, ProblemHttpResult>> GetCurrentShop(
        AppDbContext db, CancellationToken cancellationToken)
    {
        var shop = await db.ShopProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);

        return shop is null ? NotFound() : TypedResults.Ok(ToResponse(shop));
    }

    /// <summary>
    /// Replaces the shop's profile. Owner only. The version must be the one the edit was based on.
    /// </summary>
    internal static async Task<Results<Ok<ShopResponse>, ValidationProblem, ProblemHttpResult>> UpdateCurrentShop(
        UpdateShopRequest request, AppDbContext db, CancellationToken cancellationToken)
    {
        var errors = ShopProfileRules.Validate(
            request.Name, request.TimeZone, request.Currency, request.Locale, request.Capacity);
        if (request.Version < 1)
        {
            errors["version"] = ["The version must be a positive whole number."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var shop = await db.ShopProfiles.SingleOrDefaultAsync(cancellationToken);
        if (shop is null)
        {
            return NotFound();
        }

        if (shop.Version != request.Version)
        {
            return StaleEdit();
        }

        shop.Update(request.Name, request.TimeZone, request.Currency, request.Locale, request.Capacity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another save committed between the read above and this update.
            return StaleEdit();
        }
        catch (DbUpdateException error) when (ShopCurrencyConstraint.IsViolatedBy(error.InnerException))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The currency cannot change while services have prices.",
                detail: "Remove the price from every service, including free ones, then change the currency.",
                type: ProblemTypes.CurrencyInUse);
        }

        return TypedResults.Ok(ToResponse(shop));
    }

    private static ShopResponse ToResponse(ShopProfile shop) => new(
        shop.TenantId, shop.Name, shop.TimeZone, shop.Currency, shop.Locale, shop.Capacity, shop.Version);

    private static ProblemHttpResult NotFound() =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Shop profile not found.");

    private static ProblemHttpResult StaleEdit() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The shop profile was changed since you opened it.",
        type: ProblemTypes.StaleEdit);
}
