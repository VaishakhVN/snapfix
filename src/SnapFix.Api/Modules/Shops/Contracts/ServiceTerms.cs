namespace SnapFix.Api.Modules.Shops.Contracts;

public enum EstimateKind
{
    /// <summary>Price on request. Never zero, and never a number for a customer.</summary>
    Unpriced,

    /// <summary>A range, which is free when both ends are zero.</summary>
    Priced,
}

/// <summary>What a service is listed to cost. The kind is explicit, so a missing amount cannot pass for "unpriced".</summary>
public sealed record ServiceEstimate
{
    private ServiceEstimate(EstimateKind kind, decimal? min, decimal? max, string? currency)
    {
        Kind = kind;
        Min = min;
        Max = max;
        Currency = currency;
    }

    public static ServiceEstimate Unpriced { get; } = new(EstimateKind.Unpriced, null, null, null);

    public EstimateKind Kind { get; private init; }

    public decimal? Min { get; private init; }

    public decimal? Max { get; private init; }

    public string? Currency { get; private init; }

    /// <summary>An amount at its currency's precision, with a period.</summary>
    public static string Format(decimal amount, string currency) => Domain.ServiceRules.Format(amount, currency);

    public static ServiceEstimate Priced(decimal min, decimal max, string currency) =>
        new(EstimateKind.Priced, min, max, currency);
}

/// <summary>A service as it was at one moment. Copied into offers, proposals and appointments.</summary>
public sealed record ServiceTerms
{
    // For EF Core.
    private ServiceTerms()
    {
    }

    public ServiceTerms(string name, int durationMinutes, ServiceEstimate estimate)
    {
        Name = name;
        DurationMinutes = durationMinutes;
        Estimate = estimate;
    }

    public string Name { get; private init; } = string.Empty;

    public int DurationMinutes { get; private init; }

    public ServiceEstimate Estimate { get; private init; } = ServiceEstimate.Unpriced;
}
