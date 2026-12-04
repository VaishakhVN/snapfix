namespace SnapFix.Api.Modules.Assistant.Contracts;

/// <summary>The counter's safety questions (ADR 0013). Each one is answered by the customer, yes or no.</summary>
/// <param name="UrgentSigns">Smoke, fire, sparks, a burning smell, hissing or extreme heat now.</param>
/// <param name="BatteryProblem">A swollen, damaged or overheating battery.</param>
/// <param name="LiquidContact">The device got wet or had liquid on it.</param>
public sealed record SafetyAnswers(bool UrgentSigns, bool BatteryProblem, bool LiquidContact);

/// <summary>Staff must take over before anything is offered.</summary>
/// <param name="Reason">UrgentHazard, BatteryHazard, LiquidHazard or UncheckedHazard.</param>
/// <param name="Text">The fixed text the customer is shown. Never chosen or changed by a model.</param>
public sealed record SafetyHandoff(string Reason, string Text);

/// <summary>Intake typed by a customer at the counter. No model is involved in any of it (ADR 0013).</summary>
public interface ICustomerIntake
{
    /// <summary>
    /// The handoff the answers and texts need, or null when none does. The most severe hazard wins. If the text check runs
    /// out of time, the outcome is never "safe": a hazard the customer reported, or else the general unchecked handoff.
    /// </summary>
    SafetyHandoff? Screen(SafetyAnswers answers, string device, string problem);

    /// <summary>The fixed text of a handoff that <see cref="Screen"/> returned before, by its reason.</summary>
    string HandoffText(string reason);

    /// <summary>Records the device and the symptoms, in the caller's transaction. False if this shop has no such conversation.</summary>
    Task<bool> RecordAsync(Guid conversationId, string device, string problem, CancellationToken cancellationToken);
}

public static class CustomerIntakeRules
{
    public const int ValueMaxLength = 1000;

    /// <summary>1 to 1000 characters that the database can hold, not only white space.</summary>
    public static bool IsValid(string? value) => Domain.IntakeRevision.IsValid(value);
}
