using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Assistant.Contracts;

/// <param name="Enabled">The shop's switch. Off unless an owner turned it on.</param>
/// <param name="IsAvailable">Whether this installation has an assistant at all.</param>
public sealed record AssistantSettingsResponse(bool Enabled, bool IsAvailable);

/// <param name="Day">The current UTC day.</param>
/// <param name="Month">The current UTC month.</param>
public sealed record AssistantUsageResponse(UsageWindowResponse Day, UsageWindowResponse Month);

/// <param name="StartsOn">The window's first UTC day.</param>
/// <param name="Input">Tokens sent to the model.</param>
/// <param name="Output">Tokens the model produced.</param>
/// <param name="OutstandingCalls">Calls reserved in this window whose usage is not known yet.</param>
public sealed record UsageWindowResponse(
    DateOnly StartsOn, TokenAllowanceResponse Input, TokenAllowanceResponse Output, int OutstandingCalls);

/// <param name="Limit">The shop's limit for the window.</param>
/// <param name="Used">Charged for calls that have ended.</param>
/// <param name="Outstanding">Reserved, in full, for calls whose usage is not known yet.</param>
/// <param name="Remaining">What a new call may still reserve. Never below zero.</param>
public sealed record TokenAllowanceResponse(long Limit, long Used, long Outstanding, long Remaining);

public sealed record UpdateAssistantSettingsRequest([property: JsonRequired] bool Enabled);

/// <param name="Fields">Device, Symptoms and PhotoObservation, also those without a value.</param>
/// <param name="Revision">The latest intake revision these fields reflect. A check-in sends it as its reviewed revision; 0 if none.</param>
public sealed record IntakeResponse(IReadOnlyList<IntakeFieldResponse> Fields, long Revision);

/// <param name="Field">Device, Symptoms or PhotoObservation.</param>
/// <param name="Value">What counts now. Null if nothing was recorded or staff cleared it.</param>
/// <param name="Author">Who that is from: Assistant, Customer (at the counter) or Staff. Null if nothing was recorded.</param>
/// <param name="AssistantValue">What the assistant recorded first. Null if it recorded nothing.</param>
/// <param name="IsUnverified">Nobody checked what counts now.</param>
/// <param name="History">Every recorded value, oldest first.</param>
public sealed record IntakeFieldResponse(
    string Field, string? Value, string? Author, string? AssistantValue, bool IsUnverified,
    IReadOnlyList<IntakeRevisionResponse> History);

/// <param name="Value">Null if staff cleared the field.</param>
/// <param name="Author">Assistant, Customer or Staff.</param>
/// <param name="StaffEmail">Who of the staff. Null for the assistant, or if the account is gone.</param>
/// <param name="RecordedAt">When.</param>
public sealed record IntakeRevisionResponse(string? Value, string Author, string? StaffEmail, DateTimeOffset RecordedAt);

public sealed record CorrectIntakeRequest(
    [property: Description("1-1000 characters; surrounding spaces are removed. Null clears the field.")]
    [property: JsonRequired]
    string? Value)
{
    /// <summary>Leaves out the value, so that logging a request cannot leak it.</summary>
    public override string ToString() => nameof(CorrectIntakeRequest);
}
