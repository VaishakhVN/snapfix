using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Jobs;

/// <summary>
/// Runs jobs until the process stops: one loop per slot of each lane that has kinds (ADR 0007). The loops share
/// nothing but the database, so a handler that waits for a model holds back only its own loop. Does nothing while no
/// handler is registered.
/// </summary>
public sealed class JobRunnerService(
    JobRunner runner,
    JobHandlerRegistry registry,
    IOptions<JobOptions> options,
    JobRunnerHeartbeat heartbeat,
    ILogger<JobRunnerService> logger)
    : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var loops = new List<Task>();
        foreach (var lane in Enum.GetValues<JobLane>())
        {
            if (registry.KindsIn(lane).Count == 0)
            {
                continue;
            }

            for (var slot = 0; slot < options.Value.For(lane).Slots; slot++)
            {
                // Task.Run, so that no loop runs on the host's startup path before its first await.
                var number = slot;
                heartbeat.Idle(lane, number);
                loops.Add(Task.Run(() => RunLaneAsync(lane, number, stoppingToken), CancellationToken.None));
            }
        }

        return Task.WhenAll(loops);
    }

    private async Task RunLaneAsync(JobLane lane, int slot, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                heartbeat.Busy(lane, slot);
                var ran = await runner.RunNextAsync(lane, stoppingToken);
                heartbeat.Idle(lane, slot);
                if (!ran)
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
                heartbeat.Idle(lane, slot);
                logger.LogError(exception, "The {JobLane} lane could not claim a job", lane);
                await Task.Delay(options.Value.PollInterval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
