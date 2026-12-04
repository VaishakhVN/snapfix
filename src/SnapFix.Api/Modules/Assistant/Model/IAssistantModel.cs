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

/// <param name="Name">A tool of the server's.</param>
/// <param name="Arguments">Untrusted; the tool validates them.</param>
public sealed record ToolCall(string Name, IReadOnlyDictionary<string, string> Arguments)
{
    /// <summary>Leaves out the arguments, so that logging a call cannot leak them.</summary>
    public override string ToString() => $"{nameof(ToolCall)} {Name}";
}

/// <param name="Call">What was asked.</param>
/// <param name="Json">The tool's answer.</param>
public sealed record ToolResult(ToolCall Call, string Json)
{
    /// <summary>Leaves out the answer, so that logging a result cannot leak it.</summary>
    public override string ToString() => $"{nameof(ToolResult)} {Call.Name}";
}

/// <param name="Messages">Oldest first.</param>
/// <param name="Results">What this turn's tools answered so far, oldest first.</param>
public sealed record AssistantModelRequest(IReadOnlyList<AssistantMessage> Messages, IReadOnlyList<ToolResult> Results);

/// <summary>One answer of the model: tools to call, a reply, or giving up. It has no other way to act.</summary>
public abstract record AssistantModelOutput
{
    public sealed record CallTools(IReadOnlyList<ToolCall> Calls) : AssistantModelOutput;

    public sealed record Reply(AssistantReply Value) : AssistantModelOutput;

    public sealed record HandOff : AssistantModelOutput;
}

/// <summary>Called with no transaction open. Exceptions must not contain the messages, because they are logged.</summary>
public interface IAssistantModel
{
    Task<AssistantModelOutput> NextAsync(AssistantModelRequest request, CancellationToken cancellationToken);
}
