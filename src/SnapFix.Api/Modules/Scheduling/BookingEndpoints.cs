using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling;

/// <summary>Proposals and appointments, for owners and staff alike.</summary>
public static class BookingEndpoints
{
    public const int MaxProposals = 100;
    public const int MaxAppointments = 200;

    public static void MapBookingEndpoints(this RouteGroupBuilder api)
    {
        var bookings = api.MapGroup("")
            .WithTags("Bookings")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        bookings.MapGet("/proposals", GetProposals).WithName("GetProposals");
        bookings.MapPost("/proposals/{id:guid}/confirm", Confirm)
            .WithName("ConfirmProposal")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
        bookings.MapPost("/proposals/{id:guid}/reject", Reject)
            .WithName("RejectProposal")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        bookings.MapGet("/appointments", GetAppointments)
            .WithName("GetAppointments")
            .ProducesProblem(StatusCodes.Status500InternalServerError);
        bookings.MapPost("/appointments/{id:guid}/cancel", Cancel)
            .WithName("CancelAppointment")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>Returns the proposals that staff have not decided, oldest first: the shop's, or one conversation's.</summary>
    internal static async Task<Ok<ProposalList>> GetProposals(
        Guid? conversationId,
        AppDbContext db,
        IBookingConversations conversations,
        IShopConfigurationReader shops,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var rows = await db.Set<AppointmentProposal>().AsNoTracking()
            .Where(p => p.Status == ProposalStatus.PendingStaffReview
                && (conversationId == null || p.ConversationId == conversationId))
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Take(MaxProposals + 1)
            .ToListAsync(cancellationToken);
        var page = rows.Take(MaxProposals).ToList();
        var contacts = await conversations.ReadContactsAsync([.. page.Select(p => p.ConversationId)], cancellationToken);
        var services = await shops.ReadServicesAsync([.. page.Select(p => p.ServiceId).Distinct()], cancellationToken);

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new ProposalList(
            [.. page.Select(p => new ProposalResponse(
                p.Id,
                p.ConversationId,
                contacts[p.ConversationId].Address,
                contacts[p.ConversationId].IsOptedOut,
                p.ServiceId,
                p.Time.ToInterval(),
                ToTerms(p.Terms),
                services.TryGetValue(p.ServiceId, out var current) ? ToTerms(current) : null,
                p.CreatedAt))],
            rows.Count > page.Count));
    }

    /// <summary>Books what staff selected, and queues its confirmation. Confirming the same again returns the original.</summary>
    internal static async Task<Results<Created<ConfirmProposalResponse>, Ok<ConfirmProposalResponse>, ValidationProblem, ProblemHttpResult>> Confirm(
        Guid id,
        ConfirmProposalRequest request,
        ConfirmProposal command,
        ITenantContext tenant,
        ILoggerFactory loggers,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (!TryReadTerms(request.Terms, out var terms))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["terms"] = ["The service's terms as shown are required, with both amounts and a currency or none of them."],
            });
        }

        ConfirmResult result;
        try
        {
            result = await command.HandleAsync(
                id,
                new StaffSelection(
                    request.ServiceId, request.StartsAt, request.EndsAt, terms, request.AcceptsChanges, request.AcknowledgesNoMessage),
                UserId(user),
                cancellationToken);
        }
        catch (ShopConfigurationFaultException fault)
        {
            return AvailabilityEndpoints.ConfigurationFault(fault.Message, tenant, loggers);
        }

        return result.Outcome switch
        {
            ConfirmOutcome.Confirmed => TypedResults.Created((string?)null, ToResponse(result)),
            ConfirmOutcome.Repeated => TypedResults.Ok(ToResponse(result)),
            ConfirmOutcome.UnknownProposal => NotFound("Proposal not found."),
            ConfirmOutcome.AlreadyDecided => Decided(),
            ConfirmOutcome.ServiceUnavailable => Conflict(
                ProblemTypes.ServiceUnavailable, "This service is not offered any more. Select another."),
            ConfirmOutcome.SlotUnavailable => Conflict(
                ProblemTypes.SlotUnavailable, "This time is not available any more. Select another."),
            ConfirmOutcome.TermsChanged => Conflict(
                ProblemTypes.TermsChanged, "The service has changed since it was shown.", result.CurrentTerms),
            ConfirmOutcome.ChangesNotAccepted => Conflict(
                ProblemTypes.ChangesNotAccepted, "This differs from what the customer saw.", result.CurrentTerms),
            ConfirmOutcome.OptedOut => Conflict(
                ProblemTypes.ContactOptedOut, "The customer has opted out of messages, so no confirmation can be sent."),
            _ => throw new InvalidOperationException($"Unexpected outcome {result.Outcome}."),
        };
    }

    /// <summary>Turns a proposal down. No message is sent. Repeating it changes nothing.</summary>
    internal static async Task<Results<NoContent, ProblemHttpResult>> Reject(
        Guid id, RejectProposal command, ClaimsPrincipal user, CancellationToken cancellationToken) =>
        await command.HandleAsync(id, UserId(user), cancellationToken) switch
        {
            RejectOutcome.Rejected or RejectOutcome.Repeated => TypedResults.NoContent(),
            RejectOutcome.UnknownProposal => NotFound("Proposal not found."),
            _ => Decided(),
        };

    /// <summary>
    /// Returns the confirmed appointments that have not ended, earliest first, with what changed since: the shop's, or one
    /// conversation's.
    /// </summary>
    internal static async Task<Results<Ok<AppointmentList>, ProblemHttpResult>> GetAppointments(
        Guid? conversationId,
        AppDbContext db,
        ShopCalendar calendar,
        IBookingConversations conversations,
        IShopConfigurationReader shops,
        ITenantContext tenant,
        ILoggerFactory loggers,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        ShopView shop;
        try
        {
            shop = await calendar.ReadShopAsync(cancellationToken);
        }
        catch (ShopConfigurationFaultException fault)
        {
            return AvailabilityEndpoints.ConfigurationFault(fault.Message, tenant, loggers);
        }

        var now = shop.Now.ToDateTimeOffset();
        var rows = await db.Set<Appointment>().AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Confirmed && a.Time.EndsAt > now
                && (conversationId == null || a.ConversationId == conversationId))
            .OrderBy(a => a.Time.StartsAt).ThenBy(a => a.Id)
            .Take(MaxAppointments + 1)
            .ToListAsync(cancellationToken);
        var page = rows.Take(MaxAppointments).ToList();
        var contacts = await conversations.ReadContactsAsync([.. page.Select(a => a.ConversationId).Distinct()], cancellationToken);
        var services = await shops.ReadServicesAsync([.. page.Select(a => a.ServiceId).Distinct()], cancellationToken);
        var confirmations = await conversations.ReadConfirmationsAsync([.. page.Select(a => a.Id)], cancellationToken);

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new AppointmentList(
            [.. page.Select(a => new AppointmentResponse(
                a.Id,
                a.ConversationId,
                contacts[a.ConversationId].Address,
                a.ServiceId,
                a.Time.ToInterval(),
                ToTerms(a.Terms),
                confirmations.GetValueOrDefault(a.Id, ConfirmationDelivery.None).ToString(),
                Warnings(a, shop, services.GetValueOrDefault(a.ServiceId))))],
            rows.Count > page.Count));
    }

    /// <summary>Cancels an appointment and frees its bench. No message is sent. Repeating it changes nothing.</summary>
    internal static async Task<Results<Ok<CancelAppointmentResponse>, ProblemHttpResult>> Cancel(
        Guid id, CancelAppointment command, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var result = await command.HandleAsync(id, UserId(user), cancellationToken);
        return result.Outcome == CancelOutcome.UnknownAppointment
            ? NotFound("Appointment not found.")
            : TypedResults.Ok(new CancelAppointmentResponse(
                result.Confirmation.ToString(),
                result.Confirmation is ConfirmationDelivery.MayBeDelivered or ConfirmationDelivery.Sent));
    }

    private static List<string> Warnings(Appointment appointment, ShopView shop, ServiceTerms? current)
    {
        var time = appointment.Time;
        var start = Instant.FromDateTimeOffset(time.StartsAt);
        var end = Instant.FromDateTimeOffset(time.EndsAt);
        var (isOutsideHours, isClosed, isOverCapacity) = SlotGenerator.Conflicts(
            new Interval(start, end), shop.Zone, shop.Hours, shop.Closures, shop.Capacity, shop.Occupied);
        var offsetChanged = shop.Zone.GetUtcOffset(start).Seconds != time.StartOffsetSeconds
            || shop.Zone.GetUtcOffset(end).Seconds != time.EndOffsetSeconds;

        var warnings = new List<string>();
        Add(isOutsideHours, "OutsideHours");
        Add(isClosed, "Closed");
        Add(isOverCapacity, "OverCapacity");
        Add(shop.Zone.Id != time.TimeZone, "TimeZoneChanged");
        Add(offsetChanged, "OffsetChanged");
        Add(current is null, "ServiceArchived");
        Add(current is not null && current != appointment.Terms, "ServiceChanged");
        return warnings;

        void Add(bool applies, string warning)
        {
            if (applies)
            {
                warnings.Add(warning);
            }
        }
    }

    private static bool TryReadTerms(BookingTerms? terms, out ServiceTerms read)
    {
        read = null!;
        if (terms?.Name is null)
        {
            return false;
        }

        ServiceEstimate? estimate = terms switch
        {
            { EstimateKind: nameof(EstimateKind.Unpriced), EstimateMin: null, EstimateMax: null, EstimateCurrency: null } =>
                ServiceEstimate.Unpriced,
            { EstimateKind: nameof(EstimateKind.Priced), EstimateCurrency: { } currency }
                when TryReadAmount(terms.EstimateMin, out var min) && TryReadAmount(terms.EstimateMax, out var max) =>
                ServiceEstimate.Priced(min, max, currency),
            _ => null,
        };
        if (estimate is null)
        {
            return false;
        }

        read = new ServiceTerms(terms.Name, terms.DurationMinutes, estimate);
        return true;
    }

    private static bool TryReadAmount(string? text, out decimal amount) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);

    private static BookingTerms ToTerms(ServiceTerms terms) => new(
        terms.Name,
        terms.DurationMinutes,
        terms.Estimate.Kind.ToString(),
        Format(terms.Estimate.Min, terms.Estimate.Currency),
        Format(terms.Estimate.Max, terms.Estimate.Currency),
        terms.Estimate.Currency);

    private static string? Format(decimal? amount, string? currency) =>
        amount is { } value && currency is not null ? ServiceEstimate.Format(value, currency) : null;

    private static ConfirmProposalResponse ToResponse(ConfirmResult result) => new(result.AppointmentId!.Value, result.MessageQueued);

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static ProblemHttpResult Decided() => Conflict(ProblemTypes.ProposalDecided, "This proposal was already decided.");

    private static ProblemHttpResult NotFound(string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: title);

    private static ProblemHttpResult Conflict(string type, string title, ServiceTerms? currentTerms = null) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: title,
            type: type,
            extensions: currentTerms is null ? null : new Dictionary<string, object?> { ["currentTerms"] = ToTerms(currentTerms) });
}
