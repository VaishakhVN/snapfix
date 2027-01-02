using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Modules.WorkOrders;

/// <summary>Check-in, repair and work orders, for owners and staff (ADR 0024, ADR 0025).</summary>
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
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
        group.MapGet("/work-orders/{id:guid}", Get)
            .WithName("GetWorkOrder")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/work-orders/{id:guid}/assignment", Assign)
            .WithName("AssignWorkOrder")
            .ClassifyWrite(WriteKind.Other)
            .Produces<WorkOrderState>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/work-orders/{id:guid}/notes", AddNote)
            .WithName("AddWorkOrderNote")
            .ClassifyWrite(WriteKind.Other)
            .Produces<WorkOrderNoteItem>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/work-orders/{id:guid}/transitions", Transition)
            .WithName("TransitionWorkOrder")
            .ClassifyWrite(WriteKind.Other)
            .Produces<WorkOrderState>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapGet("/technicians", Technicians)
            .WithName("GetTechnicians")
            .Produces<TechnicianList>(StatusCodes.Status200OK);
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
                return TypedResults.Created($"/api/work-orders/{result.WorkOrder!.Id}", ToCheckInResponse(result.WorkOrder!));
            case CheckInOutcome.Repeated:
                return TypedResults.Ok(ToCheckInResponse(result.WorkOrder!));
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

    /// <summary>
    /// Work orders, newest check-in first, filtered by status, by technician, and by whether they wait on an approval (an open
    /// Confirmed estimate). Customer addresses are in the response only.
    /// </summary>
    internal static async Task<Results<Ok<WorkOrderList>, ValidationProblem>> List(
        string[]? status,
        Guid? technicianId,
        bool? unassigned,
        bool? assignedToMe,
        bool? awaitingApproval,
        AppDbContext db,
        IAppointmentCheckIn appointments,
        IBookingConversations conversations,
        IStaffDirectory staff,
        IOpenEstimates openEstimates,
        ClaimsPrincipal user,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var selectors = (technicianId is null ? 0 : 1) + (unassigned == true ? 1 : 0) + (assignedToMe == true ? 1 : 0);
        if (selectors > 1)
        {
            return Invalid("technicianId", "Choose at most one of technicianId, unassigned and assignedToMe.");
        }

        var statuses = new List<WorkOrderStatus>();
        foreach (var name in status ?? [])
        {
            if (!Enum.TryParse<WorkOrderStatus>(name, ignoreCase: false, out var parsed) || !Enum.IsDefined(parsed))
            {
                return Invalid("status", "Choose statuses SnapFix knows: Intake, Diagnosing, InRepair, ReadyForCollection, Collected, Closed.");
            }

            statuses.Add(parsed);
        }

        var caller = UserId(user);
        IQueryable<WorkOrder> query = db.Set<WorkOrder>().AsNoTracking();
        if (statuses.Count > 0)
        {
            query = query.Where(w => statuses.Contains(w.Status));
        }

        if (technicianId is { } technician)
        {
            query = query.Where(w => w.TechnicianUserId == technician);
        }
        else if (unassigned == true)
        {
            query = query.Where(w => w.TechnicianUserId == null);
        }
        else if (assignedToMe == true)
        {
            query = query.Where(w => w.TechnicianUserId == caller);
        }

        if (awaitingApproval == true)
        {
            // In the database and before the page is cut, so the page and hasMore count only the work orders that wait.
            var waiting = (await openEstimates.ReadWorkOrderIdsAsync(cancellationToken)).ToArray();
            query = query.Where(w => waiting.Contains(w.Id));
        }

        var rows = await query
            .OrderByDescending(w => w.CheckedInAt).ThenBy(w => w.Id)
            .Take(MaxWorkOrders + 1)
            .ToListAsync(cancellationToken);
        var page = rows.Take(MaxWorkOrders).ToList();
        var times = await appointments.ReadManyAsync([.. page.Select(w => w.AppointmentId)], cancellationToken);
        var contacts = await conversations.ReadContactsAsync([.. page.Select(w => w.ConversationId).Distinct()], cancellationToken);
        var emails = await staff.ReadEmailsAsync(
            [.. page.Where(w => w.TechnicianUserId is not null).Select(w => w.TechnicianUserId!.Value).Distinct()],
            cancellationToken);

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new WorkOrderList(
            [.. page.Select(w => new WorkOrderSummary(
                w.Id,
                w.AppointmentId,
                w.ConversationId,
                w.Status.ToString(),
                w.Version,
                w.Outcome?.ToString(),
                contacts[w.ConversationId].Address,
                times[w.AppointmentId].StartsAt,
                times[w.AppointmentId].EndsAt,
                w.CheckedInAt,
                w.LastChangedAt,
                TechnicianOf(w.TechnicianUserId, emails)))],
            rows.Count > page.Count));
    }

    /// <summary>
    /// One work order: what staff reviewed, its repair so far, its timeline, and what this caller may do now. The
    /// <c>Available*</c>, <c>CanAssign</c>, <c>CanAddNote</c> and <c>NotesNeeded</c> fields help the screen; the server checks
    /// every request again.
    /// </summary>
    internal static async Task<Results<Ok<WorkOrderDetail>, ProblemHttpResult>> Get(
        Guid id,
        AppDbContext db,
        IAppointmentCheckIn appointments,
        IBookingConversations conversations,
        ICheckInIntake intake,
        IWorkOrderParts parts,
        IStaffDirectory staff,
        ClaimsPrincipal user,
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
        var notes = await db.Set<WorkOrderNote>().AsNoTracking()
            .Where(n => n.WorkOrderId == id)
            .OrderBy(n => n.Version)
            .ToListAsync(cancellationToken);
        var events = await db.Set<WorkOrderEvent>().AsNoTracking()
            .Where(e => e.WorkOrderId == id)
            .OrderBy(e => e.Version)
            .ToListAsync(cancellationToken);
        var partChanges = (await parts.ReadMovementsAsync(id, cancellationToken)).ToDictionary(m => m.Id);

        var people = PeopleIn(work, notes, events);
        var emails = await staff.ReadEmailsAsync([.. people], cancellationToken);

        var caller = UserId(user);
        var mayActAsTechnician = WorkOrderCommands.MayActAsTechnician(work, caller, user.IsInRole(Roles.Owner));
        var transitions = WorkOrderRules.Transitions
            .Where(rule => rule.From == work.Status)
            .Where(rule => rule.Actor == TransitionActor.Desk || mayActAsTechnician)
            .Where(rule => !rule.NeedsAssignee || work.TechnicianUserId is not null)
            .Where(rule => rule.NeedsNote is not { } needed || WorkOrderCommands.HasNoteInPhase(notes, work, needed))
            .Select(rule => rule.To.ToString())
            .ToList();
        var noteKinds = Enum.GetValues<NoteKind>()
            .Where(kind => WorkOrderRules.AcceptsNote(work.Status, kind))
            .Where(kind => WorkOrderRules.ActorForNote(kind) == TransitionActor.Desk || mayActAsTechnician)
            .Select(kind => kind.ToString())
            .ToList();

        var notesNeeded = new List<string>();
        if (work.Status == WorkOrderStatus.Diagnosing && !WorkOrderCommands.HasNoteInPhase(notes, work, NoteKind.Diagnosis))
        {
            notesNeeded.Add(NoteKind.Diagnosis.ToString());
        }
        else if (work.Status == WorkOrderStatus.InRepair && !WorkOrderCommands.HasNoteInPhase(notes, work, NoteKind.Repair))
        {
            notesNeeded.Add(NoteKind.Repair.ToString());
        }

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new WorkOrderDetail(
            work.Id,
            work.AppointmentId,
            work.ConversationId,
            work.Status.ToString(),
            work.Version,
            contact.Address,
            contact.IsOptedOut,
            appointment.StartsAt,
            appointment.EndsAt,
            work.CheckedInAt,
            emails.GetValueOrDefault(work.CheckedInByUserId),
            reviewed.Device,
            reviewed.Symptoms,
            [.. photos.Select(p => new LinkedPhoto(p.PhotoId, p.Width, p.Height))],
            TechnicianOf(work.TechnicianUserId, emails),
            work.Outcome?.ToString(),
            work.CollectedByName,
            work.CollectedAt,
            work.LastChangedAt,
            [.. notes.Select(n => new WorkOrderNoteItem(
                n.Id, n.Kind.ToString(), n.Body, emails.GetValueOrDefault(n.AuthorUserId), n.CreatedAt, n.Version))],
            [.. events.Select(e => new WorkOrderEventItem(
                e.Version,
                e.Kind.ToString(),
                e.FromStatus?.ToString(),
                e.ToStatus?.ToString(),
                e.Outcome?.ToString(),
                EmailOf(e.TechnicianBefore, emails),
                EmailOf(e.TechnicianAfter, emails),
                e.NoteId,
                emails.GetValueOrDefault(e.ActorUserId),
                e.OccurredAt,
                e.EstimateNumber,
                e.EstimateVersion,
                e.EstimateCurrency,
                e.EstimatePayableMax,
                e.EstimateSupersededNumber,
                e.ClosedReason?.ToString(),
                PartOf(e, partChanges)))],
            transitions,
            user.IsInRole(Roles.Owner) && WorkOrderRules.AcceptsAssignment(work.Status),
            noteKinds,
            notesNeeded));
    }

    /// <summary>Sets or clears the technician. Owners only (ADR 0025, decision 5). Needs the version the caller saw.</summary>
    internal static async Task<IResult> Assign(
        Guid id,
        AssignRequest request,
        WorkOrderCommands commands,
        IStaffDirectory staff,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (request.ExpectedVersion < 1)
        {
            return VersionMissing();
        }

        var result = await commands.AssignAsync(
            id, request.ExpectedVersion, request.TechnicianUserId, UserId(user), user.IsInRole(Roles.Owner), cancellationToken);
        if (result.Outcome is not (ChangeOutcome.Changed or ChangeOutcome.Unchanged))
        {
            return Refusal(result);
        }

        return TypedResults.Ok(await StateAsync(result.WorkOrder!, staff, cancellationToken));
    }

    /// <summary>Adds a note. Diagnosis and repair notes need the technician; the note's version is the new one.</summary>
    internal static async Task<IResult> AddNote(
        Guid id,
        NoteRequest request,
        WorkOrderCommands commands,
        IStaffDirectory staff,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<NoteKind>(request.Kind, ignoreCase: false, out var kind) || !Enum.IsDefined(kind))
        {
            return Invalid("kind", "Choose Diagnosis, Repair or General.");
        }

        // The body is checked here so that a problem names the limit, never the text (ADR 0025, decision 4).
        var body = (request.Body ?? string.Empty).Trim();
        if (body.Length is 0 or > WorkOrderNote.MaxBodyLength)
        {
            return Invalid("body", $"Write 1 to {WorkOrderNote.MaxBodyLength} characters.");
        }

        if (request.ExpectedVersion < 1)
        {
            return VersionMissing();
        }

        var caller = UserId(user);
        var result = await commands.AddNoteAsync(
            id, request.ExpectedVersion, kind, body, caller, user.IsInRole(Roles.Owner), cancellationToken);
        if (result.Outcome != ChangeOutcome.Changed)
        {
            return Refusal(result);
        }

        var note = result.Note!;
        var author = (await staff.ReadEmailsAsync([caller], cancellationToken)).GetValueOrDefault(caller);
        return TypedResults.Created(
            $"/api/work-orders/{id}",
            new WorkOrderNoteItem(note.Id, note.Kind.ToString(), note.Body, author, note.CreatedAt, note.Version));
    }

    /// <summary>Moves the work order along a permitted transition, with the outcome or the collector's name it needs.</summary>
    internal static async Task<IResult> Transition(
        Guid id,
        TransitionRequest request,
        WorkOrderCommands commands,
        IStaffDirectory staff,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<WorkOrderStatus>(request.To, ignoreCase: false, out var to) || !Enum.IsDefined(to))
        {
            return Invalid("to", "Choose a status SnapFix knows.");
        }

        RepairOutcome? outcome = null;
        if (request.Outcome is not null)
        {
            if (!Enum.TryParse<RepairOutcome>(request.Outcome, ignoreCase: false, out var parsed) || !Enum.IsDefined(parsed))
            {
                return Invalid("outcome", "Choose Repaired or NotRepaired.");
            }

            outcome = parsed;
        }

        if (request.ExpectedVersion < 1)
        {
            return VersionMissing();
        }

        var result = await commands.TransitionAsync(
            id, request.ExpectedVersion, to, outcome, request.CollectorName, UserId(user), user.IsInRole(Roles.Owner), cancellationToken);
        if (result.Outcome != ChangeOutcome.Changed)
        {
            return Refusal(result);
        }

        return TypedResults.Ok(await StateAsync(result.WorkOrder!, staff, cancellationToken));
    }

    /// <summary>The owner and staff accounts that may be given work.</summary>
    internal static async Task<Ok<TechnicianList>> Technicians(
        IStaffDirectory staff, HttpResponse response, CancellationToken cancellationToken)
    {
        var people = await staff.ReadAssignableAsync(cancellationToken);
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new TechnicianList([.. people.Select(p => new Technician(p.Id, p.Email, p.Role))]));
    }

    private static CheckInResponse ToCheckInResponse(WorkOrder work) =>
        new(work.Id, work.AppointmentId, work.Status.ToString(), work.CheckedInAt);

    private static async Task<WorkOrderState> StateAsync(WorkOrder work, IStaffDirectory staff, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, string> emails = work.TechnicianUserId is { } technician
            ? await staff.ReadEmailsAsync([technician], cancellationToken)
            : new Dictionary<Guid, string>();
        return new WorkOrderState(
            work.Id,
            work.Status.ToString(),
            work.Version,
            work.Outcome?.ToString(),
            TechnicianOf(work.TechnicianUserId, emails),
            work.LastChangedAt);
    }

    /// <summary>Every account a work order's detail names: its check-in, technician, notes, timeline and their actors.</summary>
    private static HashSet<Guid> PeopleIn(WorkOrder work, IEnumerable<WorkOrderNote> notes, IEnumerable<WorkOrderEvent> events)
    {
        var people = new HashSet<Guid> { work.CheckedInByUserId };
        if (work.TechnicianUserId is { } technician)
        {
            people.Add(technician);
        }

        foreach (var note in notes)
        {
            people.Add(note.AuthorUserId);
        }

        foreach (var change in events)
        {
            people.Add(change.ActorUserId);
            if (change.TechnicianBefore is { } before)
            {
                people.Add(before);
            }

            if (change.TechnicianAfter is { } after)
            {
                people.Add(after);
            }
        }

        return people;
    }

    /// <summary>The part, the quantity and the reason of a part event, from its stock movement. It never has a cost.</summary>
    private static WorkOrderEventPart? PartOf(WorkOrderEvent change, Dictionary<Guid, WorkOrderPartMovement> movements) =>
        change.PartMovementId is { } id && movements.TryGetValue(id, out var movement)
            ? new WorkOrderEventPart(movement.PartId, movement.Sku, movement.Name, movement.Quantity, movement.Reason)
            : null;

    private static TechnicianRef? TechnicianOf(Guid? technicianUserId, IReadOnlyDictionary<Guid, string> emails) =>
        technicianUserId is { } technician ? new TechnicianRef(technician, emails.GetValueOrDefault(technician)) : null;

    private static string? EmailOf(Guid? userId, IReadOnlyDictionary<Guid, string> emails) =>
        userId is { } user ? emails.GetValueOrDefault(user) : null;

    /// <summary>Maps a refusal to its problem. Each carries a type, so a screen can tell the cases apart.</summary>
    private static IResult Refusal(ChangeResult result) => result.Outcome switch
    {
        ChangeOutcome.NotFound => NotFound("Work order not found."),
        ChangeOutcome.NotTheTechnician => Problem(
            StatusCodes.Status403Forbidden,
            "Only the assigned technician or an owner can make this change.",
            ProblemTypes.NotTheTechnician),
        ChangeOutcome.AssignmentRequiresOwner => Problem(
            StatusCodes.Status403Forbidden,
            "Only an owner can assign, reassign or unassign a technician.",
            ProblemTypes.AssignmentRequiresOwner),
        ChangeOutcome.Stale => Problem(
            StatusCodes.Status409Conflict,
            "The work order changed since you last saw it. Refresh it and try again.",
            ProblemTypes.StaleWorkOrder,
            new Dictionary<string, object?> { ["currentVersion"] = result.WorkOrder!.Version }),
        ChangeOutcome.TransitionNotAllowed => Problem(
            StatusCodes.Status409Conflict,
            "This status change is not permitted from the work order's current status.",
            ProblemTypes.TransitionNotAllowed,
            new Dictionary<string, object?> { ["currentStatus"] = result.Detail }),
        ChangeOutcome.EstimateOpen => Problem(
            StatusCodes.Status409Conflict,
            "An estimate is open. Discard the draft or withdraw the estimate before the work is ready for collection.",
            ProblemTypes.EstimateOpen),
        ChangeOutcome.EstimateApprovalRequired => Problem(
            StatusCodes.Status409Conflict,
            "The customer has not approved an estimate for this work. Record the approval at the counter first.",
            ProblemTypes.EstimateApprovalRequired),
        ChangeOutcome.PartsNotReserved => Problem(
            StatusCodes.Status409Conflict,
            "The approved parts are not all in stock for this work order. Receive them, or ask the owner to waive the shortfall.",
            ProblemTypes.PartsNotReserved),
        ChangeOutcome.Finished => Problem(
            StatusCodes.Status409Conflict,
            "A collected work order takes no more assignments.",
            ProblemTypes.WorkOrderFinished),
        ChangeOutcome.Closed => Problem(
            StatusCodes.Status409Conflict,
            "A closed work order takes no more changes.",
            ProblemTypes.WorkOrderClosed),
        ChangeOutcome.NoteNotAllowed => Problem(
            StatusCodes.Status409Conflict,
            "That kind of note does not belong to the work order's current status.",
            ProblemTypes.NoteNotAllowed,
            new Dictionary<string, object?> { ["currentStatus"] = result.Detail }),
        ChangeOutcome.PrerequisiteMissing => Problem(
            StatusCodes.Status409Conflict,
            "The work order needs a record in its current status before this change.",
            ProblemTypes.PrerequisiteMissing,
            new Dictionary<string, object?> { ["missing"] = result.Detail }),
        ChangeOutcome.TechnicianNotAssignable => TypedResults.ValidationProblem(
            new Dictionary<string, string[]>
            {
                ["technicianUserId"] = ["Only an active owner or staff account of this shop can be assigned."],
            },
            type: ProblemTypes.TechnicianNotAssignable),
        ChangeOutcome.InvalidInput => TypedResults.ValidationProblem(result.Errors!.ToDictionary(e => e.Key, e => e.Value)),
        _ => Problem(StatusCodes.Status500InternalServerError, "The change could not be made."),
    };

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static ValidationProblem VersionMissing() =>
        Invalid("expectedVersion", "Send the version you saw, 1 or more.");

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static ProblemHttpResult NotFound(string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: title);

    private static ProblemHttpResult Problem(int statusCode, string title, string? type = null, Dictionary<string, object?>? extensions = null) =>
        TypedResults.Problem(statusCode: statusCode, title: title, type: type, extensions: extensions);

    private static ProblemHttpResult Conflict(string type, string title, Guid? workOrderId = null) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: title,
            type: type,
            extensions: workOrderId is null ? null : new Dictionary<string, object?> { ["workOrderId"] = workOrderId });
}
