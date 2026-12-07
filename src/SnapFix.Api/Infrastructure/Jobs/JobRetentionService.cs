using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>
/// Runs <see cref="JobRetention"/> once an interval, a batch at a time with a pause between, until a batch comes back
/// short. The first run waits one interval, so a starting process does not begin with it.
/// </summary>
public sealed class JobRetentionService(
    IServiceScopeFactory scopes, IOptions<JobOptions> options, TimeProvider time, ILogger<JobRetentionService> logger)
    : BackgroundService
{
    private static readonly TimeSpan BetweenBatches = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.RetentionInterval, time);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    return;
                }

                var deleted = 0;
                int batch;
                do
                {
                    await using var scope = scopes.CreateAsyncScope();
                    batch = await scope.ServiceProvider.GetRequiredService<JobRetention>().DeleteBatchAsync(stoppingToken);
                    deleted += batch;
                    if (batch == JobRetention.BatchSize)
                    {
                        await Task.Delay(BetweenBatches, time, stoppingToken);
                    }
                }
                while (batch == JobRetention.BatchSize);

                if (deleted > 0)
                {
                    logger.LogInformation("Deleted {JobCount} finished jobs past their retention", deleted);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The next interval tries again; retention must never stop the API.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                logger.LogError(exception, "Deleting finished jobs past their retention failed; trying again next interval");
            }
        }
    }
}
