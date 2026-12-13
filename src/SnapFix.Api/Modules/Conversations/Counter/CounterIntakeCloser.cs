using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Counter;

/// <summary>
/// Closes a device's open intake sessions when staff start an approval for it (ADR 0026, section 10). The caller holds the device's
/// start lock and takes no work order lock, so the closed sessions write no timeline entry: the approval start's own entry says what
/// happened.
/// </summary>
internal sealed class CounterIntakeCloser(AppDbContext db, ITenantContext tenant, TimeProvider time) : ICounterIntakeCloser
{
    public Task CloseDeviceSessionsAsync(Guid counterDeviceUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var now = time.GetUtcNow();
        return db.Set<CounterSession>()
            .Where(s => s.TenantId == tenantId && s.DeviceUserId == counterDeviceUserId && s.ClosedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.ClosedAt, now).SetProperty(x => x.CloseReason, CounterCloseReason.Replaced),
                cancellationToken);
    }
}
