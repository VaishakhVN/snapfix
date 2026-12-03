namespace SnapFix.Api.Infrastructure.Jobs;

public sealed record JobHandlerRegistration(string Kind, Type HandlerType);

/// <summary>The kinds of job this process can run. Others stay in the queue for a process that can.</summary>
public sealed class JobHandlerRegistry
{
    private readonly Dictionary<string, Type> _handlers;

    public JobHandlerRegistry(IEnumerable<JobHandlerRegistration> registrations)
    {
        // Throws on a duplicate kind: two handlers for one kind is a programming error.
        _handlers = registrations.ToDictionary(r => r.Kind, r => r.HandlerType, StringComparer.Ordinal);
        Kinds = [.. _handlers.Keys];
    }

    public IReadOnlyList<string> Kinds { get; }

    public Type HandlerType(string kind) => _handlers[kind];
}
