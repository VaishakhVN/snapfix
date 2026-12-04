using System.Text.Json.Serialization;

namespace SnapFix.Api.Modules.Assistant.Contracts;

/// <param name="Enabled">The shop's switch. Off unless an owner turned it on.</param>
/// <param name="IsAvailable">Whether this installation has an assistant at all.</param>
public sealed record AssistantSettingsResponse(bool Enabled, bool IsAvailable);

public sealed record UpdateAssistantSettingsRequest([property: JsonRequired] bool Enabled);
