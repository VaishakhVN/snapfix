using System.Text.RegularExpressions;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.Api.Modules.Assistant;

internal sealed class CustomerIntake(IntakeLog log, IHazardCheck hazards, ILogger<CustomerIntake> logger) : ICustomerIntake
{
    public SafetyHandoff? Screen(SafetyAnswers answers, string device, string problem)
    {
        Hazard? answered = answers.UrgentSigns ? Hazard.Urgent
            : answers.BatteryProblem ? Hazard.Battery
            : answers.LiquidContact ? Hazard.Liquid
            : null;

        Handoff? found;
        try
        {
            found = hazards.BeforeModel($"{device}\n{problem}");
        }
        catch (RegexMatchTimeoutException)
        {
            // Never the text: it is the customer's. What they answered still counts; without it, staff are called anyway.
            logger.LogWarning("A counter intake could not be checked for hazards in time");
            var handoff = answered is { } hazard ? Handoffs.For(hazard) : Handoffs.Unchecked;
            return new SafetyHandoff(handoff.Reason.ToString(), handoff.Text);
        }

        Hazard? detected = found?.Reason switch
        {
            HandoffReason.UrgentHazard => Hazard.Urgent,
            HandoffReason.BatteryHazard => Hazard.Battery,
            HandoffReason.LiquidHazard => Hazard.Liquid,
            _ => null,
        };

        // The enum's order is the severity: Urgent, Battery, Liquid.
        Hazard? worst = (answered, detected) switch
        {
            ({ } a, { } d) => (Hazard)Math.Min((int)a, (int)d),
            ({ } a, null) => a,
            (null, { } d) => d,
            _ => null,
        };
        if (worst is not { } result)
        {
            return null;
        }

        var chosen = Handoffs.For(result);
        return new SafetyHandoff(chosen.Reason.ToString(), chosen.Text);
    }

    public string HandoffText(string reason) => Enum.Parse<HandoffReason>(reason) switch
    {
        HandoffReason.UrgentHazard => Handoffs.UrgentText,
        HandoffReason.BatteryHazard => Handoffs.BatteryText,
        HandoffReason.LiquidHazard => Handoffs.LiquidText,
        HandoffReason.UncheckedHazard => Handoffs.Unchecked.Text,
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };

    public async Task<bool> RecordAsync(Guid conversationId, string device, string problem, CancellationToken cancellationToken) =>
        await log.RecordFromCustomerAsync(conversationId, IntakeField.Device, device, cancellationToken)
        && await log.RecordFromCustomerAsync(conversationId, IntakeField.Symptoms, problem, cancellationToken);
}
