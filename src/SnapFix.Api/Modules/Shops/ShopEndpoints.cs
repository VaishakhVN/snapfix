using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Shops;

public static class ShopEndpoints
{
    public static RouteGroupBuilder MapShopEndpoints(this RouteGroupBuilder api)
    {
        var shop = api.MapGroup("/shop")
            .WithTags("Shop")
            .RequireAuthorization()
            .AddEndpointFilter<TenantUnitOfWorkFilter>();

        shop.MapGet("/", GetCurrentShop)
            .WithName("GetCurrentShop")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return shop;
    }

    /// <summary>Returns the signed-in user's shop. The tenant comes from the auth cookie, never from input.</summary>
    internal static async Task<Results<Ok<ShopResponse>, ProblemHttpResult>> GetCurrentShop(
        AppDbContext db, CancellationToken cancellationToken)
    {
        var shop = await db.ShopProfiles
            .AsNoTracking()
            .Select(p => new ShopResponse(p.TenantId, p.Name, p.TimeZone, p.Currency, p.Locale))
            .SingleOrDefaultAsync(cancellationToken);

        return shop is null
            ? TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Shop profile not found.")
            : TypedResults.Ok(shop);
    }
}
