namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>
/// What an owner may do about a dead-lettered job of a kind (ADR 0020). Each kind declares it where it is registered.
/// </summary>
public enum JobManualAction
{
    /// <summary>Acknowledge it. It is never run again by hand: it might, for example, message a customer twice.</summary>
    MarkHandled,

    /// <summary>Run it again. Only for a kind whose handler is safe to repeat and has no effect outside SnapFix.</summary>
    Retry,
}

public sealed record JobHandlerRegistration(
    string Kind, Type HandlerType, JobLane Lane = JobLane.Delivery, JobManualAction ManualAction = JobManualAction.MarkHandled,
    string? Label = null);

/// <summary>The kinds of job this process can run, and their lanes. Others stay in the queue for a process that can.</summary>
public sealed class JobHandlerRegistry
{
    private readonly Dictionary<string, JobHandlerRegistration> _handlers;

    public JobHandlerRegistry(IEnumerable<JobHandlerRegistration> registrations)
    {
        // Throws on a duplicate kind: two handlers, or two lanes, for one kind is a programming error.
        _handlers = registrations.ToDictionary(r => r.Kind, StringComparer.Ordinal);
        Kinds = [.. _handlers.Keys];
    }

    public IReadOnlyList<string> Kinds { get; }

    public Type HandlerType(string kind) => _handlers[kind].HandlerType;

    public JobLane LaneOf(string kind) => _handlers[kind].Lane;

    /// <summary>The kinds that only this lane's loops claim.</summary>
    public IReadOnlyList<string> KindsIn(JobLane lane) => [.. _handlers.Values.Where(r => r.Lane == lane).Select(r => r.Kind)];

    /// <summary>The kinds whose dead jobs an owner may run again, and those an owner may only mark handled.</summary>
    public IReadOnlyList<string> KindsAllowing(JobManualAction action) =>
        [.. _handlers.Values.Where(r => r.ManualAction == action).Select(r => r.Kind)];

    /// <summary>What an owner may do about a dead job of this kind. A kind this process does not know is only acknowledged.</summary>
    public JobManualAction ManualActionOf(string kind) =>
        _handlers.TryGetValue(kind, out var registration) ? registration.ManualAction : JobManualAction.MarkHandled;

    /// <summary>The owner's name for the kind, or the kind itself.</summary>
    public string LabelOf(string kind) => _handlers.TryGetValue(kind, out var registration) ? registration.Label ?? kind : kind;
}
