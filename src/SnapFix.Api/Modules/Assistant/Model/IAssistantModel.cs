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
    public override string ToString() => $"{nameof(ModelRound)} of {Calls.Count}";
}

/// <summary>
/// Everything a model sees, rebuilt for each call from the turn's session (ADR 0008). A retry sends the same request.
/// </summary>
/// <param name="Messages">Oldest first. The last is the customer's message that the turn answers, always whole.</param>
/// <param name="ShopDate">Today in the shop's time zone.</param>
/// <param name="Rounds">This attempt's rounds so far, oldest first.</param>
public sealed record AssistantModelRequest(
    IReadOnlyList<AssistantMessage> Messages, DateOnly ShopDate, IReadOnlyList<ModelRound> Rounds)
{
    /// <summary>Every result of this attempt, oldest first.</summary>
    public IReadOnlyList<ToolResult> Results => [.. Rounds.SelectMany(r => r.Results)];

    public override string ToString() => $"{nameof(AssistantModelRequest)} of {Messages.Count} messages, {Rounds.Count} rounds";
}

/// <summary>One answer of the model: tools to call, a reply, or giving up. It has no other way to act.</summary>
public abstract record AssistantModelOutput
{
    public sealed record CallTools(IReadOnlyList<ToolCall> Calls) : AssistantModelOutput;

    public sealed record Reply(AssistantReply Value) : AssistantModelOutput;

    public sealed record HandOff : AssistantModelOutput;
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
public sealed class AssistantModelException(ModelFailure failure, string message, TimeSpan? retryAfter = null)
    : Exception(message)
{
    public ModelFailure Failure { get; } = failure;

    /// <summary>The provider's hint, honoured only if it fits the turn's deadline.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>Called with no transaction open. Exceptions must not contain the messages, because they are logged.</summary>
public interface IAssistantModel
{
    Task<AssistantModelOutput> NextAsync(AssistantModelRequest request, CancellationToken cancellationToken);
}
