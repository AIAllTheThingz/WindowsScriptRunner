using Microsoft.Extensions.DependencyInjection;
using WindowsScriptRunner.Application.Queue;
using WindowsScriptRunner.Application.Reports;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Domain.Scripts;
using WindowsScriptRunner.PowerShell;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Automation;

internal sealed class LocalHostInventoryJobWorkHandler(
    IServiceScopeFactory scopeFactory,
    LocalHostInventoryArtifactCatalog catalog,
    IPowerShellExecutionBoundary executionBoundary,
    LocalHostInventoryReportParser reportParser) :
    InventoryJobWorkHandler<ValidatedLocalHostInventoryReport>(scopeFactory, executionBoundary)
{
    public override IReadOnlySet<JobWorkRoute> SupportedRoutes =>
        LocalHostInventoryPackageMetadata.SupportedRoutes;

    protected override PowerShellExecutionRequest CreateRequest(
        ClaimedJobWork work,
        Job job,
        ScriptDefinition definition)
    {
        if (!LocalHostInventoryWorkerTargetPolicy.HasExactTarget(job, work.WorkerNodeId))
        {
            throw new AutomationPackageTrustException(
                "The claimed package job is assigned to a different worker node.");
        }

        var version = definition.Versions.SingleOrDefault(candidate =>
            candidate.Id == job.ScriptVersionId)
            ?? throw new AutomationPackageTrustException(
                "The pinned package version could not be loaded.");
        var trustedScript = catalog.Resolve(definition, version);
        var arguments = LocalHostInventoryParameterMapper.Map(
            job,
            version,
            LocalHostInventoryPackageMetadata.AllowedParameterNames);
        return new PowerShellExecutionRequest(
            new PowerShellExecutionId(job.Id.Value),
            trustedScript,
            arguments,
            TimeSpan.FromMinutes(version.DefaultTimeoutMinutes));
    }

    protected override ValidatedLocalHostInventoryReport Parse(
        PowerShellExecutionRequest request,
        LocalHostInventoryProcessResult result) =>
        reportParser.Parse(result);

    protected override Task CompleteAsync(
        IServiceProvider services,
        ClaimedJobWork work,
        ValidatedLocalHostInventoryReport inventory,
        CancellationToken cancellationToken) =>
        services
            .GetRequiredService<CompleteLocalHostInventoryDryRunHandler>()
            .HandleAsync(
                new CompleteLocalHostInventoryDryRunCommand(
                    work.JobId,
                    work.Credentials,
                    inventory,
                    Actor(work)),
                cancellationToken);
}
