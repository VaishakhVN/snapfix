using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Modules.WorkOrders;

internal enum CheckInOutcome
{
    Created,

    /// <summary>The same review was checked in before. Nothing was written.</summary>
    Repeated,

    UnknownAppointment,

    /// <summary>Cancelled appointments cannot be checked in.</summary>
    AppointmentCancelled,

    /// <summary>The intake changed after staff reviewed it. Review it again.</summary>
    IntakeChanged,

    /// <summary>No device is recorded yet.</summary>
    DeviceMissing,

    /// <summary>The appointment already has a work order from another review.</summary>
    AlreadyCheckedIn,
}

/// <param name="Outcome">What happened.</param>
/// <param name="WorkOrder">The work order, when there is one.</param>
internal sealed record CheckInResult(CheckInOutcome Outcome, WorkOrder? WorkOrder = null);

/// <summary>
/// The staff command that makes a work order (ADR 0024). Locks, in order: the appointment's row (shared), then the
/// contact and the conversation. Runs in the caller's Read Committed transaction and writes only when it creates the work
/// order.
/// </summary>
internal sealed class CheckInAppointment(
    AppDbContext db,
    ITenantContext tenant,
    IAppointmentCheckIn appointments,
    IConversationLock conversations,
    ICheckInConversations conversationFacts,
    ICheckInIntake intake,
    TimeProvider time)
{
    public async Task<CheckInResult> HandleAsync(
        Guid appointmentId, long reviewedThrough, Guid staffUserId, CancellationToken cancellationToken)
    {
        if (staffUserId == Guid.Empty)
        {
            throw new ArgumentException("Only a person can check in.", nameof(staffUserId));
        }

        if (await appointments.ReadAsync(appointmentId, cancellationToken) is null)
        {
            return new CheckInResult(CheckInOutcome.UnknownAppointment);
        }

        // A cancellation in progress is waited for, and a later one waits for this check-in.
        if (await appointments.LockAsync(appointmentId, cancellationToken) is not { } appointment)
        {
            return new CheckInResult(CheckInOutcome.UnknownAppointment);
        }

        if (!appointment.Confirmed)
        {
            return new CheckInResult(CheckInOutcome.AppointmentCancelled);
        }

        if (!await conversations.TryLockAsync(appointment.ConversationId, cancellationToken))
        {
            return new CheckInResult(CheckInOutcome.UnknownAppointment);
        }

        // Everything from here runs under both locks, so a repeat or a new revision cannot slip in between the checks.
        var existing = await db.Set<WorkOrder>().AsNoTracking()
            .SingleOrDefaultAsync(w => w.AppointmentId == appointmentId, cancellationToken);
        if (existing is not null)
        {
            return existing.ReviewedThroughSequence == reviewedThrough
                ? new CheckInResult(CheckInOutcome.Repeated, existing)
                : new CheckInResult(CheckInOutcome.AlreadyCheckedIn, existing);
        }

        var latest = await intake.ReadLatestAsync(appointment.ConversationId, cancellationToken);
        if (latest.Sequence != reviewedThrough)
        {
            return new CheckInResult(CheckInOutcome.IntakeChanged);
        }

        if (string.IsNullOrWhiteSpace(latest.Device))
        {
            return new CheckInResult(CheckInOutcome.DeviceMissing);
        }

        var customerId = await conversationFacts.ReadCustomerIdAsync(appointment.ConversationId, cancellationToken);
        if (customerId is null)
        {
            return new CheckInResult(CheckInOutcome.UnknownAppointment);
        }

        var checkedInAt = time.GetUtcNow();
        var workOrder = new WorkOrder(
            Guid.CreateVersion7(), tenant.TenantId, appointmentId, appointment.ConversationId, customerId.Value,
            reviewedThrough, staffUserId, checkedInAt);
        db.Add(workOrder);
        db.Add(WorkOrderEvent.CheckedIn(tenant.TenantId, workOrder.Id, staffUserId, checkedInAt));

        var photos = await conversationFacts.ReadPhotosAsync(appointment.ConversationId, cancellationToken);
        for (var position = 0; position < photos.Count; position++)
        {
            var photo = photos[position];
            db.Add(new WorkOrderPhoto(tenant.TenantId, workOrder.Id, photo.Id, position, photo.Width, photo.Height));
        }

        await db.SaveChangesAsync(cancellationToken);
        return new CheckInResult(CheckInOutcome.Created, workOrder);
    }
}
