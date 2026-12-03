namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>
/// What a handler is told about its job. Attempts count from 1; a dead-lettering call has the number of the last one.
/// </summary>
public sealed record JobContext(Guid JobId, Guid TenantId, Guid SubjectId, int Attempt);

/// <summary>
/// The handler's final writes. They run in one tenant transaction with the job's own final status, and
/// only if the lease is still held. Work saved here must not call other systems.
/// </summary>
public delegate Task JobCompletion(CancellationToken cancellationToken);

/// <summary>
/// Performs one kind of job, in a scope whose tenant comes from the job row. It may run more than once
/// for the same job, so anything outside its <see cref="JobCompletion"/> must be safe to repeat.
/// </summary>
/// <remarks>
/// Handlers must not depend on <c>HttpContext</c> (ADR 0001; enforced by an architecture test) and must
/// honour the cancellation token. Open transactions with <c>TenantUnitOfWork</c>, and close them before
/// calling another system or returning. Never put customer data in an exception message: it is logged.
/// </remarks>
public interface IJobHandler
{
    /// <summary>One attempt. Throwing means it failed.</summary>
    Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken);

    /// <summary>Every attempt failed or crashed. Returns the writes that record the final outcome.</summary>
    Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken);
}
