namespace SnapFix.Api.Infrastructure.Jobs;

public sealed record JobHandlerRegistration(string Kind, Type HandlerType, JobLane Lane = JobLane.Delivery);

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
}
