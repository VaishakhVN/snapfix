using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.Api.Modules.Scheduling;

/// <summary>The appointment reads that check-in uses (ADR 0024).</summary>
internal sealed class AppointmentCheckIn(AppDbContext db, ITenantContext tenant) : IAppointmentCheckIn
{
    public Task<AppointmentCheckInFacts?> ReadAsync(Guid appointmentId, CancellationToken cancellationToken) =>
        db.Set<Appointment>().AsNoTracking()
            .Where(a => a.Id == appointmentId)
            .Select(a => new AppointmentCheckInFacts(
                a.Id, a.ConversationId, a.Status == AppointmentStatus.Confirmed, a.Time.StartsAt, a.Time.EndsAt))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, AppointmentCheckInFacts>> ReadManyAsync(
        IReadOnlyCollection<Guid> appointmentIds, CancellationToken cancellationToken) =>
        await db.Set<Appointment>().AsNoTracking()
            .Where(a => appointmentIds.Contains(a.Id))
            .Select(a => new AppointmentCheckInFacts(
                a.Id, a.ConversationId, a.Status == AppointmentStatus.Confirmed, a.Time.StartsAt, a.Time.EndsAt))
            .ToDictionaryAsync(f => f.Id, cancellationToken);

    public async Task<AppointmentCheckInFacts?> LockAsync(Guid appointmentId, CancellationToken cancellationToken)
    {
        // The lock waits for a cancellation in progress. The read after it is a new statement, so it sees what that
        // cancellation committed, and nothing can change the row until the caller's transaction ends.
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM appointments WHERE tenant_id = {tenant.TenantId} AND id = {appointmentId} FOR SHARE",
            cancellationToken);
        return await ReadAsync(appointmentId, cancellationToken);
    }
}
