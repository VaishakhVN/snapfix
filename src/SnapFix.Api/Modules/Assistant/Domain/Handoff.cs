namespace SnapFix.Api.Modules.Assistant.Domain;

public enum HandoffReason
{
    UrgentHazard,
    BatteryHazard,
    LiquidHazard,

    /// <summary>A reply had an unknown, mismatched, missing or extra reference.</summary>
    Policy,

    /// <summary>The model gave up, or the customer asked for a person.</summary>
    Requested,

    /// <summary>Too many turns or model calls.</summary>
    Limit,

    /// <summary>Every attempt failed.</summary>
    Failed,

    /// <summary>
    /// The hazard check ran out of time, at ingestion and again in the turn's job. It may be a hazard of any kind, so staff
    /// are called as for one, with the general text (ADR 0007).
    /// </summary>
    UncheckedHazard,

    /// <summary>The customer's message was too old to answer by the time a model could be called (ADR 0008).</summary>
    Expired,

    /// <summary>The shop's token allowance, or the platform's spend ceiling, had no room for the call (ADR 0009).</summary>
    Budget,

    /// <summary>
    /// A photo the turn selected was gone, or could not be prepared within the limits, before any model call (ADR 0010).
    /// </summary>
    PhotoUnavailable,

    /// <summary>The model is not available: live access is off, or the provider could not be verified (ADR 0011).</summary>
    ProviderUnavailable,

    /// <summary>The message is only photos, and images may not be sent to the model (ADR 0011).</summary>
    PhotosWithheld,
}

/// <summary>What a customer is told when staff take over. It ends the turn: nothing else is sent or written with it.</summary>
public sealed record Handoff(HandoffReason Reason, string Text);

/// <summary>
/// Fixed texts, which no model chooses or changes. The hazard texts are approved for the simulator only; a qualified person
/// must review them before a real customer sees one (ADR 0006).
/// </summary>
public static class Handoffs
{
    public const string UrgentText =
        "Leave the area now and call your local emergency number from a safe place. "
        + "This automated assistant is also passing your message to the shop’s staff.";

    public const string BatteryText =
        "Please stop using or charging the device. If it is swelling, hissing, extremely hot, smoking, or giving off a burning "
        + "smell, leave the area and call your local emergency number from a safe place. "
        + "This automated assistant is passing your message to the shop’s staff.";

    public const string LiquidText =
        "Please stop using or charging the device. Avoid touching wet electrical equipment or cables. "
        + "This automated assistant is passing your message to the shop’s staff.";

    public const string GeneralText = "This automated assistant is passing your message to the shop’s staff.";

    /// <summary>The handoff that a message needs before any model is called, or null.</summary>
    public static Handoff? BeforeModel(string? customerText) =>
        HazardDetector.Detect(customerText) is { } hazard ? For(hazard) : null;

    public static Handoff For(Hazard hazard) => hazard switch
    {
        Hazard.Urgent => new Handoff(HandoffReason.UrgentHazard, UrgentText),
        Hazard.Battery => new Handoff(HandoffReason.BatteryHazard, BatteryText),
        Hazard.Liquid => new Handoff(HandoffReason.LiquidHazard, LiquidText),
        _ => throw new ArgumentOutOfRangeException(nameof(hazard)),
    };

    public static Handoff General(HandoffReason reason) => new(reason, GeneralText);

    /// <summary>For a message whose hazard check ran out of time: its kind is unknown, so no hazard's text fits.</summary>
    public static Handoff Unchecked { get; } = General(HandoffReason.UncheckedHazard);
}
