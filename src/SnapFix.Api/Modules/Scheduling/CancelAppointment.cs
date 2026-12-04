using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.Api.Modules.Scheduling;

internal enum CancelOutcome
{
    Cancelled,

    /// <summary>It was cancelled before, and still shows who did that and when.</summary>
    Repeated,

    UnknownAppointment,
}

/// <summary>The staff command that releases an appointment's bench. No message is sent.</summary>
internal sealed class CancelAppointment(AppDbContext db, TimeProvider time)
{
    public async Task<CancelOutcome> HandleAsync(Guid appointmentId, Guid staffUserId, CancellationToken cancellationToken)
    {
        if (staffUserId == Guid.Empty)
        {
            throw new ArgumentException("Only a person can cancel an appointment.", nameof(staffUserId));
        }

        var now = time.GetUtcNow();

        // One conditional statement: a simultaneous cancel waits, then changes nothing. It needs no booking lock: a
        // booking that runs meanwhile either sees the bench free or refuses, and both are safe.
        var cancelled = await db.Set<Appointment>()
            .Where(a => a.Id == appointmentId && a.Status == AppointmentStatus.Confirmed)
            .ExecuteUpdateAsync(
                s => s.SetProperty(a => a.Status, AppointmentStatus.Cancelled)
                    .SetProperty(a => a.CancelledByUserId, staffUserId)
                    .SetProperty(a => a.CancelledAt, now),
                cancellationToken);
        if (cancelled == 1)
        {
            return CancelOutcome.Cancelled;
        }

        return await db.Set<Appointment>().AnyAsync(a => a.Id == appointmentId, cancellationToken)
            ? CancelOutcome.Repeated
            : CancelOutcome.UnknownAppointment;
    }
}
