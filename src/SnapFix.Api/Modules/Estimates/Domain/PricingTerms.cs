using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>The tax treatment an estimate was confirmed under: the pricing version and the terms that version held.</summary>
/// <param name="PricingVersion">The version of the shop's pricing terms that was current.</param>
/// <param name="Mode">Exclusive, Inclusive or None.</param>
/// <param name="RateBasisPoints">The rate, 0 to 10,000.</param>
/// <param name="Label">The tax's name as shown, 1 to 20 characters.</param>
public sealed record TaxTerms(int PricingVersion, TaxMode Mode, int RateBasisPoints, string Label);

/// <summary>The tax values of the shop's pricing terms, as one unit so that a change can record what it replaced.</summary>
public sealed record PricingTermsValues(TaxMode TaxMode, int TaxRateBasisPoints, string TaxLabel);

/// <summary>
/// The shop's tax treatment (ADR 0026, decision 3). There is no default: until the owner records it, the shop has none and no
/// estimate can be confirmed. Each change moves the pricing version on by one. The currency is not stored here; it is the shop
/// profile's (ISO 4217), and an estimate records it when it is confirmed.
/// </summary>
public sealed class PricingTerms : ITenantOwned
{
    private PricingTerms()
    {
    }

    public PricingTerms(Guid tenantId, PricingTermsValues values)
    {
        TenantId = tenantId;
        TaxMode = values.TaxMode;
        TaxRateBasisPoints = values.TaxRateBasisPoints;
        TaxLabel = values.TaxLabel;
        PricingVersion = 1;
    }

    public Guid TenantId { get; private set; }

    public TaxMode TaxMode { get; private set; }

    public int TaxRateBasisPoints { get; private set; }

    public string TaxLabel { get; private set; } = string.Empty;

    /// <summary>Starts at 1 and increases with each change.</summary>
    public int PricingVersion { get; private set; }

    public PricingTermsValues Values => new(TaxMode, TaxRateBasisPoints, TaxLabel);

    public void Change(PricingTermsValues values)
    {
        TaxMode = values.TaxMode;
        TaxRateBasisPoints = values.TaxRateBasisPoints;
        TaxLabel = values.TaxLabel;
        PricingVersion++;
    }
}

public enum PricingTermsChangeAction
{
    Created,
    Updated,
}

/// <summary>
/// One change to the pricing terms, written in the same transaction as the change. Append-only: a database trigger refuses
/// UPDATE, DELETE and TRUNCATE. It holds the values before and after, and the actor, and nothing about any customer.
/// </summary>
public sealed class PricingTermsChange : ITenantOwned
{
    private PricingTermsChange()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public PricingTermsChangeAction Action { get; private set; }

    public Guid ActorUserId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>The pricing version after this change.</summary>
    public int PricingVersion { get; private set; }

    public TaxMode? BeforeTaxMode { get; private set; }

    public int? BeforeTaxRateBasisPoints { get; private set; }

    public string? BeforeTaxLabel { get; private set; }

    public TaxMode AfterTaxMode { get; private set; }

    public int AfterTaxRateBasisPoints { get; private set; }

    public string AfterTaxLabel { get; private set; } = string.Empty;

    public static PricingTermsChange Record(
        Guid tenantId, PricingTermsChangeAction action, Guid actorUserId, DateTimeOffset occurredAt, int pricingVersion,
        PricingTermsValues? before, PricingTermsValues after) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Action = action,
            ActorUserId = actorUserId,
            OccurredAt = occurredAt,
            PricingVersion = pricingVersion,
            BeforeTaxMode = before?.TaxMode,
            BeforeTaxRateBasisPoints = before?.TaxRateBasisPoints,
            BeforeTaxLabel = before?.TaxLabel,
            AfterTaxMode = after.TaxMode,
            AfterTaxRateBasisPoints = after.TaxRateBasisPoints,
            AfterTaxLabel = after.TaxLabel,
        };
}
