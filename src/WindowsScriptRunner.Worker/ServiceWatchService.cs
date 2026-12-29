using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Domain;

namespace WindowsScriptRunner.Worker;

/// <summary>Checks the watched service about once a minute, when it is configured. It only reads.</summary>
public sealed class ServiceWatchService(
    IServiceScopeFactory scopeFactory,
    IWorkerDelay delay,
    IOptions<RemoteServerInventoryPackageOptions> options,
    ILogger<ServiceWatchService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !options.Value.WatchService)
        {
            return;
        }

        logger.LogInformation("The service watch started.");
        ServiceWatchResult? last = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            await delay.DelayAsync(Interval, stoppingToken);
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var result = await scope.ServiceProvider
                    .GetRequiredService<CheckServiceWatchHandler>()
                    .HandleAsync(stoppingToken);
                // Only a change, because a server that stays off would otherwise fill the log.
                if (result is not null && result != last)
                {
                    logger.Log(
                        result is ServiceWatchResult.Running or ServiceWatchResult.Stopped
                            ? LogLevel.Information
                            : LogLevel.Warning,
                        "The check of the watched service now gives {Result}.",
                        result);
                    last = result;
                }
            }
            catch (ApplicationConflictException)
            {
                logger.LogInformation(
                    "The answer about the watched service was thrown away: the rule was saved or checked in the meantime.");
                // Two Workers that check at the same moment would otherwise stay in step.
                await delay.DelayAsync(Interval / 2, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // No failure here may stop the Worker from running jobs.
                logger.LogWarning(exception, "The watched service was not checked. It is tried again in a minute.");
            }
        }
    }
}
