namespace SnapFix.Api.Modules.WorkOrders.Contracts;

/// <summary>A check-in request.</summary>
/// <param name="ReviewedThrough">The highest intake revision staff reviewed, as the intake showed it; 0 if none.</param>
public sealed record CheckInRequest(long ReviewedThrough);

/// <summary>A check-in's outcome, when it created or repeated a work order.</summary>
/// <param name="Id">The work order.</param>
/// <param name="AppointmentId">The appointment it is for.</param>
/// <param name="Status">Its status: Intake.</param>
/// <param name="CheckedInAt">When it was checked in.</param>
public sealed record CheckInResponse(Guid Id, Guid AppointmentId, string Status, DateTimeOffset CheckedInAt);

/// <summary>The technician of a work order, or none.</summary>
public sealed record TechnicianRef(Guid Id, string? Email);

/// <summary>A work order in the list.</summary>
public sealed record WorkOrderSummary(
    Guid Id,
    Guid AppointmentId,
    Guid ConversationId,
    string Status,
    long Version,
    string? Outcome,
    string CustomerAddress,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset CheckedInAt,
    DateTimeOffset LastChangedAt,
    TechnicianRef? Technician);

/// <summary>Work orders, newest check-in first. <paramref name="HasMore"/> says whether more exist.</summary>
public sealed record WorkOrderList(IReadOnlyList<WorkOrderSummary> Items, bool HasMore);

/// <summary>A photo linked to a work order. Its image is at /api/conversations/{conversationId}/photos/{id}.</summary>
public sealed record LinkedPhoto(Guid Id, int Width, int Height);

/// <summary>A note on a work order.</summary>
/// <param name="Id">The note.</param>
/// <param name="Kind">Diagnosis, Repair or General.</param>
/// <param name="Body">The note's text. It is shown to staff only, never logged.</param>
/// <param name="AuthorEmail">Who wrote it.</param>
/// <param name="CreatedAt">When it was written.</param>
/// <param name="Version">The work order's version after the note was added.</param>
public sealed record WorkOrderNoteItem(
    Guid Id, string Kind, string Body, string? AuthorEmail, DateTimeOffset CreatedAt, long Version);

/// <summary>
/// What a part event was about: which part, how many units and, for a return or a waiver, the owner's reason. It has no cost (ADR
/// 0027, F5).
/// </summary>
public sealed record WorkOrderEventPart(Guid PartId, string Sku, string Name, int Quantity, string? Reason);

/// <summary>
/// One change in a work order's timeline. It holds no note text: <see cref="NoteId"/> refers to the note. <see cref="Part"/> is set for
/// the kinds PartsUsed, PartsReturned and ShortfallWaived.
/// </summary>
public sealed record WorkOrderEventItem(
    long Version,
    string Kind,
    string? FromStatus,
    string? ToStatus,
    string? Outcome,
    string? TechnicianBefore,
    string? TechnicianAfter,
    Guid? NoteId,
    string? ActorEmail,
    DateTimeOffset OccurredAt,
    int? EstimateNumber,
    long? EstimateVersion,
    string? EstimateCurrency,
    decimal? EstimatePayableMax,
    int? EstimateSupersededNumber,
    string? ClosedReason,
    WorkOrderEventPart? Part);

/// <summary>
/// A work order with what staff reviewed, its repair so far and what this caller may do now. The <c>Available*</c>,
/// <c>CanAssign</c>, <c>CanAddNote</c> and <c>NotesNeeded</c> fields only help the screen: the server checks every request.
/// </summary>
public sealed record WorkOrderDetail(
    Guid Id,
    Guid AppointmentId,
    Guid ConversationId,
    string Status,
    long Version,
    string CustomerAddress,
    bool IsOptedOut,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset CheckedInAt,
    string? CheckedInBy,
    string? Device,
    string? Symptoms,
    IReadOnlyList<LinkedPhoto> Photos,
    TechnicianRef? Technician,
    string? Outcome,
    string? CollectedBy,
    DateTimeOffset? CollectedAt,
    DateTimeOffset LastChangedAt,
    IReadOnlyList<WorkOrderNoteItem> Notes,
    IReadOnlyList<WorkOrderEventItem> Events,
    IReadOnlyList<string> AvailableTransitions,
    bool CanAssign,
    IReadOnlyList<string> CanAddNote,
    IReadOnlyList<string> NotesNeeded);

/// <summary>A work order after a change: its new version and state.</summary>
public sealed record WorkOrderState(
    Guid Id,
    string Status,
    long Version,
    string? Outcome,
    TechnicianRef? Technician,
    DateTimeOffset LastChangedAt);

/// <summary>Assigns a technician, or clears the assignment when <paramref name="TechnicianUserId"/> is null.</summary>
/// <param name="TechnicianUserId">The owner or staff account, or null to clear the assignment.</param>
/// <param name="ExpectedVersion">The version the person saw (ADR 0025, decision 7).</param>
public sealed record AssignRequest(Guid? TechnicianUserId, long ExpectedVersion);

/// <summary>Adds a note of <paramref name="Kind"/>: Diagnosis, Repair or General.</summary>
public sealed record NoteRequest(string Kind, string Body, long ExpectedVersion);

/// <summary>Requests a transition to <paramref name="To"/>, with the outcome or the collector's name it needs.</summary>
public sealed record TransitionRequest(string To, long ExpectedVersion, string? Outcome, string? CollectorName);

/// <summary>An owner or staff account that may be given work.</summary>
public sealed record Technician(Guid Id, string Email, string Role);

/// <summary>The accounts that may be given work, ordered by email.</summary>
public sealed record TechnicianList(IReadOnlyList<Technician> Items);
