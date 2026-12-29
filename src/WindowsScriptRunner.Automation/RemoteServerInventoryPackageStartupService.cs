using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.PowerShell;

namespace WindowsScriptRunner.Automation;

internal sealed class RemoteServerInventoryPackageStartupService(
    IServiceScopeFactory scopeFactory,
    IReviewedPowerShellArtifactFactory artifactFactory,
    IOptions<RemoteServerInventoryPackageOptions> options,
    ILogger<RemoteServerInventoryPackageStartupService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _ = artifactFactory.Resolve(RemoteServerInventoryJobWorkHandler.Artifact);
        if (options.Value.WatchService)
        {
            _ = artifactFactory.Resolve(WatchedServiceReader.Artifact);
        }

        var registered = options.Value.RegisterOnStartup &&
            await ReviewedPackageRegistration.RegisterAsync(
                scopeFactory,
                RemoteServerInventoryPackage.DefinitionId,
                RemoteServerInventoryPackage.CreateDefinition,
                existing =>
                {
                    if (!RemoteServerInventoryPackage.Matches(existing))
                    {
                        throw new AutomationPackageTrustException(
                            "The registered package does not match the reviewed version.");
                    }
                },
                cancellationToken);
        logger.LogInformation(
            "Automation package {PackageId} version {PackageVersion} is enabled. Registered on this startup: {Registered}.",
            RemoteServerInventoryPackage.PackageId,
            RemoteServerInventoryPackage.PackageVersion,
            registered);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
