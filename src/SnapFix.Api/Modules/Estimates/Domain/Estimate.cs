using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>How an estimate's tax is treated (ADR 0026, section 3).</summary>
public enum TaxMode
{
    Exclusive,
    Inclusive,
    None,
}

/// <summary>Where an estimate is in its life (ADR 0026, section 6).</summary>
public enum EstimateStatus
{
    Draft,
    Confirmed,
    Approved,
    Declined,
    Superseded,
    Withdrawn,
    Discarded,

    /// <summary>An approved estimate whose work order has closed (ADR 0026, section 6).</summary>
    Completed,
}

/// <summary>Whether the work is charged or done without charge (ADR 0026, section 5).</summary>
public enum ChargeMode
{
    Charge,
    NoCharge,
}

/// <summary>Why work is done without charge. <see cref="NoChargeReason.Other"/> needs a note.</summary>
public enum NoChargeReason
{
    Warranty,
    Goodwill,
    Other,
}

/// <summary>A labour line copies a service; an other line is typed by staff (ADR 0026, section 2).</summary>
public enum LineKind
{
    Labour,
    Other,

    /// <summary>A spare part from the shop's catalogue, with its SKU as it stood when the line was written (ADR 0027).</summary>
    Part,
}

/// <summary>The status changes ADR 0026 section 6 permits. Anything else is refused, in the domain and in the database.</summary>
public static class EstimateTransitions
{
    private static readonly (EstimateStatus From, EstimateStatus To)[] Permitted =
    [
        (EstimateStatus.Draft, EstimateStatus.Confirmed),
        (EstimateStatus.Draft, EstimateStatus.Discarded),
        (EstimateStatus.Confirmed, EstimateStatus.Approved),
        (EstimateStatus.Confirmed, EstimateStatus.Declined),
        (EstimateStatus.Confirmed, EstimateStatus.Withdrawn),
        (EstimateStatus.Confirmed, EstimateStatus.Superseded),
        (EstimateStatus.Approved, EstimateStatus.Superseded),
        (EstimateStatus.Approved, EstimateStatus.Withdrawn),
        (EstimateStatus.Approved, EstimateStatus.Completed),
    ];

    public static bool IsPermitted(EstimateStatus from, EstimateStatus to) => Permitted.Contains((from, to));

    /// <summary>Throws when the change is not permitted. The callers check the state first, so this is a last guard.</summary>
    public static void Require(EstimateStatus from, EstimateStatus to)
    {
        if (!IsPermitted(from, to))
        {
            throw new InvalidOperationException($"An estimate cannot move from {from} to {to}.");
        }
    }
}

/// <summary>
/// One priced quote for a work order (ADR 0026). A draft is editable; once confirmed its terms, totals and lines never change.
/// Every change to it goes through a method here, so the rules hold in code as well as in the database triggers.
/// </summary>
public sealed class Estimate : ITenantOwned
{
    private Estimate()
    {
    }

    public Estimate(Guid id, Guid tenantId, Guid workOrderId, int number, Guid createdByUserId, DateTimeOffset createdAt)
    {
        Id = id;
        TenantId = tenantId;
        WorkOrderId = workOrderId;
        Number = number;
        Status = EstimateStatus.Draft;
        Version = 1;
        ChargeMode = ChargeMode.Charge;
        CreatedByUserId = createdByUserId;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    /// <summary>1, 2, ... per work order. Unique with the work order.</summary>
    public int Number { get; private set; }

    public EstimateStatus Status { get; private set; }

    /// <summary>How many times the draft has been edited, starting at 1. Callers name the version they saw.</summary>
    public long Version { get; private set; }

    public ChargeMode ChargeMode { get; private set; }

    public NoChargeReason? NoChargeReason { get; private set; }

    public string? NoChargeNote { get; private set; }

    /// <summary>The shop's currency, set at confirmation (ISO 4217).</summary>
    public string? Currency { get; private set; }

    /// <summary>The pricing version the estimate was confirmed under.</summary>
    public int? PricingVersion { get; private set; }

    public TaxMode? TaxMode { get; private set; }

    public int? TaxRateBasisPoints { get; private set; }

    public string? TaxLabel { get; private set; }

    public decimal? SubtotalMin { get; private set; }

    public decimal? SubtotalMax { get; private set; }

    public decimal? TaxMin { get; private set; }

    public decimal? TaxMax { get; private set; }

    /// <summary>The minimum amount payable. Shown beside the maximum, never in its place.</summary>
    public decimal? PayableMin { get; private set; }

    /// <summary>The price limit: the most the customer may agree to pay (ADR 0026, section 4).</summary>
    public decimal? PayableMax { get; private set; }

    /// <summary>The instant after which the estimate may not be approved (ADR 0026, section 7). UTC, to the second.</summary>
    public DateTimeOffset? ValidUntil { get; private set; }

    /// <summary>SHA-256 of the canonical rendering of what was shown (ADR 0026, section 11), lower-case hex.</summary>
    public string? Digest { get; private set; }

    /// <summary>The digest version (ADR 0027, F4). 1 for estimates confirmed before part lines existed; 2 for every new one.</summary>
    public int DigestVersion { get; private set; } = 1;

    public Guid CreatedByUserId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? ConfirmedByUserId { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    /// <summary>When the estimate stopped being the work order's open quote: superseded, withdrawn, declined or discarded.</summary>
    public DateTimeOffset? EndedAt { get; private set; }

    public Guid? SupersededByEstimateId { get; private set; }

    /// <summary>Why the estimate was withdrawn. Staff text, or the system's reason for a return to the desk.</summary>
    public string? WithdrawnReason { get; private set; }

    /// <summary>Replaces the draft's charge terms and counts one more edit. The caller replaces the lines and checks the draft is open.</summary>
    public void EditDraft(ChargeMode chargeMode, NoChargeReason? reason, string? note)
    {
        RequireStatus(EstimateStatus.Draft);
        ChargeMode = chargeMode;
        NoChargeReason = reason;
        NoChargeNote = note;
        Version++;
    }

    /// <summary>Throws the draft away. Its number is not reused.</summary>
    public void Discard(DateTimeOffset at)
    {
        Transition(EstimateStatus.Discarded);
        EndedAt = at;
    }

    /// <summary>
    /// Confirms the draft with the terms, totals and digest that were shown. The caller has checked every rule and computed the
    /// totals and the digest.
    /// </summary>
    public void Confirm(
        Guid confirmedByUserId, DateTimeOffset at, DateTimeOffset validUntil, string currency, TaxTerms terms,
        EstimateTotals totals, string digest, int digestVersion = 1)
    {
        Transition(EstimateStatus.Confirmed);
        ConfirmedByUserId = confirmedByUserId;
        ConfirmedAt = at;
        ValidUntil = validUntil;
        Currency = currency;
        PricingVersion = terms.PricingVersion;
        TaxMode = terms.Mode;
        TaxRateBasisPoints = terms.RateBasisPoints;
        TaxLabel = terms.Label;
        SubtotalMin = totals.Subtotal.Min;
        SubtotalMax = totals.Subtotal.Max;
        TaxMin = totals.Tax.Min;
        TaxMax = totals.Tax.Max;
        PayableMin = totals.Payable.Min;
        PayableMax = totals.Payable.Max;
        Digest = digest;
        DigestVersion = digestVersion;
    }

    /// <summary>A re-quote: this confirmed estimate is replaced by the one that was just confirmed. Its record is kept.</summary>
    public void Supersede(Guid byEstimateId, DateTimeOffset at)
    {
        Transition(EstimateStatus.Superseded);
        SupersededByEstimateId = byEstimateId;
        EndedAt = at;
    }

    /// <summary>Takes a confirmed estimate back, with its reason, because the work order has moved on or staff withdrew it.</summary>
    public void Withdraw(string reason, DateTimeOffset at)
    {
        Transition(EstimateStatus.Withdrawn);
        WithdrawnReason = reason;
        EndedAt = at;
    }

    /// <summary>The customer approved this confirmed estimate. It becomes the work order's authority; an approval has no end time.</summary>
    public void Approve() => Transition(EstimateStatus.Approved);

    /// <summary>The customer declined this confirmed estimate. The decision is final for this estimate.</summary>
    public void Decline(DateTimeOffset at)
    {
        Transition(EstimateStatus.Declined);
        EndedAt = at;
    }

    /// <summary>The work order closed, so its approved estimate is complete.</summary>
    public void Complete(DateTimeOffset at)
    {
        Transition(EstimateStatus.Completed);
        EndedAt = at;
    }

    /// <summary>Whether the stored validity has passed. Derived from the stored instant; nothing writes it when it passes.</summary>
    public bool IsExpiredAt(DateTimeOffset now) => ValidUntil is { } until && now >= until;

    private void RequireStatus(EstimateStatus expected)
    {
        if (Status != expected)
        {
            throw new InvalidOperationException($"The estimate is {Status}, not {expected}.");
        }
    }

    private void Transition(EstimateStatus to)
    {
        EstimateTransitions.Require(Status, to);
        Status = to;
    }
}

/// <summary>
/// One line of an estimate. Its position is 1 to 50 within the estimate. Labour lines keep a reference to their service for
/// history only; they never read the service again (ADR 0026, section 2, AC4).
/// </summary>
public sealed class EstimateLine : ITenantOwned
{
    private EstimateLine()
    {
    }

    public EstimateLine(Guid id, Guid tenantId, Guid estimateId, int position, LineDraft draft)
    {
        Id = id;
        TenantId = tenantId;
        EstimateId = estimateId;
        Position = position;
        Kind = draft.Kind;
        Description = draft.Description;
        ServiceId = draft.ServiceId;
        Quantity = draft.Quantity;
        UnitMin = draft.UnitMin;
        UnitMax = draft.UnitMax;
        LineMin = draft.UnitMin * draft.Quantity;
        LineMax = draft.UnitMax * draft.Quantity;
        PartId = draft.PartId;
        PartSku = draft.PartSku;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid EstimateId { get; private set; }

    /// <summary>From 1, in the order shown.</summary>
    public int Position { get; private set; }

    public LineKind Kind { get; private set; }

    /// <summary>Plain staff text of 1 to 200 characters; for a labour line, the service's name at the time it was copied.</summary>
    public string Description { get; private set; } = string.Empty;

    /// <summary>The service a labour line was copied from, for history. Null for an other line.</summary>
    public Guid? ServiceId { get; private set; }

    public int Quantity { get; private set; }

    /// <summary>The unit price's minimum. Null while a line is not yet priced; confirmation refuses that.</summary>
    public decimal? UnitMin { get; private set; }

    public decimal? UnitMax { get; private set; }

    /// <summary>The quantity times <see cref="UnitMin"/>.</summary>
    public decimal? LineMin { get; private set; }

    public decimal? LineMax { get; private set; }

    /// <summary>The catalogue part a part line uses. Null for every other kind (ADR 0027).</summary>
    public Guid? PartId { get; private set; }

    /// <summary>The part's SKU when the line was written. Never changes: a SKU is immutable (ADR 0027, D17).</summary>
    public string? PartSku { get; private set; }
}

/// <summary>A line as it will be stored: validated by <see cref="EstimateRules"/>, with the service's terms already copied.</summary>
public sealed record LineDraft(
    LineKind Kind, string Description, Guid? ServiceId, int Quantity, decimal? UnitMin, decimal? UnitMax,
    Guid? PartId = null, string? PartSku = null);
