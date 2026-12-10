namespace SnapFix.Api.Modules.Scheduling.Contracts;

/// <summary>An appointment as a check-in needs it (ADR 0024).</summary>
/// <param name="Id">The appointment.</param>
/// <param name="ConversationId">The customer's conversation.</param>
/// <param name="Confirmed">False once it is cancelled.</param>
/// <param name="StartsAt">The exact start.</param>
/// <param name="EndsAt">The exact end.</param>
public sealed record AppointmentCheckInFacts(
    Guid Id, Guid ConversationId, bool Confirmed, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>Reads the appointments that check-in works on.</summary>
public interface IAppointmentCheckIn
{
    /// <summary>The appointment as it is now, without a lock. Null if this shop has no such appointment.</summary>
    Task<AppointmentCheckInFacts?> ReadAsync(Guid appointmentId, CancellationToken cancellationToken);

    /// <summary>
    /// The appointments among these IDs, without a lock. Leaves out what this shop does not have.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, AppointmentCheckInFacts>> ReadManyAsync(
        IReadOnlyCollection<Guid> appointmentIds, CancellationToken cancellationToken);

    /// <summary>
    /// Shares the appointment's row until the caller's transaction ends, so that a cancellation either waits for the
    /// caller or came first, and reads it as it is then. Null if this shop has no such appointment.
    /// </summary>
    Task<AppointmentCheckInFacts?> LockAsync(Guid appointmentId, CancellationToken cancellationToken);
}
