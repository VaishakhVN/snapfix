using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Operations;

/// <param name="NeedsAttention">Whether anything below needs the owner: a dead job, a shop that is behind, or a stuck lane.</param>
/// <param name="DeadJobs">Dead-lettered jobs that need attention, newest first. Metadata only.</param>
/// <param name="HasMoreDeadJobs">More dead jobs need attention than are listed.</param>
/// <param name="OldestUnfinishedSince">When the shop's oldest pending or running job was added, if any.</param>
/// <param name="OldestDueSince">Since when the shop's longest-waiting due job has been due, if any.</param>
/// <param name="IsBehind">A job has been due for more than 15 minutes without finishing.</param>
/// <param name="Lanes">This process's runner lanes.</param>
public sealed record JobStatusResponse(
    bool NeedsAttention,
    IReadOnlyList<DeadJobResponse> DeadJobs,
    bool HasMoreDeadJobs,
    DateTimeOffset? OldestUnfinishedSince,
    DateTimeOffset? OldestDueSince,
    bool IsBehind,
    IReadOnlyList<JobLaneResponse> Lanes);

/// <param name="Id">The job.</param>
/// <param name="Kind">The job's kind, as SnapFix names it.</param>
/// <param name="Label">What to call it.</param>
/// <param name="Attempts">How many attempts it used.</param>
/// <param name="CreatedAt">When it was added.</param>
/// <param name="FailedAt">When it was dead-lettered.</param>
/// <param name="Action">What the owner may do: "Retry", or "MarkHandled" (it is never run again by hand).</param>
/// <param name="WasRetried">It was retried before, and failed again.</param>
public sealed record DeadJobResponse(
    Guid Id, string Kind, string Label, int Attempts, DateTimeOffset CreatedAt, DateTimeOffset FailedAt, string Action, bool WasRetried);

/// <param name="Lane">"Delivery" or "Assistant".</param>
/// <param name="IsStuck">A loop has been on one job well past its timeout. Reported only: SnapFix keeps answering ready.</param>
/// <param name="BusySince">When the lane's longest-running current job began, if any.</param>
public sealed record JobLaneResponse(string Lane, bool IsStuck, DateTimeOffset? BusySince);

/// <summary>
/// Minimum job operations for the owner (ADR 0020): what needs attention, retrying a dead photo clean-up or stock fill, and marking any other
/// dead job handled. <c>jobs</c> has no row-level security, so these are platform endpoints like the password change: no
/// tenant transaction, every statement names the shop from the cookie, and each action is one UPDATE that has committed
/// before it is logged.
/// </summary>
public static class JobOperationsEndpoints
{
    public const string LogCategory = "SnapFix.Operations";

    public const string Retried = "job-retried-by-owner";

    public const string MarkedHandled = "job-marked-handled-by-owner";

    private const int ListLimit = 50;

    public static void MapJobOperationsEndpoints(this RouteGroupBuilder api)
    {
        var jobs = api.MapGroup("/jobs")
            .WithTags("Jobs")
            .RequireAuthorization(AuthorizationPolicies.ManageShopConfiguration)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        jobs.MapGet("/status", GetJobStatus).WithName("GetJobStatus");
        jobs.MapPost("/{id:guid}/retry", RetryJob)
            .WithName("RetryJob")
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        jobs.MapPost("/{id:guid}/handled", MarkJobHandled)
            .WithName("MarkJobHandled")
            .ClassifyWrite(WriteKind.Configuration)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>The shop's jobs that need attention, and this process's lanes. Metadata only.</summary>
    internal static async Task<Results<Ok<JobStatusResponse>, ProblemHttpResult>> GetJobStatus(
        ITenantContext tenant,
        JobOperations operations,
        JobHandlerRegistry registry,
        JobRunnerHeartbeat heartbeat,
        CancellationToken cancellationToken)
    {
        if (!tenant.IsSet)
        {
            return NoShop();
        }

        var dead = await operations.DeadJobsAsync(tenant.TenantId, ListLimit + 1, cancellationToken);
        var backlog = await operations.BacklogAsync(tenant.TenantId, cancellationToken);
        var lanes = heartbeat.Lanes().Select(l => new JobLaneResponse(l.Lane.ToString(), l.IsStuck, l.BusySince)).ToList();
        var listed = dead.Take(ListLimit)
            .Select(j => new DeadJobResponse(
                j.Id,
                j.Kind,
                registry.LabelOf(j.Kind),
                j.Attempts,
                j.CreatedAt,
                j.FinishedAt,
                registry.ManualActionOf(j.Kind).ToString(),
                j.WasRetried))
            .ToList();
        return TypedResults.Ok(new JobStatusResponse(
            dead.Count > 0 || backlog.IsBehind || lanes.Any(l => l.IsStuck),
            listed,
            dead.Count > ListLimit,
            backlog.OldestCreatedAt,
            backlog.OldestDueSince,
            backlog.IsBehind,
            lanes));
    }

    /// <summary>
    /// Makes a dead photo clean-up or stock fill due again. The runner then runs it under a lease like any job. Only a dead job that needs
    /// attention changes, once: repeating it, or two owners at once, is refused with 409 and runs nothing more.
    /// </summary>
    internal static Task<Results<NoContent, ProblemHttpResult>> RetryJob(
        Guid id, ClaimsPrincipal owner, ITenantContext tenant, JobOperations operations, ILoggerFactory loggers,
        CancellationToken cancellationToken) =>
        ActAsync(id, owner, tenant, loggers, Retried, operations.RetryAsync, cancellationToken);

    /// <summary>
    /// Records that the owner dealt with a dead job that is never run again by hand, such as a reply that could not be
    /// delivered. Nothing is sent. Only once: repeating it is refused with 409.
    /// </summary>
    internal static Task<Results<NoContent, ProblemHttpResult>> MarkJobHandled(
        Guid id, ClaimsPrincipal owner, ITenantContext tenant, JobOperations operations, ILoggerFactory loggers,
        CancellationToken cancellationToken) =>
        ActAsync(id, owner, tenant, loggers, MarkedHandled, operations.MarkHandledAsync, cancellationToken);

    private static async Task<Results<NoContent, ProblemHttpResult>> ActAsync(
        Guid id,
        ClaimsPrincipal owner,
        ITenantContext tenant,
        ILoggerFactory loggers,
        string operationEvent,
        Func<Guid, Guid, Guid, CancellationToken, Task<JobActionOutcome>> act,
        CancellationToken cancellationToken)
    {
        if (!tenant.IsSet)
        {
            return NoShop();
        }

        var ownerId = Guid.Parse(owner.FindFirstValue(ClaimTypes.NameIdentifier)!);
        switch (await act(tenant.TenantId, id, ownerId, cancellationToken))
        {
            case JobActionOutcome.Done:
                // The UPDATE ran outside any transaction, so it has committed: the log records a change that persisted.
                loggers.CreateLogger(LogCategory).LogWarning(
                    "Operations event {OperationEvent}: job {JobId} in shop {TenantId}, by owner {OwnerId}",
                    operationEvent,
                    id,
                    tenant.TenantId,
                    ownerId);
                return TypedResults.NoContent();
            case JobActionOutcome.NotFound:
                return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "There is no such job in this shop.");
            case JobActionOutcome.NotAllowed:
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status409Conflict, title: "This kind of job does not allow that.");
            default:
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "This job does not need attention any more. Reload to see where it stands.");
        }
    }

    private static ProblemHttpResult NoShop() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "This account is not associated with a shop.");
}
