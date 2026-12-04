using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using NodaTime;
using NodaTime.Text;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;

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
    /// Returns when a service could be performed, from hours, closures, duration and confirmed
    /// appointments. Proposals that staff have not confirmed do not count.
    /// </summary>
    internal static async Task<Results<Ok<AvailabilityResponse>, ValidationProblem, ProblemHttpResult>> GetAvailability(
        Guid? serviceId,
        [Description("First shop-local date (YYYY-MM-DD), inclusive. Give both dates or neither; neither means 7 dates from today.")]
        string? from,
        [Description("Last shop-local date (YYYY-MM-DD), inclusive, at most 14 dates in all.")]
        string? to,
        ShopCalendar calendar,
        ITenantContext tenant,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        var errors = Validate(serviceId, from, to, out var requested);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        CalendarView? view;
        IReadOnlyList<Slot> slots;
        LocalDate first, last, bookableFrom, bookableTo;
        try
        {
            view = await calendar.ReadAsync(serviceId!.Value, cancellationToken);
            if (view is null)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Service not found.");
            }

            (bookableFrom, bookableTo) = SlotPolicy.Default.BookableDates(view.Now, view.Zone);
            (first, last) = requested ?? (bookableFrom, bookableFrom.PlusDays(DefaultDates - 1));
            slots = view.Slots(first, last);
        }
        catch (ShopConfigurationFaultException fault)
        {
            return ConfigurationFault(fault.Message, tenant, loggers);
        }

        var zone = view.Zone;
        return TypedResults.Ok(new AvailabilityResponse(
            serviceId.Value,
            zone.Id,
            first.ToDateOnly(),
            last.ToDateOnly(),
            bookableFrom.ToDateOnly(),
            bookableTo.ToDateOnly(),
            [.. slots.Select(s => new AvailableSlot(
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

    internal static ProblemHttpResult ConfigurationFault(string reason, ITenantContext tenant, ILoggerFactory loggers)
    {
        loggers.CreateLogger(typeof(AvailabilityEndpoints)).LogError(
            "Availability for shop {TenantId} cannot be calculated: {Reason}.", tenant.TenantId, reason);
        return TypedResults.Problem(
            statusCode: StatusCodes.Status500InternalServerError,
            title: "Availability cannot be calculated because this shop's configuration is faulty.",
            type: ProblemTypes.ShopConfiguration);
    }
}
