using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>Claims and runs one job at a time, in one lane (ADR 0005, section 6, and ADR 0007).</summary>
public sealed class JobRunner(
    IServiceScopeFactory scopes, JobHandlerRegistry registry, IOptions<JobOptions> options, ILogger<JobRunner> logger)
{
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Runs the next job of any lane, trying the delivery lane first. False if there was none.</summary>
    public async Task<bool> RunNextAsync(CancellationToken stoppingToken)
    {
        foreach (var lane in Enum.GetValues<JobLane>())
        {
            if (await RunNextAsync(lane, stoppingToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Runs the next job of one lane, with that lane's lease and timeout. False if there was none.</summary>
    public async Task<bool> RunNextAsync(JobLane lane, CancellationToken stoppingToken)
    {
        var kinds = registry.KindsIn(lane);
        if (kinds.Count == 0)
        {
            return false;
        }

        var timing = options.Value.For(lane);
        ClaimedJob? job;
        await using (var scope = scopes.CreateAsyncScope())
        {
            job = await scope.ServiceProvider.GetRequiredService<JobStore>()
                .ClaimAsync(kinds, timing.Lease, stoppingToken);
        }

        if (job is null)
        {
            return false;
        }

        if (job.IsExhausted)
        {
            // At the start, so that a dead-letter attempt that crashes leaves a trace too.
            logger.LogError(
                "Job {JobId} ({JobKind}, {JobAge} old) used every attempt and is being dead-lettered", job.Id, job.Kind, job.Age);
        }

        using var timeout = new CancellationTokenSource();
        try
        {
            timeout.CancelAfter(timing.HandlerTimeout);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
            await using var overdue = WarnWhileOverdue(job, lane, timing.HandlerTimeout);
            if (!await ExecuteAsync(job, either.Token))
            {
                logger.LogWarning("Job {JobId} ({JobKind}) lost its lease; nothing was written", job.Id, job.Kind);
            }
            else if (job.IsExhausted)
            {
                logger.LogError("Job {JobId} ({JobKind}) was dead-lettered", job.Id, job.Kind);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested && !timeout.IsCancellationRequested)
        {
            // Shutting down is not the job's fault: hand it over now, without counting the attempt. An error or
            // a timeout that happens to coincide with the shutdown does count.
            await ReleaseAsync(job, (store, ct) => store.TryHandOverAsync(job, ct));
        }
#pragma warning disable CA1031 // Whatever a handler throws, the job is retried and the runner goes on.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TimeSpan delay;
            if (job.IsExhausted)
            {
                delay = JobPolicy.DelayAfterFailedDeadLetter(job.Age);
                logger.LogError(
                    exception,
                    "Job {JobId} ({JobKind}, {JobAge} old) could not be dead-lettered and holds back later jobs with its ordering key; trying again in {Delay}",
                    job.Id,
                    job.Kind,
                    job.Age,
                    delay);
            }
            else
            {
                delay = JobPolicy.DelayAfter(job.Attempts);
                logger.LogWarning(
                    exception, "Job {JobId} ({JobKind}) failed on attempt {Attempt}", job.Id, job.Kind, job.Attempts);
            }

            await ReleaseAsync(job, (store, ct) => store.TryReleaseAsync(job, delay, ct));
        }

        return true;
    }

    private async Task<bool> ExecuteAsync(ClaimedJob job, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<TenantContext>().Set(job.TenantId);
        services.GetRequiredService<JobLease>().Set(job);
        var handler = (IJobHandler)services.GetRequiredService(registry.HandlerType(job.Kind));
        var context = new JobContext(job.Id, job.TenantId, job.SubjectId, job.Attempts);

        var completion = job.IsExhausted
            ? await handler.DeadLetterAsync(context, cancellationToken)
            : await handler.HandleAsync(context, cancellationToken);

        // The final writes must not be based on what the handler loaded before calling another system.
        services.GetRequiredService<AppDbContext>().ChangeTracker.Clear();
        await using var transaction = await services.GetRequiredService<TenantUnitOfWork>().BeginAsync(cancellationToken);

        // First, so that the job row is locked against a takeover while the final writes run.
        if (!await services.GetRequiredService<JobStore>().TryFinishAsync(job, cancellationToken))
        {
            return false;
        }

        await completion(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// A handler that ignores its cancellation cannot be stopped safely: abandoning it would let its effects run
    /// beside the next attempt's. It blocks one loop of its lane (never the other lane), so it must at least be noticed.
    /// </summary>
    private Timer WarnWhileOverdue(ClaimedJob job, JobLane lane, TimeSpan timeout) =>
        new(
            _ => logger.LogError(
                "Job {JobId} ({JobKind}) ignores its cancellation and blocks a loop of this process's {JobLane} lane",
                job.Id,
                job.Kind,
                lane),
            state: null,
            dueTime: timeout * 1.5,
            period: timeout);

    private async Task ReleaseAsync(ClaimedJob job, Func<JobStore, CancellationToken, Task<bool>> release)
    {
        try
        {
            using var timeout = new CancellationTokenSource(ReleaseTimeout);
            await using var scope = scopes.CreateAsyncScope();
            await release(scope.ServiceProvider.GetRequiredService<JobStore>(), timeout.Token);
        }
#pragma warning disable CA1031 // The lease expires by itself, so a failed release only delays the job.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Job {JobId} ({JobKind}) could not be released", job.Id, job.Kind);
        }
    }
}
