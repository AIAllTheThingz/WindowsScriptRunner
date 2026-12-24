using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.Worker;

/// <summary>
/// Starts the nightly server collection and deletes old collections. Each part runs only when it is configured.
/// </summary>
public sealed class ServerCollectionScheduleService(
    IServiceScopeFactory scopeFactory,
    IWorkerDelay delay,
    IOptions<RemoteServerInventoryPackageOptions> options,
    TimeZoneInfo timeZone,
    ILogger<ServerCollectionScheduleService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configured = options.Value;
        if (!configured.Enabled || (configured.NightlyRunTime is null && configured.RetentionDays == 0))
        {
            return;
        }

        logger.LogInformation(
            "Server collection schedule started. Nightly run: {NightlyRunTime} ({TimeZone}); retention in days: {RetentionDays}.",
            configured.NightlyRunTime,
            timeZone.Id,
            configured.RetentionDays);
        while (!stoppingToken.IsCancellationRequested)
        {
            await delay.DelayAsync(Interval, stoppingToken);
            if (configured.NightlyRunTime is { } start)
            {
                await AttemptAsync(services => StartNightlyRunAsync(services, start, stoppingToken), stoppingToken);
            }

            if (configured.RetentionDays > 0)
            {
                await AttemptAsync(
                    services => DeleteOldAsync(services, configured.RetentionDays, stoppingToken),
                    stoppingToken);
            }
        }
    }

    private async Task StartNightlyRunAsync(
        IServiceProvider services,
        TimeOnly start,
        CancellationToken cancellationToken)
    {
        try
        {
            var run = await services
                .GetRequiredService<RequestNightlyServerCollectionHandler>()
                .HandleAsync(start, timeZone, cancellationToken);
            if (run is not null)
            {
                logger.LogInformation(
                    "Nightly server collection {RunId} started for {Requested} servers; {Skipped} were still being collected.",
                    run.RunId,
                    run.Requested,
                    run.Skipped);
            }
        }
        catch (ApplicationValidationException exception)
        {
            logger.LogInformation("Nightly server collection is waiting: {Reason}", exception.Message);
        }
    }

    private async Task DeleteOldAsync(
        IServiceProvider services,
        int retentionDays,
        CancellationToken cancellationToken)
    {
        var deleted = await services
            .GetRequiredService<DeleteOldServerCollectionsHandler>()
            .HandleAsync(retentionDays, cancellationToken);
        if (deleted > 0)
        {
            logger.LogInformation("Deleted {Deleted} old server collections.", deleted);
        }
    }

    private async Task AttemptAsync(Func<IServiceProvider, Task> step, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await step(scope.ServiceProvider);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // Another Worker may have been faster. No failure here may stop the Worker from running jobs.
            logger.LogWarning(exception, "A server collection schedule step failed. It is tried again in a minute.");
        }
    }
}

/// <summary>Everything the schedule does is recorded under this name and not under a person's.</summary>
internal sealed class ServerCollectionScheduleUser : ICurrentUser
{
    public UserIdentity User { get; } = new("system:server-collection-schedule");
}
