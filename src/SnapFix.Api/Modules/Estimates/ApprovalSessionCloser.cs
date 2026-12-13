using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>
/// Closes a device's open approval sessions when the device starts intake (ADR 0026, section 10). The caller holds the device's start
/// lock and takes no work order lock, so the closed sessions write no timeline entry.
/// </summary>
internal sealed class ApprovalSessionCloser(AppDbContext db, ITenantContext tenant, TimeProvider time) : IApprovalSessionCloser
{
    public Task CloseDeviceSessionsAsync(Guid counterDeviceUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var now = time.GetUtcNow();
        return db.CounterApprovalSessions
            .Where(s => s.TenantId == tenantId && s.CounterDeviceUserId == counterDeviceUserId && s.ClosedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.ClosedAt, now).SetProperty(x => x.ClosedReason, ApprovalCloseReason.Replaced),
                cancellationToken);
    }
}

/// <summary>Ends an estimate's open approval session when the estimate itself ends (ADR 0026, section 10).</summary>
internal static class ApprovalSessionEnds
{
    /// <summary>
    /// Closes the estimate's open session, if it has one, as ended by the estimate's change. The caller holds the work order's lock and
    /// the session rows are locked before this runs, so the close takes no lock of its own that could be out of order.
    /// </summary>
    public static Task EndForEstimateAsync(
        AppDbContext db, Guid tenantId, Guid estimateId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.CounterApprovalSessions
            .Where(s => s.TenantId == tenantId && s.EstimateId == estimateId && s.ClosedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.ClosedAt, now).SetProperty(x => x.ClosedReason, ApprovalCloseReason.EstimateEnded),
                cancellationToken);
}
