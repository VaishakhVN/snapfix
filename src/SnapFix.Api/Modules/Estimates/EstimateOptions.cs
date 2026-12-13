using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.Api.Modules.Estimates;

/// <summary>Estimate settings, from the configuration section <c>Estimates</c>.</summary>
public sealed class EstimateOptions
{
    public const string Section = "Estimates";

    /// <summary>The longest time a confirmation may give the customer to approve, in days (ADR 0026, section 7).</summary>
    public int MaxValidityDays { get; set; } = EstimateRules.DefaultMaxValidityDays;

    /// <summary>
    /// Pilot flag: the owner has recorded the tax decision (ADR 0026, section 14). Confirmation outside development and testing
    /// needs it, with <see cref="RetentionDecisionRecorded"/>.
    /// </summary>
    public bool TaxDecisionRecorded { get; set; }

    /// <summary>Pilot flag: the owner has recorded the retention decision (ADR 0026, section 14).</summary>
    public bool RetentionDecisionRecorded { get; set; }

    /// <summary>
    /// Whether a confirmation may be made in this environment (ADR 0026, section 14): always in development and testing; elsewhere
    /// only once both pilot decisions are recorded.
    /// </summary>
    internal bool AllowsConfirmationIn(IHostEnvironment environment) =>
        environment.IsDevelopment() || environment.IsEnvironment("Testing") || (TaxDecisionRecorded && RetentionDecisionRecorded);
}
