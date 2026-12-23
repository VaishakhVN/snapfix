using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>The customer's decision at the counter.</summary>
public enum DecisionKind
{
    Approve,
    Decline,
}

/// <summary>
/// The decision recorded at the counter (ADR 0026, sections 11 and 13). It is append-only: the database refuses any update, delete
/// or truncate. It holds no customer identity, only the device, the session and the staff account that started the session.
/// </summary>
public sealed class EstimateDecision : ITenantOwned
{
    private EstimateDecision()
    {
    }

    public EstimateDecision(
        Guid id,
        Guid tenantId,
        Guid estimateId,
        Guid workOrderId,
        Guid sessionId,
        DecisionKind decision,
        Guid submissionId,
        string digest,
        Guid counterDeviceUserId,
        Guid startedByUserId,
        string currency,
        decimal payableMax,
        int pricingVersion,
        DateTimeOffset decidedAt)
    {
        Id = id;
        TenantId = tenantId;
        EstimateId = estimateId;
        WorkOrderId = workOrderId;
        SessionId = sessionId;
        Decision = decision;
        SubmissionId = submissionId;
        Digest = digest;
        CounterDeviceUserId = counterDeviceUserId;
        StartedByUserId = startedByUserId;
        Currency = currency;
        PayableMax = payableMax;
        PricingVersion = pricingVersion;
        DecidedAt = decidedAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid EstimateId { get; private set; }

    public Guid WorkOrderId { get; private set; }

    public Guid SessionId { get; private set; }

    public DecisionKind Decision { get; private set; }

    /// <summary>The device's own submission ID, which answers a retry of the same request.</summary>
    public Guid SubmissionId { get; private set; }

    public string Digest { get; private set; } = string.Empty;

    public Guid CounterDeviceUserId { get; private set; }

    public Guid StartedByUserId { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public decimal PayableMax { get; private set; }

    public int PricingVersion { get; private set; }

    public DateTimeOffset DecidedAt { get; private set; }
}
