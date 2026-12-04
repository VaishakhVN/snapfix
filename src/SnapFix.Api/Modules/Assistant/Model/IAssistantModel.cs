using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.Api.Modules.Assistant.Model;

public enum AssistantRole
{
    Customer,
    Shop,
}

/// <summary>One message of the conversation. Untrusted text, which can never be an instruction to the server.</summary>
public sealed record AssistantMessage(AssistantRole Role, string? Text, int Photos)
{
    /// <summary>Leaves out the text, so that logging a message cannot leak it.</summary>
    public override string ToString() => $"{nameof(AssistantMessage)} {Role}";
}

/// <param name="Id">
/// Pairs the call with its result. The model gives it; the server only requires it to be present, at most
/// <see cref="MaxIdLength"/> characters and unique in the turn's attempt. A provider's own syntax is its adapter's concern.
/// </param>
/// <param name="Name">A tool of the server's.</param>
/// <param name="Arguments">Untrusted; the server validates the whole round before running any of it.</param>
public sealed record ToolCall(string Id, string Name, IReadOnlyDictionary<string, string> Arguments)
{
    public const int MaxIdLength = 128;

    /// <summary>Leaves out the arguments, so that logging a call cannot leak them.</summary>
    public override string ToString() => $"{nameof(ToolCall)} {Name}";
}

/// <param name="Call">What was asked. The result belongs to its <see cref="ToolCall.Id"/>.</param>
/// <param name="Json">The tool's answer.</param>
public sealed record ToolResult(ToolCall Call, string Json)
{
    /// <summary>Leaves out the answer, so that logging a result cannot leak it.</summary>
    public override string ToString() => $"{nameof(ToolResult)} {Call.Name}";
}

/// <summary>One round of the turn: the calls the model asked for, and exactly one result for each, in the same order.</summary>
public sealed record ModelRound(IReadOnlyList<ToolCall> Calls, IReadOnlyList<ToolResult> Results)
{
    /// <summary>What the adapter needs to send this round back as it came (ADR 0011). Opaque to everything else.</summary>
    public object? ProviderState { get; init; }

    public override string ToString() => $"{nameof(ModelRound)} of {Calls.Count}";
}

/// <summary>
/// Everything a model sees, rebuilt for each call from the turn's session (ADR 0008). A retry sends the same request.
/// </summary>
/// <param name="Messages">Oldest first. The last is the customer's message that the turn answers, always whole.</param>
/// <param name="ShopDate">Today in the shop's time zone.</param>
/// <param name="Rounds">This attempt's rounds so far, oldest first.</param>
/// <param name="Images">
/// The photos of the customer's current exchange, oldest first, at most three (ADR 0010). The same in every call of the
/// attempt. They belong with the last customer message.
/// </param>
public sealed record AssistantModelRequest(
    IReadOnlyList<AssistantMessage> Messages, DateOnly ShopDate, IReadOnlyList<ModelRound> Rounds, IReadOnlyList<ModelImage> Images)
{
    /// <summary>Every result of this attempt, oldest first.</summary>
    public IReadOnlyList<ToolResult> Results => [.. Rounds.SelectMany(r => r.Results)];

    public override string ToString() =>
        $"{nameof(AssistantModelRequest)} of {Messages.Count} messages, {Images.Count} images, {Rounds.Count} rounds";
}

/// <summary>
/// A prepared photo: its bytes and media type, nothing else. No ID, file name or link of the photo is ever part of a request.
/// </summary>
public sealed record ModelImage(ReadOnlyMemory<byte> Content, string MediaType)
{
    /// <summary>Leaves out the content.</summary>
    public override string ToString() => $"{nameof(ModelImage)} {MediaType}, {Content.Length} bytes";
}

/// <summary>One answer of the model: tools to call, a reply, or giving up. It has no other way to act.</summary>
public abstract record AssistantModelOutput
{
    /// <param name="Calls">The calls, each with the provider's own ID.</param>
    public sealed record CallTools(IReadOnlyList<ToolCall> Calls) : AssistantModelOutput
    {
        /// <summary>The adapter's own record of the answer, returned to it with the round. Never shown or stored.</summary>
        public object? ProviderState { get; init; }
    }

    public sealed record Reply(AssistantReply Value) : AssistantModelOutput;

    /// <param name="Hazard">
    /// A hazard the model saw that the check before it could not, in a photo or in words it does not know (ADR 0012). The turn
    /// then ends as for that hazard, with its approved text. Null for an ordinary handoff.
    /// </param>
    public sealed record HandOff(Hazard? Hazard = null) : AssistantModelOutput;

    /// <summary>
    /// An answer that is none of the above, or more than one of them, such as a reply beside another tool. The turn ends with
    /// the Policy handoff, and nothing it gathered is written (ADR 0011).
    /// </summary>
    /// <param name="Reason">A fixed code, never the model's text.</param>
    public sealed record Rejected(string Reason) : AssistantModelOutput;
}

/// <summary>How a model call failed, as its adapter classifies it.</summary>
public enum ModelFailure
{
    /// <summary>Timeout, overload, rate limit: the same request may succeed later.</summary>
    Transient,

    /// <summary>The request was refused or is invalid: repeating it cannot help.</summary>
    Permanent,
}

/// <summary>A failed model call. Its message never contains the request or the answer, because it is logged.</summary>
public sealed class AssistantModelException(
    ModelFailure failure, string message, TimeSpan? retryAfter = null, ModelUsageReport? usage = null)
    : Exception(message)
{
    public ModelFailure Failure { get; } = failure;

    /// <summary>The provider's hint, honoured only if it fits the turn's deadline.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>What the failed call used, if the provider said. Otherwise its reservation stays charged.</summary>
    public ModelUsageReport? Usage { get; } = usage;
}

/// <summary>
/// What is deployed: audited with every call. Never derived from customer content. Its prompt version is that of the prompt
/// templates and tool definitions, not of any request.
/// </summary>
public sealed record ModelIdentity(string Provider, string Model, string PromptVersion);

/// <summary>
/// What a call may use at most, and its price (ADR 0009). It is reserved before the call, so it must be an upper bound for
/// the complete outbound request and the maximum output. An adapter that cannot show that says so: such a call is never made.
/// Prices are in millionths of a US dollar per million tokens.
/// </summary>
public sealed record ModelBound(
    long InputTokens, long OutputTokens, long InputMicrosPerMillion, long OutputMicrosPerMillion, bool IsDefensible)
{
    public long Micros => Price(InputTokens, OutputTokens, InputMicrosPerMillion, OutputMicrosPerMillion);

    /// <summary>Rounded up, so that a charge is never below the price.</summary>
    public static long Price(long input, long output, long inputPerMillion, long outputPerMillion) =>
        checked(Ceiling((input * inputPerMillion) + (output * outputPerMillion), 1_000_000));

    private static long Ceiling(long value, long divisor) => (value + divisor - 1) / divisor;
}

/// <summary>Tokens that a call used, and where the counts came from.</summary>
public sealed record ModelUsageReport(long InputTokens, long OutputTokens, UsageSource Source);

/// <summary>The model's answer and what it used.</summary>
public sealed record ModelAnswer(AssistantModelOutput Output, ModelUsageReport Usage);

/// <summary>Called with no transaction open. Exceptions must not contain the messages, because they are logged.</summary>
public interface IAssistantModel
{
    ModelIdentity Identity { get; }

    /// <summary>Whether a turn may call it at all. Otherwise the turn goes to staff without a call (ADR 0011).</summary>
    bool IsAvailable => true;

    /// <summary>Whether a request may include images. Otherwise none are selected, and no observation is possible.</summary>
    bool AcceptsImages => true;

    /// <summary>The reservation for this exact request.</summary>
    ModelBound Bound(AssistantModelRequest request);

    Task<ModelAnswer> NextAsync(AssistantModelRequest request, CancellationToken cancellationToken);
}
