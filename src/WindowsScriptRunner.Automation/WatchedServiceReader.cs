using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.PowerShell;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Automation;

/// <summary>Runs the one reviewed script that has no job, because a check a minute would fill the job list.</summary>
internal sealed class WatchedServiceReader(
    IReviewedPowerShellArtifactFactory artifactFactory,
    IPowerShellExecutionBoundary executionBoundary,
    IOptions<RemoteServerInventoryPackageOptions> options,
    ILogger<WatchedServiceReader> logger) : IWatchedServiceReader
{
    private const string ServerNameArgument = "ServerName";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    internal static ReviewedPowerShellArtifact Artifact { get; } =
        new(
            "windows.service-watch",
            "windows.service-watch/1.0.0/Read-WatchedService.ps1",
            "282cf67e1cc401870d4be46bae4ba645e5f1e43421899ce5395189936325d9c8",
            [ServerNameArgument]);

    public async Task<WatchedServiceReading> ReadAsync(ServerName server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (!options.Value.Allows(server))
        {
            return new WatchedServiceReading(ServiceWatchResult.Blocked);
        }

        PowerShellExecutionResult result;
        try
        {
            result = await executionBoundary.ExecuteAsync(
                new PowerShellExecutionRequest(
                    PowerShellExecutionId.New(),
                    artifactFactory.Resolve(Artifact),
                    [new PowerShellArgument(ServerNameArgument, server.Value, PowerShellArgumentSensitivity.NonSensitive)],
                    Timeout),
                cancellationToken);
        }
        catch (PowerShellExecutionException exception)
        {
            // Recorded like every other check without an answer. The page would otherwise keep showing the last one.
            logger.LogWarning(exception, "The script of the service watch did not run.");
            return new WatchedServiceReading(ServiceWatchResult.Failed);
        }

        // The exit codes are set in Read-WatchedService.ps1.
        return result.TerminationReason != PowerShellTerminationReason.Exited
            ? new WatchedServiceReading(ServiceWatchResult.Failed)
            : result.ExitCode switch
            {
                0 => Parse(result, server),
                10 => new WatchedServiceReading(ServiceWatchResult.Unreachable),
                11 => new WatchedServiceReading(ServiceWatchResult.AccessDenied),
                12 => new WatchedServiceReading(ServiceWatchResult.InvalidAnswer),
                13 => new WatchedServiceReading(ServiceWatchResult.EndpointMissing),
                _ => new WatchedServiceReading(ServiceWatchResult.Failed),
            };
    }

    private static WatchedServiceReading Parse(PowerShellExecutionResult result, ServerName server)
    {
        try
        {
            var state = ServiceWatchReportParser.Parse(
                LocalHostInventoryResultMapper.ToReportingResult(result),
                server.Value,
                ServiceWatch.ServiceName);
            return new WatchedServiceReading(
                state.IsRunning switch
                {
                    true => ServiceWatchResult.Running,
                    false => ServiceWatchResult.Stopped,
                    null => ServiceWatchResult.Unknown,
                },
                state.ProcessCreatedUtc);
        }
        catch (LocalHostInventoryReportValidationException)
        {
            return new WatchedServiceReading(ServiceWatchResult.InvalidAnswer);
        }
    }
}
