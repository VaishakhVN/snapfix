namespace SnapFix.Api.Modules.Assistant.Model.Anthropic;

/// <summary>
/// Anthropic's first-party API (ADR 0011). <see cref="LiveAccess"/> alone decides whether anything may leave the process,
/// whatever the key, the provider selection, the image switch or the spend ceiling. It is off unless set.
/// </summary>
internal sealed class AnthropicOptions
{
    public const string SectionName = "Assistant:Anthropic";

    /// <summary>The one switch for every external call: model lookup and inference. Off by default.</summary>
    public bool LiveAccess { get; set; }

    /// <summary>From a secret store. Never logged, never in an exception.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The exact model ID. Configuration only, and verified against the provider before any inference.</summary>
    public string Model { get; set; } = "";

    /// <summary>The <c>max_tokens</c> of every request: the most a call can produce, thinking included.</summary>
    public int MaxOutputTokens { get; set; } = 1024;

    /// <summary>In millionths of a US dollar per million tokens. Missing or zero is no price: a call is then not bounded.</summary>
    public long? InputMicrosPerMillion { get; set; }

    /// <inheritdoc cref="InputMicrosPerMillion"/>
    public long? OutputMicrosPerMillion { get; set; }

    /// <summary>Whether photos may be sent. Off by default; sending them is the owner's data-sharing decision.</summary>
    public bool SendImages { get; set; }

    /// <summary>
    /// Whether the verified model's maximum input may serve as the reservation's input bound (ADR 0011, section 4). Off by
    /// default: without it, no inference is bounded, so none is made.
    /// </summary>
    public bool BoundInputByContextWindow { get; set; }

    /// <summary>How long to wait before verifying the model again after it could not be verified.</summary>
    public TimeSpan RecheckInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The SDK's own timeout, above the session's per-call timeout, which is what ends a call.</summary>
    public TimeSpan HttpTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Model) && Model.Length <= 100 && Model.Trim() == Model
        && MaxOutputTokens is >= 1 and <= 32_000
        && InputMicrosPerMillion is null or >= 0 && OutputMicrosPerMillion is null or >= 0
        && RecheckInterval >= TimeSpan.FromSeconds(1) && RecheckInterval <= TimeSpan.FromHours(24)
        && HttpTimeout >= TimeSpan.FromSeconds(1) && HttpTimeout <= TimeSpan.FromMinutes(5)
        && (!LiveAccess || (!string.IsNullOrWhiteSpace(ApiKey) && HasPrices));

    /// <summary>Both prices, each above zero. A paid model never looks free.</summary>
    public bool HasPrices => InputMicrosPerMillion > 0 && OutputMicrosPerMillion > 0;
}
