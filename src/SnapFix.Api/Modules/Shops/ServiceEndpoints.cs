using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.Shops.Domain;
using SnapFix.Api.Modules.Shops.Persistence;

namespace SnapFix.Api.Modules.Shops;

public static class ServiceEndpoints
{
    /// <summary>Maps onto the shop group, which already requires sign-in and a tenant.</summary>
    public static void MapServiceEndpoints(this RouteGroupBuilder shop)
    {
        var services = shop.MapGroup("/services")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        services.MapGet("/", GetServices).WithName("GetServices");
        services.MapPost("/", CreateService)
            .WithName("CreateService")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        services.MapPut("/{id:guid}", UpdateService)
            .WithName("UpdateService")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        services.MapDelete("/{id:guid}", DeleteService)
            .WithName("DeleteService")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>Returns every service that is not archived, by name.</summary>
    internal static async Task<Ok<List<ServiceResponse>>> GetServices(AppDbContext db, CancellationToken cancellationToken)
    {
        var services = await Active(db).AsNoTracking()
            .OrderBy(s => s.Name).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(services.Select(s => ToResponse(
            s.Id, s.Version, s.Name, s.DurationMinutes, ToPrice(s))).ToList());
    }

    /// <summary>Adds a service. Owner only.</summary>
    internal static async Task<Results<Created<ServiceResponse>, ValidationProblem, ProblemHttpResult>> CreateService(
        CreateServiceRequest request, AppDbContext db, ITenantContext tenant, CancellationToken cancellationToken)
    {
        var errors = ServiceRules.Validate(
            request.Name, request.DurationMinutes, request.PriceMin, request.PriceMax, request.Currency, out var price);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (price is not null && await CheckCurrencyAsync(price, db, cancellationToken) is { } problem)
        {
            return problem;
        }

        await ListLimits.LockAsync(db, tenant.TenantId, "services", cancellationToken);
        if (await Active(db).CountAsync(cancellationToken) >= ListLimits.ActiveServices)
        {
            return ListLimits.Reached("active services", ListLimits.ActiveServices);
        }

        var service = ShopService.Create(tenant.TenantId, request.Name, request.DurationMinutes, price);
        db.ShopServices.Add(service);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (ShopCurrencyConstraint.IsViolatedBy(error.InnerException))
        {
            return CurrencyChanged();
        }

        return TypedResults.Created(
            $"/api/shop/services/{service.Id}",
            ToResponse(service.Id, service.Version, service.Name, service.DurationMinutes, price));
    }

    /// <summary>Replaces one service. Owner only. The version must be the one the edit was based on.</summary>
    internal static async Task<Results<Ok<ServiceResponse>, ValidationProblem, ProblemHttpResult>> UpdateService(
        Guid id, UpdateServiceRequest request, AppDbContext db, CancellationToken cancellationToken)
    {
        var errors = ServiceRules.Validate(
            request.Name, request.DurationMinutes, request.PriceMin, request.PriceMax, request.Currency, out var price);
        AddVersionError(errors, request.Version);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Missing and stale are reported before a currency conflict.
        if (!await Active(db).AnyAsync(s => s.Id == id && s.Version == request.Version, cancellationToken))
        {
            return await MissingOrStaleAsync(id, db, cancellationToken);
        }

        if (price is not null && await CheckCurrencyAsync(price, db, cancellationToken) is { } problem)
        {
            return problem;
        }

        var name = request.Name.Trim();
        var (min, max, currency) = (price?.Min, price?.Max, price?.Currency);
        int updated;
        try
        {
            // One conditional statement: a competing save makes this wait and then re-check the version.
            updated = await Active(db)
                .Where(s => s.Id == id && s.Version == request.Version)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(x => x.Name, name)
                        .SetProperty(x => x.DurationMinutes, request.DurationMinutes)
                        .SetProperty(x => x.PriceMin, min)
                        .SetProperty(x => x.PriceMax, max)
                        .SetProperty(x => x.PriceCurrency, currency)
                        .SetProperty(x => x.Version, x => x.Version + 1),
                    cancellationToken);
        }
        catch (PostgresException error) when (ShopCurrencyConstraint.IsViolatedBy(error))
        {
            return CurrencyChanged();
        }

        return updated == 0
            ? await MissingOrStaleAsync(id, db, cancellationToken)
            : TypedResults.Ok(ToResponse(id, request.Version + 1, name, request.DurationMinutes, price));
    }

    /// <summary>Archives one service and clears its price. Owner only. It cannot be restored; bookings keep what they recorded.</summary>
    internal static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> DeleteService(
        Guid id, int? version, AppDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        AddVersionError(errors, version);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = time.GetUtcNow();
        var archived = await Active(db)
            .Where(s => s.Id == id && s.Version == version)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.ArchivedAt, now)
                    .SetProperty(x => x.PriceMin, (decimal?)null)
                    .SetProperty(x => x.PriceMax, (decimal?)null)
                    .SetProperty(x => x.PriceCurrency, (string?)null)
                    .SetProperty(x => x.Version, x => x.Version + 1),
                cancellationToken);

        return archived == 0 ? await MissingOrStaleAsync(id, db, cancellationToken) : TypedResults.NoContent();
    }

    /// <summary>An archived service is treated as missing everywhere but in the bookings that refer to it.</summary>
    private static IQueryable<ShopService> Active(AppDbContext db) => db.ShopServices.Where(s => s.ArchivedAt == null);

    /// <summary>
    /// The currency the owner saw must be the shop's. The write then uses that verified value, and the
    /// foreign key refuses it if the shop's currency changes before this transaction commits.
    /// </summary>
    private static async Task<ProblemHttpResult?> CheckCurrencyAsync(
        ServicePrice price, AppDbContext db, CancellationToken cancellationToken)
    {
        var shopCurrency = await db.ShopProfiles.Select(p => p.Currency).SingleOrDefaultAsync(cancellationToken);
        return shopCurrency is null
            ? TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Shop profile not found.")
            : shopCurrency == price.Currency ? null : CurrencyChanged();
    }

    private static void AddVersionError(Dictionary<string, string[]> errors, int? version)
    {
        if (version is null or < 1)
        {
            errors["version"] = ["The version must be a positive whole number."];
        }
    }

    /// <summary>Another shop's service looks exactly like one that does not exist.</summary>
    private static async Task<ProblemHttpResult> MissingOrStaleAsync(
        Guid id, AppDbContext db, CancellationToken cancellationToken) =>
        await Active(db).AnyAsync(s => s.Id == id, cancellationToken)
            ? TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The service was changed since you opened it.",
                type: ProblemTypes.StaleEdit)
            : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Service not found.");

    private static ProblemHttpResult CurrencyChanged() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The shop's currency changed.",
        detail: "Reload the shop, check the prices in its current currency, and save again.",
        type: ProblemTypes.CurrencyChanged);

    private static ServicePrice? ToPrice(ShopService service) =>
        service is { PriceMin: { } min, PriceMax: { } max, PriceCurrency: { } currency }
            ? new ServicePrice(min, max, currency)
            : null;

    private static ServiceResponse ToResponse(Guid id, int version, string name, int durationMinutes, ServicePrice? price) =>
        new(
            id,
            version,
            name,
            durationMinutes,
            price is null ? null : ServiceRules.Format(price.Min, price.Currency),
            price is null ? null : ServiceRules.Format(price.Max, price.Currency),
            price?.Currency);
}
