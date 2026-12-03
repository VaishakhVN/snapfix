using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using NodaTime;
using NodaTime.Text;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling;

public static class AvailabilityEndpoints
{
    public const int DefaultDates = 7;
    public const int MaxDates = 14;

    public static void MapAvailabilityEndpoints(this RouteGroupBuilder api)
    {
        api.MapGroup("/availability")
            .WithTags("Availability")
            .RequireAuthorization()
            .RequireTenant()
            .MapGet("/", GetAvailability)
            .WithName("GetAvailability")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    /// <summary>
    /// Returns when a service could be performed, from hours, closures and duration. It does not account
    /// for bookings.
    /// </summary>
    internal static async Task<Results<Ok<AvailabilityResponse>, ValidationProblem, ProblemHttpResult>> GetAvailability(
        Guid? serviceId,
        [Description("First shop-local date (YYYY-MM-DD), inclusive. Give both dates or neither; neither means 7 dates from today.")]
        string? from,
        [Description("Last shop-local date (YYYY-MM-DD), inclusive, at most 14 dates in all.")]
        string? to,
        IShopConfigurationReader shops,
        IClock clock,
        ITenantContext tenant,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        var errors = Validate(serviceId, from, to, out var requested);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Read once, so the whole answer is about one moment.
        var now = clock.GetCurrentInstant();

        // Today in any zone is at most a day behind UTC, so nothing that ends earlier can matter.
        var closuresFrom = now.InUtc().Date.PlusDays(-1).ToDateOnly();
        var shop = await shops.ReadAsync(serviceId!.Value, closuresFrom, cancellationToken);
        if (shop.ServiceMinutes is not { } serviceMinutes)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Service not found.");
        }

        if (shop is not { Profile: { } profile, Hours: { } hours })
        {
            return ConfigurationFault("the profile or schedule header is missing", tenant, loggers);
        }

        // Never falls back to another zone: that would invent availability.
        if (!DateTimeZoneProviders.Tzdb.Ids.Contains(profile.TimeZone))
        {
            return ConfigurationFault($"the time zone '{profile.TimeZone}' is unknown", tenant, loggers);
        }

        var zone = DateTimeZoneProviders.Tzdb[profile.TimeZone];
        var policy = SlotPolicy.Milestone2;
        var (bookableFrom, bookableTo) = policy.BookableDates(now, zone);
        var (first, last) = requested ?? (bookableFrom, bookableFrom.PlusDays(DefaultDates - 1));

        SlotRequest request;
        try
        {
            request = new SlotRequest
            {
                Zone = zone,
                Hours = WeeklyHours.Create(hours.Select(
                    p => new OpeningPeriod((IsoDayOfWeek)p.Weekday, p.OpensMinute, p.ClosesMinute))),
                Closures = [.. shop.Closures.Select(ToClosure)],
                ServiceMinutes = serviceMinutes,
                Capacity = profile.Capacity,
                Occupied = [], // Nothing occupies a bench until appointments exist (Milestone 4).
                Now = now,
                From = first,
                To = last,
                Policy = policy,
            };
        }
        catch (ArgumentException error)
        {
            return ConfigurationFault(error.Message, tenant, loggers);
        }

        return TypedResults.Ok(new AvailabilityResponse(
            serviceId.Value,
            profile.TimeZone,
            first.ToDateOnly(),
            last.ToDateOnly(),
            bookableFrom.ToDateOnly(),
            bookableTo.ToDateOnly(),
            [.. SlotGenerator.Generate(request).Select(s => new AvailableSlot(
                s.Start.ToDateTimeOffset(),
                s.End.ToDateTimeOffset(),
                IsAmbiguous(s.Start, zone),
                IsAmbiguous(s.End, zone)))]));
    }

    /// <summary>Whether this local time happens twice, even if the other occurrence is not offered.</summary>
    private static bool IsAmbiguous(OffsetDateTime time, DateTimeZone zone) =>
        zone.MapLocal(time.LocalDateTime).Count > 1;

    private static Dictionary<string, string[]> Validate(
        Guid? serviceId, string? from, string? to, out (LocalDate First, LocalDate Last)? requested)
    {
        requested = null;
        var errors = new Dictionary<string, string[]>();
        if (serviceId is null)
        {
            errors["serviceId"] = ["Choose a service."];
        }

        if (from is null && to is null)
        {
            return errors;
        }

        var first = ParseDate(from, "from", errors);
        var last = ParseDate(to, "to", errors);
        if (first is { } start && last is { } end)
        {
            if (end < start)
            {
                errors["to"] = ["The last date must not be before the first."];
            }
            else if (Period.DaysBetween(start, end) >= MaxDates)
            {
                errors["to"] = [$"Ask for at most {MaxDates} dates at a time."];
            }
            else
            {
                requested = (start, end);
            }
        }

        return errors;
    }

    private static LocalDate? ParseDate(string? text, string field, Dictionary<string, string[]> errors)
    {
        // Years outside 1-9999 parse in NodaTime but do not fit the response.
        if (text is not null
            && LocalDatePattern.Iso.Parse(text).TryGetValue(default, out var date)
            && date.Year is >= 1 and <= 9999)
        {
            return date;
        }

        errors[field] = ["Give both dates as YYYY-MM-DD, or neither."];
        return null;
    }

    private static Closure ToClosure(ClosurePeriod closure) =>
        closure is { StartMinute: { } start, EndMinute: { } end }
            ? Closure.Partial(LocalDate.FromDateOnly(closure.FirstDate), start, end)
            : Closure.AllDay(LocalDate.FromDateOnly(closure.FirstDate), LocalDate.FromDateOnly(closure.LastDate));

    private static ProblemHttpResult ConfigurationFault(string reason, ITenantContext tenant, ILoggerFactory loggers)
    {
        loggers.CreateLogger(typeof(AvailabilityEndpoints)).LogError(
            "Availability for shop {TenantId} cannot be calculated: {Reason}.", tenant.TenantId, reason);
        return TypedResults.Problem(
            statusCode: StatusCodes.Status500InternalServerError,
            title: "Availability cannot be calculated because this shop's configuration is faulty.",
            type: ProblemTypes.ShopConfiguration);
    }
}
