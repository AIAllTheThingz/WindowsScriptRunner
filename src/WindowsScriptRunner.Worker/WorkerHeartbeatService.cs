using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Workers;
using WindowsScriptRunner.Infrastructure.Persistence;

namespace WindowsScriptRunner.Worker;

public sealed class WorkerHeartbeatService(
    IServiceScopeFactory scopeFactory,
    WorkerIdentity identity,
    WorkerRuntimeState state,
    WorkerMetrics metrics,
    IWorkerDelay delay,
    IWorkerRandom random,
    IClock clock,
    IOptions<WorkerOptions> options,
    ILogger<WorkerHeartbeatService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configured = options.Value;
        var interval = TimeSpan.FromSeconds(configured.HeartbeatIntervalSeconds);
        var staleAfter = TimeSpan.FromSeconds(configured.WorkerStaleAfterSeconds);
        var failureBackoff = new WorkerBackoff(
            interval,
            TimeSpan.FromSeconds(configured.PersistenceFailureBackoffMaximumSeconds),
            random);
        var lastSuccess = clock.UtcNow;
        var nextDelay = interval;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await delay.DelayAsync(nextDelay, stoppingToken);
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var heartbeatUtc = await scope.ServiceProvider
                        .GetRequiredService<RecordWorkerHeartbeatHandler>()
                        .HandleAsync(
                            new RecordWorkerHeartbeatCommand(identity.NodeId),
                            stoppingToken);
                    lastSuccess = clock.UtcNow;
                    nextDelay = interval;
                    state.MarkHeartbeat(true);
                    metrics.HeartbeatSuccess();
                    failureBackoff.Reset();
                    logger.LogDebug(
                        "Worker {WorkerNodeId} heartbeat persisted at {HeartbeatUtc}.",
                        identity.NodeId,
                        heartbeatUtc);
                }
                catch (PersistenceUnavailableException exception)
                {
                    state.MarkHeartbeat(false);
                    metrics.HeartbeatFailure();
                    var sinceLastSuccess = clock.UtcNow - lastSuccess;
                    // Stay up and keep retrying: a stopped service would not resume when SQL Server returns.
                    logger.Log(
                        sinceLastSuccess >= staleAfter ? LogLevel.Error : LogLevel.Warning,
                        exception,
                        "Worker {WorkerNodeId} heartbeat persistence is unavailable; no heartbeat stored for {SecondsSinceHeartbeat} seconds. New claims are paused.",
                        identity.NodeId,
                        (long)sinceLastSuccess.TotalSeconds);
                    nextDelay = failureBackoff.Next();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Worker {WorkerNodeId} heartbeat service stopped cleanly.",
                identity.NodeId);
        }
        catch (Exception exception)
        {
            state.MarkHeartbeat(false);
            logger.LogError(
                exception,
                "Worker {WorkerNodeId} heartbeat service failed unexpectedly.",
                identity.NodeId);
            throw;
        }
    }
}
