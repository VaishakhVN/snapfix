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

/// <summary>A work order in the list.</summary>
public sealed record WorkOrderSummary(
    Guid Id,
    Guid AppointmentId,
    Guid ConversationId,
    string Status,
    string CustomerAddress,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset CheckedInAt);

/// <summary>Work orders, newest check-in first. <paramref name="HasMore"/> says whether more exist.</summary>
public sealed record WorkOrderList(IReadOnlyList<WorkOrderSummary> Items, bool HasMore);

/// <summary>A photo linked to a work order. Its image is at /api/conversations/{conversationId}/photos/{id}.</summary>
public sealed record LinkedPhoto(Guid Id, int Width, int Height);

/// <summary>A work order with what staff reviewed.</summary>
public sealed record WorkOrderDetail(
    Guid Id,
    Guid AppointmentId,
    Guid ConversationId,
    string Status,
    string CustomerAddress,
    bool IsOptedOut,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset CheckedInAt,
    string? CheckedInBy,
    string? Device,
    string? Symptoms,
    IReadOnlyList<LinkedPhoto> Photos);
