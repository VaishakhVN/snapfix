using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>Claims and runs one job at a time (ADR 0005, section 6).</summary>
public sealed class JobRunner(
    IServiceScopeFactory scopes, JobHandlerRegistry registry, IOptions<JobOptions> options, ILogger<JobRunner> logger)
{
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Runs the next job. False if there was none.</summary>
    public async Task<bool> RunNextAsync(CancellationToken stoppingToken)
    {
        ClaimedJob? job;
        await using (var scope = scopes.CreateAsyncScope())
        {
            job = await scope.ServiceProvider.GetRequiredService<JobStore>()
                .ClaimAsync(registry.Kinds, options.Value.Lease, stoppingToken);
        }

        if (job is null)
        {
            return false;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(options.Value.HandlerTimeout);
            if (!await ExecuteAsync(job, timeout.Token))
            {
                logger.LogWarning("Job {JobId} ({JobKind}) lost its lease; nothing was written", job.Id, job.Kind);
            }
            else if (job.IsExhausted)
            {
                logger.LogError("Job {JobId} ({JobKind}) was dead-lettered", job.Id, job.Kind);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down is not the job's fault: hand it over now instead of after the lease.
            await ReleaseAsync(job, TimeSpan.Zero);
        }
#pragma warning disable CA1031 // Whatever a handler throws, the job is retried and the runner goes on.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            logger.LogWarning(
                exception, "Job {JobId} ({JobKind}) failed on attempt {Attempt}", job.Id, job.Kind, job.Attempts);

            // Failing to dead-letter is retried at the pace of a crash, until the outcome is recorded.
            await ReleaseAsync(job, job.IsExhausted ? options.Value.Lease : JobPolicy.DelayAfter(job.Attempts));
        }

        return true;
    }

    private async Task<bool> ExecuteAsync(ClaimedJob job, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<TenantContext>().Set(job.TenantId);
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

    private async Task ReleaseAsync(ClaimedJob job, TimeSpan delay)
    {
        try
        {
            using var timeout = new CancellationTokenSource(ReleaseTimeout);
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<JobStore>().TryReleaseAsync(job, delay, timeout.Token);
        }
#pragma warning disable CA1031 // The lease expires by itself, so a failed release only delays the job.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Job {JobId} ({JobKind}) could not be released", job.Id, job.Kind);
        }
    }
}
