namespace SnapFix.Api.Modules.Estimates.Contracts;

/// <summary>The shop's pricing terms. The currency comes from the shop profile and is read-only here (ADR 0026).</summary>
/// <param name="Configured">Whether the shop has recorded its terms. An estimate cannot be confirmed until it has.</param>
/// <param name="PricingVersion">Counts the changes to the terms; 0 until they are recorded.</param>
/// <param name="TaxMode">The tax treatment, or none until the terms are recorded.</param>
/// <param name="TaxRateBasisPoints">The tax rate in basis points, or none until the terms are recorded.</param>
/// <param name="TaxLabel">The tax's name, or none until the terms are recorded.</param>
/// <param name="Currency">The shop profile's currency, or none when the profile has none.</param>
public sealed record PricingTermsResponse(
    bool Configured, int PricingVersion, string? TaxMode, int? TaxRateBasisPoints, string? TaxLabel, string? Currency);

/// <summary>Replaces the pricing terms. <paramref name="Version"/> is the pricing version the edit was based on (0 to create).</summary>
public sealed record PricingTermsRequest(int Version, string TaxMode, int TaxRateBasisPoints, string TaxLabel);

/// <summary>
/// One line of a draft. A labour line names a service and copies its name and price; an other line is typed. An unpriced service's
/// labour line takes the amounts staff enter here.
/// </summary>
public sealed record EstimateLineRequest(
    string Kind, Guid? ServiceId, string? Description, int? Quantity, decimal? UnitMin, decimal? UnitMax, Guid? PartId = null);

/// <summary>Starts a draft for a work order. <paramref name="ExpectedVersion"/> is the work order's version the caller saw.</summary>
public sealed record DraftRequest(long ExpectedVersion);

/// <summary>Replaces a draft's charge and lines. Both versions are the ones the caller saw (ADR 0026, section 6).</summary>
public sealed record EditDraftRequest(
    long ExpectedVersion,
    long EstimateVersion,
    string ChargeMode,
    string? NoChargeReason,
    string? NoChargeNote,
    IReadOnlyList<EstimateLineRequest>? Lines);

/// <summary>Discards a draft, or names the versions the caller saw for any other estimate action without a body of its own.</summary>
public sealed record VersionRequest(long ExpectedVersion, long EstimateVersion);

/// <summary>Confirms a draft with the instant until which the customer may approve it (ADR 0026, section 7).</summary>
public sealed record ConfirmRequest(long ExpectedVersion, long EstimateVersion, DateTimeOffset ValidUntil);

/// <summary>Withdraws a confirmed estimate, with the reason staff give.</summary>
public sealed record WithdrawRequest(long ExpectedVersion, long EstimateVersion, string Reason);

public sealed record EstimateLineResponse(
    int Position,
    string Kind,
    string Description,
    Guid? ServiceId,
    int Quantity,
    decimal? UnitMin,
    decimal? UnitMax,
    decimal? LineMin,
    decimal? LineMax,
    Guid? PartId = null,
    string? PartSku = null);

/// <summary>One estimate with its terms, totals and lines. Staff see every estimate of a work order.</summary>
public sealed record EstimateResponse(
    Guid Id,
    int Number,
    string Status,
    long Version,
    string ChargeMode,
    string? NoChargeReason,
    string? NoChargeNote,
    string? Currency,
    int? PricingVersion,
    string? TaxMode,
    int? TaxRateBasisPoints,
    string? TaxLabel,
    decimal? SubtotalMin,
    decimal? SubtotalMax,
    decimal? TaxMin,
    decimal? TaxMax,
    decimal? PayableMin,
    decimal? PayableMax,
    DateTimeOffset? ValidUntil,
    bool Expired,
    string? Digest,
    string? CreatedBy,
    DateTimeOffset CreatedAt,
    string? ConfirmedBy,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? EndedAt,
    Guid? SupersededByEstimateId,
    string? WithdrawnReason,
    bool ApprovalSessionOpen,
    IReadOnlyList<EstimateLineResponse> Lines);

/// <summary>A work order's estimates, newest first.</summary>
public sealed record EstimateList(IReadOnlyList<EstimateResponse> Items);
