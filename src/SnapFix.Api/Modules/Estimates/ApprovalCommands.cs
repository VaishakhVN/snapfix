using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>How an approval step ended (ADR 0026, sections 9, 10 and 16). Every refusal writes nothing.</summary>
internal enum ApprovalOutcome
{
    /// <summary>The step was made.</summary>
    Changed,

    /// <summary>A decision was already recorded with this submission; the recorded decision is returned and nothing is written.</summary>
    Replayed,

    /// <summary>No such work order, estimate or open session (for a device, one that is closed, expired or another device's).</summary>
    NotFound,

    /// <summary>The account is not one of the shop's counter devices.</summary>
    DeviceNotFound,

    /// <summary>The work order changed since the caller read it.</summary>
    StaleWorkOrder,

    /// <summary>The work order is no longer being diagnosed or repaired.</summary>
    WorkOrderClosed,

    /// <summary>The estimate is not confirmed, or the session was decided differently.</summary>
    NotOpen,

    /// <summary>The estimate's validity has passed.</summary>
    Expired,

    /// <summary>The shop's currency or pricing terms changed after the estimate was confirmed.</summary>
    TermsChanged,

    /// <summary>The digest the device sent, or the one stored, no longer matches the estimate's rows.</summary>
    DigestChanged,

    /// <summary>A part on the estimate is archived: it cannot be reserved, so the estimate cannot be approved (ADR 0027, R8).</summary>
    PartArchived,

    /// <summary>The estimate lists less of a part than the work order has already used (ADR 0027, R4).</summary>
    OmitsConsumedPart,
}

/// <summary>The outcome of an approval step, with what the endpoint returns for it.</summary>
internal sealed record ApprovalResult(
    ApprovalOutcome Outcome,
    long? CurrentVersion = null,
    ApprovalStartedResponse? Started = null,
    ApprovalDecisionResponse? Decision = null);

/// <summary>
/// Approval sessions (ADR 0026, sections 9 to 11). Staff start and cancel a session on a confirmed estimate; a counter device reads its
/// own open session, records the customer's decision, or closes the session without one.
/// Lock order (ADR 0026, section 10): the work order, then the device's start lock, then the session rows, then the estimate row, then
/// the shop profile and the pricing terms, both shared, and last the estimate's parts in <see cref="Inventory.Contracts.PartOrder"/> (ADR
/// 0027, R7 and F16). A decision takes no device start lock.
/// </summary>
internal sealed class ApprovalCommands(
    AppDbContext db,
    ITenantContext tenant,
    IWorkOrderTimeline timeline,
    ICounterDevices counterDevices,
    ICounterIntakeCloser intakes,
    IShopCurrencyReader shopCurrency,
    IOptions<CounterOptions> counter,
    PartReservations reservations,
    TimeProvider time)
{
    /// <summary>Staff start a session for a confirmed, unexpired estimate on a counter device (ADR 0026, section 9).</summary>
    public async Task<ApprovalResult> StartAsync(
        Guid estimateId, long expectedVersion, Guid counterDeviceUserId, Guid staffUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var workOrderId = await WorkOrderOfAsync(estimateId, cancellationToken);
        if (workOrderId is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        // The account is checked before any lock: only this shop's counter device may hold an approval (ADR 0013, section 1).
        if (!await counterDevices.IsCounterDeviceAsync(counterDeviceUserId, cancellationToken))
        {
            return new ApprovalResult(ApprovalOutcome.DeviceNotFound);
        }

        var work = await timeline.LockAsync(workOrderId.Value, cancellationToken);
        if (work is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        if (work.Version != expectedVersion)
        {
            return new ApprovalResult(ApprovalOutcome.StaleWorkOrder, CurrentVersion: work.Version);
        }

        if (!work.AcceptsEstimateChanges)
        {
            return new ApprovalResult(ApprovalOutcome.WorkOrderClosed);
        }

        // The device's start lock, which intake starts take too. Then the device's open intake session, and its open approval session
        // and the estimate's, are replaced: a device has one open session, and an estimate has one (ADR 0026, section 10).
        var key = CounterDeviceLock.KeyFor(counterDeviceUserId);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
        await intakes.CloseDeviceSessionsAsync(counterDeviceUserId, cancellationToken);
        var now = time.GetUtcNow();
        await db.CounterApprovalSessions
            .Where(s => s.TenantId == tenantId && s.ClosedAt == null
                && (s.CounterDeviceUserId == counterDeviceUserId || s.EstimateId == estimateId))
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.ClosedAt, now).SetProperty(x => x.ClosedReason, ApprovalCloseReason.Replaced),
                cancellationToken);

        var estimate = await LockEstimateAsync(estimateId, cancellationToken);
        if (estimate is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        if (estimate.Status != EstimateStatus.Confirmed)
        {
            return new ApprovalResult(ApprovalOutcome.NotOpen);
        }

        if (estimate.IsExpiredAt(now))
        {
            return new ApprovalResult(ApprovalOutcome.Expired);
        }

        if (!await TermsStillApplyAsync(estimate, cancellationToken))
        {
            return new ApprovalResult(ApprovalOutcome.TermsChanged);
        }

        var session = new CounterApprovalSession(
            Guid.NewGuid(), tenantId, counterDeviceUserId, workOrderId.Value, estimateId, staffUserId, now,
            counter.Value.IdleTimeout, counter.Value.AbsoluteTimeout);
        db.Add(session);
        await timeline.RecordEstimateAsync(
            workOrderId.Value,
            new EstimateTimelineEntry(
                EstimateTimelineKind.ApprovalSent, estimate.Number, estimate.Version, estimate.Currency, estimate.PayableMax, null,
                counterDeviceUserId),
            staffUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ApprovalResult(
            ApprovalOutcome.Changed,
            Started: new ApprovalStartedResponse(
                session.Id, counterDeviceUserId, session.IdleExpiresAt, session.AbsoluteExpiresAt, work.Version + 1));
    }

    /// <summary>Staff cancel the estimate's open session, if it has one (ADR 0026, section 9).</summary>
    public async Task<ApprovalResult> CancelAsync(
        Guid estimateId, long expectedVersion, Guid staffUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var workOrderId = await WorkOrderOfAsync(estimateId, cancellationToken);
        if (workOrderId is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        var work = await timeline.LockAsync(workOrderId.Value, cancellationToken);
        if (work is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        if (work.Version != expectedVersion)
        {
            return new ApprovalResult(ApprovalOutcome.StaleWorkOrder, CurrentVersion: work.Version);
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM counter_approval_sessions WHERE tenant_id = {tenantId} AND estimate_id = {estimateId} AND closed_at IS NULL FOR UPDATE",
            cancellationToken);
        var session = await db.CounterApprovalSessions.SingleOrDefaultAsync(
            s => s.TenantId == tenantId && s.EstimateId == estimateId && s.ClosedAt == null, cancellationToken);
        var now = time.GetUtcNow();
        if (session is null || !session.IsOpenAt(now))
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        var estimate = await db.Estimates.AsNoTracking()
            .SingleAsync(e => e.TenantId == tenantId && e.Id == estimateId, cancellationToken);
        session.Close(ApprovalCloseReason.Cancelled, now);
        await timeline.RecordEstimateAsync(
            work.Id,
            new EstimateTimelineEntry(
                EstimateTimelineKind.ApprovalClosed, estimate.Number, estimate.Version, estimate.Currency, estimate.PayableMax, null,
                session.CounterDeviceUserId, ApprovalClosedReason.Cancelled),
            staffUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ApprovalResult(ApprovalOutcome.Changed);
    }

    /// <summary>The device's own open session, for reading. It reads without a lock and never extends the session (ADR 0026, section 10).</summary>
    public async Task<CounterApprovalResponse?> ReadOpenAsync(Guid counterDeviceUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var now = time.GetUtcNow();
        var session = await db.CounterApprovalSessions.AsNoTracking().SingleOrDefaultAsync(
            s => s.TenantId == tenantId && s.CounterDeviceUserId == counterDeviceUserId && s.ClosedAt == null, cancellationToken);
        if (session is null || !session.IsOpenAt(now))
        {
            return null;
        }

        var estimate = await db.Estimates.AsNoTracking()
            .SingleOrDefaultAsync(e => e.TenantId == tenantId && e.Id == session.EstimateId, cancellationToken);
        if (estimate is null || estimate.Status != EstimateStatus.Confirmed)
        {
            return null;
        }

        var lines = await LinesAsync(estimate.Id, cancellationToken);
        return View(session, estimate, lines);
    }

    /// <summary>
    /// Records the customer's decision on the device's own session (ADR 0026, sections 9 to 11, and ADR 0013, section 4). A decided
    /// session answers the same submission with the recorded decision; any other request on it is refused.
    /// </summary>
    public async Task<ApprovalResult> DecideAsync(
        Guid sessionId, Guid counterDeviceUserId, DecisionKind decision, string digest, Guid submissionId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var now = time.GetUtcNow();
        var seen = await FindOwnAsync(sessionId, counterDeviceUserId, cancellationToken);
        if (seen is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        if (seen.ClosedAt is not null)
        {
            return await ReplayOrRefuseAsync(seen, decision, digest, submissionId, cancellationToken);
        }

        if (!seen.IsOpenAt(now))
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        // The work order is locked first. The session is then read again under its own lock, because a concurrent decision, close or
        // re-quote may have ended it while this request waited.
        var work = await timeline.LockAsync(seen.WorkOrderId, cancellationToken);
        if (work is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM counter_approval_sessions WHERE tenant_id = {tenantId} AND id = {sessionId} FOR UPDATE", cancellationToken);
        var session = await db.CounterApprovalSessions.SingleOrDefaultAsync(
            s => s.TenantId == tenantId && s.Id == sessionId && s.CounterDeviceUserId == counterDeviceUserId, cancellationToken);
        if (session is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        // The clock is read again now the locks are held: the request may have waited, and expiry must hold at the moment of the decision.
        now = time.GetUtcNow();
        if (session.ClosedAt is not null)
        {
            return await ReplayOrRefuseAsync(session, decision, digest, submissionId, cancellationToken);
        }

        if (!session.IsOpenAt(now))
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        if (!work.AcceptsEstimateChanges)
        {
            return new ApprovalResult(ApprovalOutcome.WorkOrderClosed);
        }

        var estimate = await LockEstimateAsync(session.EstimateId, cancellationToken);
        if (estimate is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        if (estimate.Status != EstimateStatus.Confirmed)
        {
            return new ApprovalResult(ApprovalOutcome.NotOpen);
        }

        if (estimate.IsExpiredAt(now))
        {
            return new ApprovalResult(ApprovalOutcome.Expired);
        }

        if (!await TermsStillApplyAsync(estimate, cancellationToken))
        {
            return new ApprovalResult(ApprovalOutcome.TermsChanged);
        }

        // The digest is recomputed from the stored rows. The customer decided on what the device showed, so it must equal both the digest
        // the device sends back and the one stored at confirmation (ADR 0026, section 11).
        var lines = await LinesAsync(estimate.Id, cancellationToken);
        var recomputed = EstimateDigest.Compute(StoredDigest.Binding(estimate, lines));
        if (recomputed != estimate.Digest || recomputed != digest)
        {
            return new ApprovalResult(ApprovalOutcome.DigestChanged);
        }

        int? supersededNumber = null;
        if (decision == DecisionKind.Approve)
        {
            // Every part this approval touches, old and new, is locked in one sort and checked before anything changes, so the answer
            // holds for the whole change (ADR 0027, R4, R8 and F3).
            var parts = await reservations.PrepareAsync(work.Id, lines, cancellationToken);
            if (parts.Refusal is { } refusal)
            {
                return new ApprovalResult(
                    refusal == PartRefusal.Archived ? ApprovalOutcome.PartArchived : ApprovalOutcome.OmitsConsumedPart);
            }

            // The approval this one replaces is ended and saved first, so that the one-approved index holds when this one is approved.
            var previous = await db.Estimates.SingleOrDefaultAsync(
                e => e.TenantId == tenantId && e.WorkOrderId == work.Id && e.Status == EstimateStatus.Approved, cancellationToken);
            if (previous is not null)
            {
                previous.Supersede(estimate.Id, now);
                supersededNumber = previous.Number;
                await db.SaveChangesAsync(cancellationToken);
            }

            estimate.Approve();

            // The earlier approval's stock goes back and this one's is reserved. A shortfall is recorded: the approval stands, and a
            // fill runs later (ADR 0027, decision 5).
            await reservations.ApplyAsync(parts, work.Id, estimate.Id, counterDeviceUserId, now, cancellationToken);
        }
        else
        {
            estimate.Decline(now);
        }

        session.Close(ApprovalCloseReason.Decided, now);
        db.Add(new EstimateDecision(
            Guid.NewGuid(), tenantId, estimate.Id, work.Id, session.Id, decision, submissionId, estimate.Digest!,
            counterDeviceUserId, session.StartedByUserId, estimate.Currency!, estimate.PayableMax!.Value,
            estimate.PricingVersion!.Value, now));
        var kind = decision == DecisionKind.Approve ? EstimateTimelineKind.Approved : EstimateTimelineKind.Declined;
        await timeline.RecordEstimateAsync(
            work.Id,
            new EstimateTimelineEntry(
                kind, estimate.Number, estimate.Version, estimate.Currency, estimate.PayableMax, supersededNumber, counterDeviceUserId),
            counterDeviceUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ApprovalResult(ApprovalOutcome.Changed, Decision: new ApprovalDecisionResponse(Wire(decision), estimate.Number));
    }

    /// <summary>The device closes its own open session without a decision (ADR 0026, section 9).</summary>
    public async Task<ApprovalResult> CloseAsync(Guid sessionId, Guid counterDeviceUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var now = time.GetUtcNow();
        var seen = await FindOwnAsync(sessionId, counterDeviceUserId, cancellationToken);
        if (seen is null || seen.ClosedAt is not null || !seen.IsOpenAt(now))
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        var work = await timeline.LockAsync(seen.WorkOrderId, cancellationToken);
        if (work is null)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM counter_approval_sessions WHERE tenant_id = {tenantId} AND id = {sessionId} FOR UPDATE", cancellationToken);
        var session = await db.CounterApprovalSessions.SingleOrDefaultAsync(
            s => s.TenantId == tenantId && s.Id == sessionId && s.CounterDeviceUserId == counterDeviceUserId, cancellationToken);
        now = time.GetUtcNow();
        if (session is null || session.ClosedAt is not null || !session.IsOpenAt(now))
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        var estimate = await db.Estimates.AsNoTracking()
            .SingleAsync(e => e.TenantId == tenantId && e.Id == session.EstimateId, cancellationToken);
        session.Close(ApprovalCloseReason.Closed, now);
        await timeline.RecordEstimateAsync(
            work.Id,
            new EstimateTimelineEntry(
                EstimateTimelineKind.ApprovalClosed, estimate.Number, estimate.Version, estimate.Currency, estimate.PayableMax, null,
                counterDeviceUserId, ApprovalClosedReason.Closed),
            counterDeviceUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ApprovalResult(ApprovalOutcome.Changed);
    }

    /// <summary>
    /// A decided session answers the same submission, decision and digest with the decision it recorded, and writes nothing. Any other
    /// request on a decided session is refused as not open. A session closed another way is not found.
    /// </summary>
    private async Task<ApprovalResult> ReplayOrRefuseAsync(
        CounterApprovalSession session, DecisionKind decision, string digest, Guid submissionId, CancellationToken cancellationToken)
    {
        if (session.ClosedReason != ApprovalCloseReason.Decided)
        {
            return new ApprovalResult(ApprovalOutcome.NotFound);
        }

        var tenantId = tenant.TenantId;
        var recorded = await db.EstimateDecisions.AsNoTracking().SingleOrDefaultAsync(
            d => d.TenantId == tenantId && d.SessionId == session.Id, cancellationToken);
        if (recorded is null || recorded.SubmissionId != submissionId || recorded.Decision != decision || recorded.Digest != digest)
        {
            return new ApprovalResult(ApprovalOutcome.NotOpen);
        }

        var number = await db.Estimates.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.Id == recorded.EstimateId)
            .Select(e => e.Number)
            .SingleAsync(cancellationToken);
        return new ApprovalResult(ApprovalOutcome.Replayed, Decision: new ApprovalDecisionResponse(Wire(decision), number));
    }

    private async Task<CounterApprovalSession?> FindOwnAsync(Guid sessionId, Guid counterDeviceUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return await db.CounterApprovalSessions.AsNoTracking().SingleOrDefaultAsync(
            s => s.TenantId == tenantId && s.Id == sessionId && s.CounterDeviceUserId == counterDeviceUserId, cancellationToken);
    }

    private Task<Guid?> WorkOrderOfAsync(Guid estimateId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.Estimates.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.Id == estimateId)
            .Select(e => (Guid?)e.WorkOrderId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Locks the estimate row and reads it as it now stands. The caller holds the work order's lock.</summary>
    private async Task<Estimate?> LockEstimateAsync(Guid estimateId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM estimates WHERE tenant_id = {tenantId} AND id = {estimateId} FOR UPDATE", cancellationToken);
        return await db.Estimates.SingleOrDefaultAsync(e => e.TenantId == tenantId && e.Id == estimateId, cancellationToken);
    }

    /// <summary>
    /// Whether the shop's currency and pricing terms are still those the estimate was confirmed with (ADR 0026, sections 8 and 10). The
    /// shop profile and the pricing terms are locked shared, so a change to either waits until this step ends.
    /// </summary>
    private async Task<bool> TermsStillApplyAsync(Estimate estimate, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM shop_profiles WHERE tenant_id = {tenantId} FOR SHARE", cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM shop_pricing_terms WHERE tenant_id = {tenantId} FOR SHARE", cancellationToken);
        var pricing = await db.ShopPricingTerms.AsNoTracking().SingleOrDefaultAsync(p => p.TenantId == tenantId, cancellationToken);
        var currency = await shopCurrency.ReadCurrencyAsync(cancellationToken);
        return pricing is not null
            && currency == estimate.Currency
            && pricing.PricingVersion == estimate.PricingVersion;
    }

    private async Task<IReadOnlyList<EstimateLine>> LinesAsync(Guid estimateId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return await db.EstimateLines.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.EstimateId == estimateId)
            .OrderBy(l => l.Position)
            .ToListAsync(cancellationToken);
    }

    private static CounterApprovalResponse View(CounterApprovalSession session, Estimate estimate, IReadOnlyList<EstimateLine> lines) =>
        new(
            session.Id,
            session.IdleExpiresAt,
            session.AbsoluteExpiresAt,
            estimate.Id,
            estimate.Number,
            estimate.Version,
            estimate.PricingVersion!.Value,
            estimate.Currency!,
            estimate.ChargeMode.ToString(),
            estimate.NoChargeReason?.ToString(),
            estimate.NoChargeNote,
            estimate.TaxMode!.Value.ToString(),
            estimate.TaxRateBasisPoints!.Value,
            estimate.TaxLabel!,
            estimate.SubtotalMin!.Value,
            estimate.SubtotalMax!.Value,
            estimate.TaxMin!.Value,
            estimate.TaxMax!.Value,
            estimate.PayableMin!.Value,
            estimate.PayableMax!.Value,
            estimate.ValidUntil!.Value,
            estimate.Digest!,
            [.. lines.Select(l => new CounterApprovalLine(
                l.Kind.ToString(), l.Description, l.Quantity, l.UnitMin, l.UnitMax, l.LineMin, l.LineMax, l.PartSku))]);

    private static string Wire(DecisionKind decision) => decision == DecisionKind.Approve ? "approve" : "decline";
}

/// <summary>The binding a confirmation computed, rebuilt from the stored estimate and its lines (ADR 0026, section 11).</summary>
internal static class StoredDigest
{
    public static EstimateBinding Binding(Estimate estimate, IReadOnlyList<EstimateLine> lines) => new(
        estimate.Id,
        estimate.Number,
        estimate.Version,
        estimate.Currency!,
        estimate.PricingVersion!.Value,
        estimate.TaxMode!.Value,
        estimate.TaxRateBasisPoints!.Value,
        estimate.TaxLabel!,
        estimate.ValidUntil!.Value,
        estimate.ChargeMode,
        estimate.NoChargeReason,
        estimate.NoChargeNote,
        [.. lines.Select(l => new DigestLine(
            l.Position, l.Kind, l.Description, l.Quantity, l.UnitMin!.Value, l.UnitMax!.Value, l.LineMin!.Value, l.LineMax!.Value,
            l.PartId, l.PartSku))],
        new EstimateTotals(
            new AmountRange(estimate.SubtotalMin!.Value, estimate.SubtotalMax!.Value),
            new AmountRange(estimate.TaxMin!.Value, estimate.TaxMax!.Value),
            new AmountRange(estimate.PayableMin!.Value, estimate.PayableMax!.Value)),
        estimate.DigestVersion);
}
