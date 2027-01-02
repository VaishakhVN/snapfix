using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Estimates.Contracts;

/// <summary>Starts an approval session on a counter device (ADR 0026, section 9). The work order's version must be the one staff saw.</summary>
public sealed record StartApprovalRequest(
    [property: Description("The work order's version as the caller last saw it.")][property: JsonRequired] long ExpectedVersion,
    [property: Description("The account of the counter device that shows the estimate.")][property: JsonRequired] Guid CounterDeviceUserId);

/// <summary>The approval session a staff start opened.</summary>
public sealed record ApprovalStartedResponse(
    Guid SessionId,
    Guid CounterDeviceUserId,
    DateTimeOffset IdleExpiresAt,
    DateTimeOffset AbsoluteExpiresAt,
    long WorkOrderVersion);

/// <summary>Cancels the estimate's open approval session (ADR 0026, section 9).</summary>
public sealed record CancelApprovalRequest(
    [property: Description("The work order's version as the caller last saw it.")][property: JsonRequired] long ExpectedVersion);

/// <summary>One line of the estimate a counter device shows.</summary>
public sealed record CounterApprovalLine(
    string Kind,
    string Description,
    decimal Quantity,
    decimal? UnitMin,
    decimal? UnitMax,
    decimal? LineMin,
    decimal? LineMax,
    string? PartSku = null);

/// <summary>
/// The one estimate a counter device shows, with the digest its decision sends back (ADR 0026, sections 10 and 11). It carries the
/// estimate's terms and lines, and no customer data.
/// </summary>
public sealed record CounterApprovalResponse(
    Guid SessionId,
    DateTimeOffset IdleExpiresAt,
    DateTimeOffset AbsoluteExpiresAt,
    Guid EstimateId,
    int Number,
    long Version,
    int PricingVersion,
    string Currency,
    string ChargeMode,
    string? NoChargeReason,
    string? NoChargeNote,
    string TaxMode,
    int TaxRateBasisPoints,
    string TaxLabel,
    decimal SubtotalMin,
    decimal SubtotalMax,
    decimal TaxMin,
    decimal TaxMax,
    decimal PayableMin,
    decimal PayableMax,
    DateTimeOffset ValidUntil,
    string Digest,
    IReadOnlyList<CounterApprovalLine> Lines);

/// <summary>
/// The customer's decision, with the digest of the estimate the device showed and the device's own submission ID. A decision is
/// <c>approve</c> or <c>decline</c>.
/// </summary>
public sealed record ApprovalDecisionRequest(
    [property: Description("approve or decline.")][property: JsonRequired] string Decision,
    [property: Description("The digest of the estimate the device showed, as the session returned it.")][property: JsonRequired]
    string Digest,
    [property: Description("The device's ID for this decision. Sending it again returns the same result.")][property: JsonRequired]
    Guid SubmissionId);

/// <summary>The decision that was recorded.</summary>
public sealed record ApprovalDecisionResponse(string Decision, int EstimateNumber);
