using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>Runs jobs until the process stops. Does nothing while no handler is registered.</summary>
public sealed class JobRunnerService(
    JobRunner runner, JobHandlerRegistry registry, IOptions<JobOptions> options, ILogger<JobRunnerService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (registry.Kinds.Count == 0)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await runner.RunNextAsync(stoppingToken))
                {
                    await Task.Delay(options.Value.PollInterval, stoppingToken);
                }
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The database may be unavailable for a while; stopping would stop the whole API.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                logger.LogError(exception, "The job runner could not claim a job");
                await Task.Delay(options.Value.PollInterval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
