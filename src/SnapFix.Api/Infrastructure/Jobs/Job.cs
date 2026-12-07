namespace SnapFix.Api.Infrastructure.Jobs;

public enum JobStatus
{
    /// <summary>Waiting for its first attempt, or for its next one.</summary>
    Pending,

    /// <summary>Claimed. If the lease has expired, its runner is presumed dead and it can be claimed again.</summary>
    Running,

    Succeeded,

    /// <summary>Dead-lettered: every attempt was used, and the handler has recorded the failure.</summary>
    Dead,
}

/// <summary>
/// A unit of background work. Platform-level (no row-level security), because a runner claims jobs
/// before any tenant is known, so a row holds only IDs, status and timing: never customer data.
/// </summary>
/// <remarks>Maps the table only. <see cref="JobStore"/> changes rows in SQL, so that database time decides.</remarks>
public sealed class Job
{
    private Job()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>Order of insertion, which is the order of execution within an <see cref="OrderingKey"/>.</summary>
    public long Sequence { get; private set; }

    public Guid TenantId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    /// <summary>What the job is about, such as a message. The handler looks it up under the tenant.</summary>
    public Guid SubjectId { get; private set; }

    public Guid? OrderingKey { get; private set; }

    public JobStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset AvailableAt { get; private set; }

    public Guid? LeaseToken { get; private set; }

    public DateTimeOffset? LeaseExpiresAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>
    /// What an owner did about the job after it was dead-lettered (ADR 0020): <see cref="JobResolution.Retried"/> or
    /// <see cref="JobResolution.Handled"/>. A dead job needs attention while it has none, or died again after it.
    /// </summary>
    public string? Resolution { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>The owner's account. An ID only.</summary>
    public Guid? ResolvedBy { get; private set; }
}

/// <summary>What an owner did about a dead-lettered job (ADR 0020).</summary>
public static class JobResolution
{
    /// <summary>Made due again, with every attempt available. Only for kinds that are safe to run again.</summary>
    public const string Retried = "Retried";

    /// <summary>Acknowledged: the job is not run again.</summary>
    public const string Handled = "Handled";
}
