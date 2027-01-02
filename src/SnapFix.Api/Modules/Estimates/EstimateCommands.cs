using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.Inventory.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>How an estimate change ended (ADR 0026, decisions 6 to 9).</summary>
internal enum EstimateOutcome
{
    Changed,
    NotFound,

    /// <summary>A draft change by someone who is neither the assignee nor an owner.</summary>
    NotTheTechnician,

    /// <summary>The work order's version is not the one the caller saw. Nothing was written.</summary>
    StaleWorkOrder,

    /// <summary>The work order is not Diagnosing or InRepair.</summary>
    WorkOrderClosed,

    /// <summary>The estimate's version is not the one the caller saw. Nothing was written.</summary>
    StaleEstimate,

    /// <summary>The estimate is not in the status this change needs.</summary>
    NotOpen,

    /// <summary>The work order already has an open draft.</summary>
    DraftExists,

    /// <summary>The shop has not recorded its pricing terms.</summary>
    PricingTermsRequired,

    /// <summary>The shop profile is missing, which is a data fault.</summary>
    ShopProfileMissing,

    /// <summary>
    /// The estimate cannot be saved or confirmed as it stands: a copied price with more than two decimal places, a line total above
    /// the cap, no line, a line without valid amounts, or a total above the cap (ADR 0026, section 17). Nothing is written.
    /// </summary>
    Incomplete,

    /// <summary>The input is not valid.</summary>
    Invalid,

    /// <summary>The pilot flags do not allow confirmation here.</summary>
    NotEnabled,

    /// <summary>A part on the draft was archived after it was added, so the estimate could not be approved (ADR 0027, F7).</summary>
    PartArchived,
}

/// <param name="Outcome">How the change ended.</param>
/// <param name="Estimate">The estimate, when the change was written.</param>
/// <param name="CurrentVersion">For a stale request: the version now current.</param>
/// <param name="Errors">For an invalid input or an incomplete estimate: the field errors.</param>
internal sealed record EstimateResult(
    EstimateOutcome Outcome,
    Estimate? Estimate = null,
    long? CurrentVersion = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);

/// <summary>
/// The staff changes to a work order's estimates (ADR 0026). Each runs in its request's transaction: the tenant filter commits on
/// success and rolls back on a refusal. Every change takes the work order's row lock first, then the estimate's row, then reads
/// both as they now stand, and checks them in the order the ADR gives. A refused change writes nothing. A change that is written
/// adds exactly one timeline event and advances the work order's version by one (ADR 0026, section 15).
/// </summary>
internal sealed class EstimateCommands(
    AppDbContext db,
    ITenantContext tenant,
    IWorkOrderTimeline timeline,
    IShopConfigurationReader shopConfiguration,
    IShopCurrencyReader shopCurrency,
    IStockLedger stock,
    TimeProvider time,
    IOptions<EstimateOptions> options)
{
    /// <summary>The longest reason recorded when an estimate is withdrawn.</summary>
    public const int MaxReasonLength = 200;

    public async Task<EstimateResult> CreateDraftAsync(
        Guid workOrderId, long expectedVersion, Guid actorUserId, bool actorIsOwner, CancellationToken cancellationToken)
    {
        var work = await timeline.LockAsync(workOrderId, cancellationToken);
        if (work is null)
        {
            return new EstimateResult(EstimateOutcome.NotFound);
        }

        if (!MayAct(work, actorUserId, actorIsOwner))
        {
            return new EstimateResult(EstimateOutcome.NotTheTechnician);
        }

        if (work.Version != expectedVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleWorkOrder, CurrentVersion: work.Version);
        }

        if (!work.AcceptsEstimateChanges)
        {
            return new EstimateResult(EstimateOutcome.WorkOrderClosed);
        }

        var tenantId = tenant.TenantId;
        if (await db.Estimates.AnyAsync(e => e.WorkOrderId == workOrderId && e.Status == EstimateStatus.Draft, cancellationToken))
        {
            return new EstimateResult(EstimateOutcome.DraftExists);
        }

        // A number is never reused, so the next one follows the highest number the work order has had, discarded drafts included.
        var highest = await db.Estimates.Where(e => e.WorkOrderId == workOrderId).MaxAsync(e => (int?)e.Number, cancellationToken);
        var estimate = new Estimate(
            Guid.CreateVersion7(), tenantId, workOrderId, (highest ?? 0) + 1, actorUserId, time.GetUtcNow());
        db.Add(estimate);
        await timeline.RecordEstimateAsync(
            workOrderId,
            new EstimateTimelineEntry(EstimateTimelineKind.Drafted, estimate.Number, estimate.Version, null, null, null),
            actorUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new EstimateResult(EstimateOutcome.Changed, estimate);
    }

    public async Task<EstimateResult> EditDraftAsync(
        Guid estimateId,
        long expectedVersion,
        long estimateVersion,
        string chargeMode,
        string? noChargeReason,
        string? noChargeNote,
        IReadOnlyList<EstimateLineRequest> lines,
        Guid actorUserId,
        bool actorIsOwner,
        CancellationToken cancellationToken)
    {
        var (work, estimate) = await LockAsync(estimateId, cancellationToken);
        if (work is null || estimate is null)
        {
            return new EstimateResult(EstimateOutcome.NotFound);
        }

        if (!MayAct(work, actorUserId, actorIsOwner))
        {
            return new EstimateResult(EstimateOutcome.NotTheTechnician);
        }

        if (work.Version != expectedVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleWorkOrder, CurrentVersion: work.Version);
        }

        if (!work.AcceptsEstimateChanges)
        {
            return new EstimateResult(EstimateOutcome.WorkOrderClosed);
        }

        if (estimate.Status != EstimateStatus.Draft)
        {
            return new EstimateResult(EstimateOutcome.NotOpen);
        }

        if (estimate.Version != estimateVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleEstimate, CurrentVersion: estimate.Version);
        }

        var prepared = await PrepareAsync(chargeMode, noChargeReason, noChargeNote, lines, cancellationToken);
        if (prepared.Refusal is not null)
        {
            return prepared.Refusal;
        }

        // The draft's lines are replaced as one set. The deletion runs now, so the new lines never meet the old ones' positions.
        var tenantId = tenant.TenantId;
        estimate.EditDraft(prepared.Mode!.Value, prepared.Reason, prepared.Note);
        await db.EstimateLines.Where(l => l.TenantId == tenantId && l.EstimateId == estimateId).ExecuteDeleteAsync(cancellationToken);
        for (var index = 0; index < prepared.Lines!.Count; index++)
        {
            db.Add(new EstimateLine(Guid.CreateVersion7(), tenantId, estimateId, index + 1, prepared.Lines[index]));
        }

        await timeline.RecordEstimateAsync(
            work.Id,
            new EstimateTimelineEntry(EstimateTimelineKind.Changed, estimate.Number, estimate.Version, null, null, null),
            actorUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new EstimateResult(EstimateOutcome.Changed, estimate);
    }

    /// <summary>
    /// Discards a draft. Any owner or staff account may discard it, and so may the assignee (ADR 0026, section 9). The work order
    /// must be Diagnosing or InRepair.
    /// </summary>
    public async Task<EstimateResult> DiscardAsync(
        Guid estimateId, long expectedVersion, long estimateVersion, Guid actorUserId, CancellationToken cancellationToken)
    {
        var (work, estimate) = await LockAsync(estimateId, cancellationToken);
        if (work is null || estimate is null)
        {
            return new EstimateResult(EstimateOutcome.NotFound);
        }

        if (work.Version != expectedVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleWorkOrder, CurrentVersion: work.Version);
        }

        if (!work.AcceptsEstimateChanges)
        {
            return new EstimateResult(EstimateOutcome.WorkOrderClosed);
        }

        if (estimate.Status != EstimateStatus.Draft)
        {
            return new EstimateResult(EstimateOutcome.NotOpen);
        }

        if (estimate.Version != estimateVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleEstimate, CurrentVersion: estimate.Version);
        }

        estimate.Discard(time.GetUtcNow());
        await timeline.RecordEstimateAsync(
            work.Id,
            new EstimateTimelineEntry(EstimateTimelineKind.Discarded, estimate.Number, estimate.Version, null, null, null),
            actorUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new EstimateResult(EstimateOutcome.Changed, estimate);
    }

    /// <summary>
    /// Confirms a draft: it fixes the lines, the terms and the totals, supersedes the work order's confirmed estimate if it has one,
    /// and stores the digest. Every refusal is one of the <see cref="EstimateOutcome"/> values, and writes nothing.
    /// </summary>
    /// <param name="estimateId">The draft to confirm.</param>
    /// <param name="expectedVersion">The work order's version the caller saw.</param>
    /// <param name="estimateVersion">The draft's version the caller saw.</param>
    /// <param name="validUntil">When the customer's approval lapses. It must be after now, and within the configured days.</param>
    /// <param name="pilotEnabled">
    /// Whether the pilot flags allow confirmation here: always outside development and testing, and otherwise only once the owner
    /// has recorded both decisions (ADR 0026, section 14).
    /// </param>
    /// <param name="actorUserId">The staff account that confirms.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    public async Task<EstimateResult> ConfirmAsync(
        Guid estimateId,
        long expectedVersion,
        long estimateVersion,
        DateTimeOffset validUntil,
        bool pilotEnabled,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var (work, estimate) = await LockAsync(estimateId, cancellationToken);
        if (work is null || estimate is null)
        {
            return new EstimateResult(EstimateOutcome.NotFound);
        }

        if (work.Version != expectedVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleWorkOrder, CurrentVersion: work.Version);
        }

        if (!work.AcceptsEstimateChanges)
        {
            return new EstimateResult(EstimateOutcome.WorkOrderClosed);
        }

        if (estimate.Status != EstimateStatus.Draft)
        {
            return new EstimateResult(EstimateOutcome.NotOpen);
        }

        if (estimate.Version != estimateVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleEstimate, CurrentVersion: estimate.Version);
        }

        // The pricing terms are read under a shared lock, taken after the work order and the estimate: a change to them waits until
        // this confirmation ends (ADR 0026, lock order).
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM shop_pricing_terms WHERE tenant_id = {tenantId} FOR SHARE", cancellationToken);
        var pricing = await db.ShopPricingTerms.AsNoTracking().SingleOrDefaultAsync(p => p.TenantId == tenantId, cancellationToken);
        if (pricing is null)
        {
            return new EstimateResult(EstimateOutcome.PricingTermsRequired);
        }

        var currency = await shopCurrency.ReadCurrencyAsync(cancellationToken);
        if (currency is null)
        {
            return new EstimateResult(EstimateOutcome.ShopProfileMissing);
        }

        var lines = await db.EstimateLines.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.EstimateId == estimateId)
            .OrderBy(l => l.Position)
            .ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!EstimateRules.LinesCanBeConfirmed(lines.Select(l => (l.UnitMin, l.UnitMax)).ToList()))
        {
            errors["lines"] = ["Add at least one line, and give every line a price before the estimate is confirmed."];
        }

        foreach (var (key, messages) in EstimateRules.ChargeErrors(estimate.ChargeMode, estimate.NoChargeReason, estimate.NoChargeNote))
        {
            errors[key] = messages;
        }

        if (!EstimateRules.ValidityAllowed(now, validUntil, options.Value.MaxValidityDays))
        {
            errors["validUntil"] = [$"Choose a time after now and no more than {options.Value.MaxValidityDays} days ahead."];
        }

        if (errors.Count > 0)
        {
            return new EstimateResult(EstimateOutcome.Incomplete, Errors: errors);
        }

        if (!pilotEnabled)
        {
            return new EstimateResult(EstimateOutcome.NotEnabled);
        }

        // An archived part cannot be approved, so it is refused here too. Its flag is read under its shared lock, taken after the terms:
        // an archive either finished first and is seen, or waits until this confirmation ends (ADR 0027, F7 and F16).
        var parts = await stock.ReadPartsSharedAsync(PartsOf(lines.Select(l => l.PartId)), cancellationToken);
        if (parts.Values.Any(p => p.Archived))
        {
            return new EstimateResult(EstimateOutcome.PartArchived);
        }

        // Totals are computed from the stored lines, in decimal, and each is checked against the column's limit (ADR 0026, section 3).
        var subtotal = new AmountRange(lines.Sum(l => l.LineMin!.Value), lines.Sum(l => l.LineMax!.Value));
        var totals = EstimateMoney.Totals(pricing.TaxMode, pricing.TaxRateBasisPoints, subtotal);
        if (!EstimateRules.TotalsFitColumns(totals) || lines.Any(l => l.LineMax > EstimateMoney.MaxAmount))
        {
            return new EstimateResult(
                EstimateOutcome.Incomplete,
                Errors: new Dictionary<string, string[]>
                {
                    ["total"] = [$"The estimate is larger than the shop records (at most {EstimateMoney.MaxAmount:0.00})."],
                });
        }

        if (!EstimateRules.ChargeMatchesTotal(estimate.ChargeMode, totals.Payable.Max))
        {
            return new EstimateResult(
                EstimateOutcome.Incomplete,
                Errors: new Dictionary<string, string[]> { ["charge"] = ["A zero total must be no charge, and a no-charge estimate must total zero."] });
        }

        var validity = EstimateRules.ToWholeSecondUtc(validUntil);
        var binding = new EstimateBinding(
            estimate.Id,
            estimate.Number,
            estimate.Version,
            currency,
            pricing.PricingVersion,
            pricing.TaxMode,
            pricing.TaxRateBasisPoints,
            pricing.TaxLabel,
            validity,
            estimate.ChargeMode,
            estimate.NoChargeReason,
            estimate.NoChargeNote,
            [.. lines.Select(l => new DigestLine(
                l.Position, l.Kind, l.Description, l.Quantity, l.UnitMin!.Value, l.UnitMax!.Value, l.LineMin!.Value, l.LineMax!.Value,
                l.PartId, l.PartSku))],
            totals,
            EstimateDigest.CurrentVersion);
        var digest = EstimateDigest.Compute(binding);

        // The confirmed estimate is superseded first, and saved, so that the one-confirmed index holds when the new one is confirmed.
        int? supersededNumber = null;
        var current = await db.Estimates.SingleOrDefaultAsync(
            e => e.TenantId == tenantId && e.WorkOrderId == work.Id && e.Status == EstimateStatus.Confirmed, cancellationToken);
        if (current is not null)
        {
            current.Supersede(estimate.Id, now);
            await ApprovalSessionEnds.EndForEstimateAsync(db, tenantId, current.Id, now, cancellationToken);
            supersededNumber = current.Number;
            await db.SaveChangesAsync(cancellationToken);
        }

        estimate.Confirm(
            actorUserId, now, validity, currency,
            new TaxTerms(pricing.PricingVersion, pricing.TaxMode, pricing.TaxRateBasisPoints, pricing.TaxLabel),
            totals, digest, EstimateDigest.CurrentVersion);
        await timeline.RecordEstimateAsync(
            work.Id,
            new EstimateTimelineEntry(
                EstimateTimelineKind.Confirmed, estimate.Number, estimate.Version, currency, totals.Payable.Max, supersededNumber),
            actorUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new EstimateResult(EstimateOutcome.Changed, estimate);
    }

    public async Task<EstimateResult> WithdrawAsync(
        Guid estimateId, long expectedVersion, long estimateVersion, string reason, Guid actorUserId, CancellationToken cancellationToken)
    {
        var (work, estimate) = await LockAsync(estimateId, cancellationToken);
        if (work is null || estimate is null)
        {
            return new EstimateResult(EstimateOutcome.NotFound);
        }

        if (work.Version != expectedVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleWorkOrder, CurrentVersion: work.Version);
        }

        if (!work.AcceptsEstimateChanges)
        {
            return new EstimateResult(EstimateOutcome.WorkOrderClosed);
        }

        if (estimate.Status != EstimateStatus.Confirmed)
        {
            return new EstimateResult(EstimateOutcome.NotOpen);
        }

        if (estimate.Version != estimateVersion)
        {
            return new EstimateResult(EstimateOutcome.StaleEstimate, CurrentVersion: estimate.Version);
        }

        var trimmed = reason.Trim();
        if (trimmed.Length is 0 or > MaxReasonLength)
        {
            return new EstimateResult(
                EstimateOutcome.Invalid,
                Errors: new Dictionary<string, string[]> { ["reason"] = [$"Give a reason of 1 to {MaxReasonLength} characters."] });
        }

        var now = time.GetUtcNow();
        estimate.Withdraw(trimmed, now);
        await ApprovalSessionEnds.EndForEstimateAsync(db, tenant.TenantId, estimate.Id, now, cancellationToken);
        await timeline.RecordEstimateAsync(
            work.Id,
            new EstimateTimelineEntry(
                EstimateTimelineKind.Withdrawn, estimate.Number, estimate.Version, estimate.Currency, estimate.PayableMax, null),
            actorUserId,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new EstimateResult(EstimateOutcome.Changed, estimate);
    }

    /// <summary>Drafting and editing lines are for the assignee or an owner (ADR 0026, section 9). Discard, confirmation and withdrawal need only staff.</summary>
    private static bool MayAct(LockedWorkOrder work, Guid actorUserId, bool actorIsOwner) =>
        actorIsOwner || work.TechnicianUserId == actorUserId;

    /// <summary>
    /// Takes the work order's row lock, then the estimate's row, and reads both. The work order is found first, from the estimate, so
    /// the lock order holds: the work order, then the estimate.
    /// </summary>
    private async Task<(LockedWorkOrder? Work, Estimate? Estimate)> LockAsync(Guid estimateId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var workOrderId = await db.Estimates.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.Id == estimateId)
            .Select(e => (Guid?)e.WorkOrderId)
            .SingleOrDefaultAsync(cancellationToken);
        if (workOrderId is null)
        {
            return (null, null);
        }

        var work = await timeline.LockAsync(workOrderId.Value, cancellationToken);
        if (work is null)
        {
            return (null, null);
        }

        // The work order's open approval session, if it has one, is locked before the estimate rows (ADR 0026, section 10).
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM counter_approval_sessions WHERE tenant_id = {tenantId} AND work_order_id = {work.Id} AND closed_at IS NULL FOR UPDATE",
            cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM estimates WHERE tenant_id = {tenantId} AND id = {estimateId} FOR UPDATE", cancellationToken);
        var estimate = await db.Estimates.SingleOrDefaultAsync(e => e.TenantId == tenantId && e.Id == estimateId, cancellationToken);
        return estimate is null ? (null, null) : (work, estimate);
    }

    /// <summary>The draft's charge and lines, checked and copied. A refused draft writes nothing.</summary>
    private async Task<Prepared> PrepareAsync(
        string chargeMode,
        string? noChargeReason,
        string? noChargeNote,
        IReadOnlyList<EstimateLineRequest> requests,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!Enum.TryParse<ChargeMode>(chargeMode, ignoreCase: false, out var mode) || !Enum.IsDefined(mode))
        {
            errors["chargeMode"] = ["Choose Charge or NoCharge."];
        }

        NoChargeReason? reason = null;
        if (noChargeReason is not null)
        {
            if (Enum.TryParse<NoChargeReason>(noChargeReason, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed))
            {
                reason = parsed;
            }
            else
            {
                errors["noChargeReason"] = ["Choose Warranty, Goodwill or Other."];
            }
        }

        var note = string.IsNullOrWhiteSpace(noChargeNote) ? null : noChargeNote.Trim();
        foreach (var (key, messages) in EstimateRules.ChargeErrors(mode, reason, note))
        {
            errors[key] = messages;
        }

        if (requests.Count > EstimateRules.MaxLines)
        {
            // Refused before the lines are read, so an oversized draft cannot hold the locks of many parts.
            errors["lines"] = [$"An estimate has at most {EstimateRules.MaxLines} lines."];
            return Prepared.Refuse(new EstimateResult(EstimateOutcome.Invalid, Errors: errors));
        }

        var serviceIds = requests
            .Where(r => r.Kind == nameof(LineKind.Labour) && r.ServiceId is not null)
            .Select(r => r.ServiceId!.Value)
            .Distinct()
            .ToList();
        var services = serviceIds.Count == 0
            ? new Dictionary<Guid, Shops.Contracts.ServiceTerms>()
            : (await shopConfiguration.ReadServicesAsync(serviceIds, cancellationToken)).ToDictionary(s => s.Key, s => s.Value);

        // Each part's archived flag is read under its shared lock, all of them in one order (ADR 0027, F7).
        var parts = await stock.ReadPartsSharedAsync(
            PartsOf(requests.Where(r => r.Kind == nameof(LineKind.Part)).Select(r => r.PartId)), cancellationToken);

        var copyRefused = false;
        var lines = new List<LineDraft>();
        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index];
            var prefix = $"lines[{index}]";
            if (!Enum.TryParse<LineKind>(request.Kind, ignoreCase: false, out var kind) || !Enum.IsDefined(kind))
            {
                errors[$"{prefix}.kind"] = ["Choose Labour, Other or Part."];
                continue;
            }

            var quantity = request.Quantity ?? 1;
            if (kind == LineKind.Labour)
            {
                if (request.ServiceId is not { } serviceId)
                {
                    errors[$"{prefix}.serviceId"] = ["Choose the service this line is for."];
                    continue;
                }

                if (!services.TryGetValue(serviceId, out var service))
                {
                    errors[$"{prefix}.serviceId"] = ["Choose a service SnapFix knows, which is not archived."];
                    continue;
                }

                // A priced service copies its name and price now, so a later change to the service does not alter the estimate.
                // A service with no price takes the amounts staff enter, before confirmation.
                if (service.Estimate.Kind == EstimateKind.Priced)
                {
                    if (!EstimateRules.PriceCanBeCopied(service.Estimate.Min, service.Estimate.Max))
                    {
                        copyRefused = true;
                        continue;
                    }

                    lines.Add(new LineDraft(kind, service.Name.Trim(), serviceId, quantity, service.Estimate.Min, service.Estimate.Max));
                }
                else
                {
                    lines.Add(new LineDraft(kind, service.Name.Trim(), serviceId, quantity, request.UnitMin, request.UnitMax));
                }

                MergeErrors(errors, EstimateRules.LineErrors(lines[^1], index));
                continue;
            }

            // A part line names a catalogue part. It copies the part's name and SKU now, so the estimate shows and binds what was chosen
            // (ADR 0027, F4). Staff enter its price, as a part has none. An archived part takes no new line (ADR 0027, R8).
            if (kind == LineKind.Part)
            {
                if (request.PartId is not { } partId)
                {
                    errors[$"{prefix}.partId"] = ["Choose the part this line is for."];
                    continue;
                }

                if (!parts.TryGetValue(partId, out var part) || part.Archived)
                {
                    errors[$"{prefix}.partId"] = ["Choose a part SnapFix knows, which is not archived."];
                    continue;
                }

                var partLine = new LineDraft(kind, part.Name, null, quantity, request.UnitMin, request.UnitMax, part.PartId, part.Sku);
                lines.Add(partLine);
                MergeErrors(errors, EstimateRules.LineErrors(partLine, index));
                continue;
            }

            var draft = new LineDraft(kind, (request.Description ?? string.Empty).Trim(), null, quantity, request.UnitMin, request.UnitMax);
            lines.Add(draft);
            MergeErrors(errors, EstimateRules.LineErrors(draft, index));
        }

        if (errors.Count > 0)
        {
            return Prepared.Refuse(new EstimateResult(EstimateOutcome.Invalid, Errors: errors));
        }

        // A copied price with more than two places, or a line total the column cannot hold, is estimate-incomplete (ADR 0026, section
        // 17). Nothing is written.
        var incomplete = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (copyRefused)
        {
            incomplete["lines"] = ["A service's price has more than two decimal places, so the line cannot be copied."];
        }

        for (var index = 0; index < lines.Count; index++)
        {
            if (!EstimateRules.LineTotalFits(lines[index]))
            {
                incomplete[$"lines[{index}].unitMax"] = ["The line's total is larger than the shop records."];
            }
        }

        if (incomplete.Count > 0)
        {
            return Prepared.Refuse(new EstimateResult(EstimateOutcome.Incomplete, Errors: incomplete));
        }

        return Prepared.Accept(mode, reason, note, lines);
    }

    private static List<Guid> PartsOf(IEnumerable<Guid?> partIds) => [.. partIds.OfType<Guid>().Distinct()];

    private static void MergeErrors(Dictionary<string, string[]> into, Dictionary<string, string[]> from)
    {
        foreach (var (key, messages) in from)
        {
            into[key] = messages;
        }
    }

    /// <summary>The validated draft, or the refusal that says why it was not taken.</summary>
    private sealed record Prepared(
        ChargeMode? Mode, NoChargeReason? Reason, string? Note, IReadOnlyList<LineDraft>? Lines, EstimateResult? Refusal)
    {
        public static Prepared Refuse(EstimateResult refusal) => new(null, null, null, null, refusal);

        public static Prepared Accept(ChargeMode mode, NoChargeReason? reason, string? note, IReadOnlyList<LineDraft> lines) =>
            new(mode, reason, note, lines, null);
    }
}
