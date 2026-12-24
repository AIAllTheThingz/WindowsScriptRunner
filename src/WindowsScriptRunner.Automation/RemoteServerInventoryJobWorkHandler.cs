using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Queue;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Domain.Scripts;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.PowerShell;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Automation;

internal sealed class RemoteServerInventoryJobWorkHandler(
    IServiceScopeFactory scopeFactory,
    IReviewedPowerShellArtifactFactory artifactFactory,
    IPowerShellExecutionBoundary executionBoundary,
    IOptions<RemoteServerInventoryPackageOptions> options) :
    InventoryJobWorkHandler<ValidatedServerInventory>(scopeFactory, executionBoundary)
{
    private const string ServerNameArgument = "ServerName";

    internal static ReviewedPowerShellArtifact Artifact { get; } =
        new(
            RemoteServerInventoryPackage.PackageId,
            RemoteServerInventoryPackage.RelativeScriptPath,
            RemoteServerInventoryPackage.Sha256,
            [ServerNameArgument]);

    public override IReadOnlySet<JobWorkRoute> SupportedRoutes { get; } =
        new HashSet<JobWorkRoute> { new(JobWorkKind.DryRun, RemoteServerInventoryPackage.VersionId) };

    protected override PowerShellExecutionRequest CreateRequest(
        ClaimedJobWork work,
        Job job,
        ScriptDefinition definition)
    {
        if (!RemoteServerInventoryPackage.Matches(definition) || job.Parameters.Count != 0 || job.Targets.Count != 1)
        {
            throw new AutomationPackageTrustException(
                "The job does not match the reviewed remote server inventory package.");
        }

        // ServerName rejects IP addresses, short names and anything that is not a plain DNS name.
        var server = new ServerName(job.Targets.Single().Name.Value).Value;
        if (!options.Value.AllowedDomainSuffixes.Any(suffix =>
            server.EndsWith($".{suffix}", StringComparison.OrdinalIgnoreCase)))
        {
            throw new AutomationPackageTrustException(
                "The requested server is outside the domains this Worker may connect to.");
        }

        return new PowerShellExecutionRequest(
            new PowerShellExecutionId(job.Id.Value),
            artifactFactory.Resolve(Artifact),
            [new PowerShellArgument(ServerNameArgument, server, PowerShellArgumentSensitivity.NonSensitive)],
            TimeSpan.FromMinutes(definition.Versions.Single().DefaultTimeoutMinutes));
    }

    protected override async Task CheckCurrentStateAsync(
        IServiceProvider services,
        Job job,
        CancellationToken cancellationToken)
    {
        // An administrator may have disabled the server while its job was queued.
        var servers = await services
            .GetRequiredService<IManagedServerRepository>()
            .ListByNameAsync([new ServerName(job.Targets.Single().Name.Value)], cancellationToken);
        if (!servers.Any(server => server.IsEnabled))
        {
            throw new AutomationPackageTrustException("The server is not enabled for collection.");
        }
    }

    protected override ValidatedServerInventory Parse(
        PowerShellExecutionRequest request,
        LocalHostInventoryProcessResult result) =>
        RemoteServerInventoryReportParser.Parse(result, request.Arguments.Single().Value);

    protected override Task CompleteAsync(
        IServiceProvider services,
        ClaimedJobWork work,
        ValidatedServerInventory inventory,
        CancellationToken cancellationToken) =>
        services
            .GetRequiredService<CompleteServerCollectionHandler>()
            .HandleAsync(
                new CompleteServerCollectionCommand(work.JobId, work.Credentials, inventory, Actor(work)),
                cancellationToken);

    protected override Task TerminateAsync(
        IServiceProvider services,
        ClaimedJobWork work,
        ExecutionOutcome outcome,
        PowerShellExecutionResult? result,
        CancellationToken cancellationToken)
    {
        // The exit codes are set in Collect-RemoteServerInventory.ps1. Code 0 here means the parser refused the answer.
        var exitCode = result?.TerminationReason == PowerShellTerminationReason.Exited ? result.ExitCode : null;
        ServerCollectionFailure? failure = exitCode switch
        {
            10 => ServerCollectionFailure.Unreachable,
            11 => ServerCollectionFailure.AccessDenied,
            0 or 12 => ServerCollectionFailure.InvalidAnswer,
            13 => ServerCollectionFailure.EndpointMissing,
            _ => null,
        };
        return failure is null
            ? base.TerminateAsync(services, work, outcome, result, cancellationToken)
            : services
                .GetRequiredService<FailServerCollectionHandler>()
                .HandleAsync(
                    new FailServerCollectionCommand(
                        work.JobId,
                        work.Credentials,
                        outcome,
                        failure.Value,
                        Actor(work)),
                    cancellationToken);
    }
}
