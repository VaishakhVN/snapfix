using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Modules.WorkOrders;

/// <summary>Check-in and work orders, for owners and staff (ADR 0024).</summary>
public static class WorkOrderEndpoints
{
    public const int MaxWorkOrders = 200;

    public static void MapWorkOrderEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("")
            .WithTags("WorkOrders")
            .RequireAuthorization()
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/appointments/{id:guid}/check-in", CheckIn)
            .WithName("CheckInAppointment")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapGet("/work-orders", List)
            .WithName("GetWorkOrders")
            .ProducesProblem(StatusCodes.Status500InternalServerError);
        group.MapGet("/work-orders/{id:guid}", Get)
            .WithName("GetWorkOrder")
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>Makes the work order, or repeats the same check-in. Nothing is written for a refusal.</summary>
    internal static async Task<Results<Created<CheckInResponse>, Ok<CheckInResponse>, ValidationProblem, ProblemHttpResult>> CheckIn(
        Guid id,
        CheckInRequest request,
        CheckInAppointment command,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (request.ReviewedThrough < 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reviewedThrough"] = ["The reviewed intake is 0 or a revision number."],
            });
        }

        var result = await command.HandleAsync(id, request.ReviewedThrough, UserId(user), cancellationToken);
        switch (result.Outcome)
        {
            case CheckInOutcome.Created:
                return TypedResults.Created($"/api/work-orders/{result.WorkOrder!.Id}", ToResponse(result.WorkOrder!));
            case CheckInOutcome.Repeated:
                return TypedResults.Ok(ToResponse(result.WorkOrder!));
            case CheckInOutcome.AlreadyCheckedIn:
                return Conflict(
                    ProblemTypes.AlreadyCheckedIn, "This appointment is already checked in from another review.", result.WorkOrder!.Id);
            case CheckInOutcome.IntakeChanged:
                return Conflict(ProblemTypes.IntakeChanged, "The intake changed after it was reviewed. Review it again.");
            case CheckInOutcome.DeviceMissing:
                return Conflict(ProblemTypes.DeviceMissing, "Record the device before checking in.");
            case CheckInOutcome.AppointmentCancelled:
                return Conflict(ProblemTypes.AppointmentCancelled, "A cancelled appointment cannot be checked in.");
            default:
                return NotFound("Appointment not found.");
        }
    }

    /// <summary>Work orders, newest check-in first. Customer addresses are in the response only.</summary>
    internal static async Task<Ok<WorkOrderList>> List(
        AppDbContext db,
        IAppointmentCheckIn appointments,
        IBookingConversations conversations,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var rows = await db.Set<WorkOrder>().AsNoTracking()
            .OrderByDescending(w => w.CheckedInAt).ThenBy(w => w.Id)
            .Take(MaxWorkOrders + 1)
            .ToListAsync(cancellationToken);
        var page = rows.Take(MaxWorkOrders).ToList();
        var times = await appointments.ReadManyAsync([.. page.Select(w => w.AppointmentId)], cancellationToken);
        var contacts = await conversations.ReadContactsAsync([.. page.Select(w => w.ConversationId).Distinct()], cancellationToken);

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new WorkOrderList(
            [.. page.Select(w => new WorkOrderSummary(
                w.Id,
                w.AppointmentId,
                w.ConversationId,
                w.Status.ToString(),
                contacts[w.ConversationId].Address,
                times[w.AppointmentId].StartsAt,
                times[w.AppointmentId].EndsAt,
                w.CheckedInAt))],
            rows.Count > page.Count));
    }

    /// <summary>One work order, with the intake as staff reviewed it and the photos linked when it was made.</summary>
    internal static async Task<Results<Ok<WorkOrderDetail>, ProblemHttpResult>> Get(
        Guid id,
        AppDbContext db,
        IAppointmentCheckIn appointments,
        IBookingConversations conversations,
        ICheckInIntake intake,
        IStaffDirectory staff,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var work = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, cancellationToken);
        if (work is null)
        {
            return NotFound("Work order not found.");
        }

        var appointment = await appointments.ReadAsync(work.AppointmentId, cancellationToken);
        if (appointment is null)
        {
            return NotFound("Appointment not found.");
        }

        var contact = (await conversations.ReadContactsAsync([work.ConversationId], cancellationToken))[work.ConversationId];
        var reviewed = await intake.ReadAsOfAsync(work.ConversationId, work.ReviewedThroughSequence, cancellationToken);
        var photos = await db.Set<WorkOrderPhoto>().AsNoTracking()
            .Where(p => p.WorkOrderId == id)
            .OrderBy(p => p.Position)
            .ToListAsync(cancellationToken);
        var emails = await staff.ReadEmailsAsync([work.CheckedInByUserId], cancellationToken);

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new WorkOrderDetail(
            work.Id,
            work.AppointmentId,
            work.ConversationId,
            work.Status.ToString(),
            contact.Address,
            contact.IsOptedOut,
            appointment.StartsAt,
            appointment.EndsAt,
            work.CheckedInAt,
            emails.GetValueOrDefault(work.CheckedInByUserId),
            reviewed.Device,
            reviewed.Symptoms,
            [.. photos.Select(p => new LinkedPhoto(p.PhotoId, p.Width, p.Height))]));
    }

    private static CheckInResponse ToResponse(WorkOrder work) =>
        new(work.Id, work.AppointmentId, work.Status.ToString(), work.CheckedInAt);

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static ProblemHttpResult NotFound(string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: title);

    private static ProblemHttpResult Conflict(string type, string title, Guid? workOrderId = null) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: title,
            type: type,
            extensions: workOrderId is null ? null : new Dictionary<string, object?> { ["workOrderId"] = workOrderId });
}
