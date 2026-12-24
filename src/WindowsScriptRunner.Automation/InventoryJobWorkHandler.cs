using Microsoft.Extensions.DependencyInjection;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Queue;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Domain.Scripts;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.PowerShell;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Automation;

/// <summary>
/// Runs one leased DryRun of a reviewed inventory package and always resolves the lease, unless it was already lost.
/// </summary>
internal abstract class InventoryJobWorkHandler<TInventory>(
    IServiceScopeFactory scopeFactory,
    IPowerShellExecutionBoundary executionBoundary) : IJobWorkHandler
{
    public abstract IReadOnlySet<JobWorkRoute> SupportedRoutes { get; }

    /// <summary>Checks the job target and the pinned package, and builds the request.</summary>
    protected abstract PowerShellExecutionRequest CreateRequest(
        ClaimedJobWork work,
        Job job,
        ScriptDefinition definition);

    /// <summary>Refuses a valid job that something stored after its request no longer allows.</summary>
    protected virtual Task CheckCurrentStateAsync(
        IServiceProvider services,
        Job job,
        CancellationToken cancellationToken) => Task.CompletedTask;

    protected abstract TInventory Parse(
        PowerShellExecutionRequest request,
        LocalHostInventoryProcessResult result);

    protected abstract Task CompleteAsync(
        IServiceProvider services,
        ClaimedJobWork work,
        TInventory inventory,
        CancellationToken cancellationToken);

    /// <summary><c>result</c> is null when the package did not run to an end.</summary>
    protected virtual Task TerminateAsync(
        IServiceProvider services,
        ClaimedJobWork work,
        ExecutionOutcome outcome,
        PowerShellExecutionResult? result,
        CancellationToken cancellationToken) =>
        services
            .GetRequiredService<TerminateLeasedDryRunHandler>()
            .HandleAsync(
                new TerminateLeasedDryRunCommand(
                    work.JobId,
                    work.Credentials,
                    outcome,
                    Actor(work)),
                cancellationToken);

    protected static UserIdentity Actor(ClaimedJobWork work) =>
        new($"worker:{work.WorkerNodeId}");

    public async Task HandleAsync(
        ClaimedJobWork work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        PowerShellExecutionResult? result = null;
        try
        {
            var request = await PrepareAsync(work, cancellationToken);
            await StartDryRunAsync(work, cancellationToken);
            result = await executionBoundary.ExecuteAsync(
                request,
                cancellationToken);
            var mapping = LocalHostInventoryResultMapper.Map(result);
            if (mapping.Succeeded)
            {
                var inventory = Parse(request, ToReportingResult(result));
                await CompleteAsync(work, inventory, cancellationToken);
                return;
            }

            await TerminateAsync(
                work,
                mapping.Outcome ??
                    throw new AutomationPackageTrustException(
                        "A failed package result requires a terminal outcome."),
                result,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!await IsCurrentLeaseAsync(work))
            {
                throw;
            }

            await TerminateAsync(
                work,
                ExecutionOutcome.Cancelled,
                null,
                CancellationToken.None);
        }
        catch (Exception exception) when (exception is
            AutomationPackageTrustException or
            PowerShellScriptTrustException or
            DomainException)
        {
            await TerminateAsync(work, ExecutionOutcome.Blocked, null, CancellationToken.None);
        }
        catch (Exception exception) when (exception is
            PowerShellRuntimeNotFoundException or
            PowerShellRuntimeValidationException or
            PowerShellProcessStartException)
        {
            await TerminateAsync(work, ExecutionOutcome.NotRun, null, CancellationToken.None);
        }
        catch (Exception exception) when (exception is
            PowerShellExecutionException or
            LocalHostInventoryReportValidationException)
        {
            await TerminateAsync(work, ExecutionOutcome.Failed, result, CancellationToken.None);
        }
    }

    private async Task<PowerShellExecutionRequest> PrepareAsync(
        ClaimedJobWork work,
        CancellationToken cancellationToken)
    {
        EnsureSupportedRoute(work);
        await using var scope = scopeFactory.CreateAsyncScope();
        var inspection = await scope.ServiceProvider
            .GetRequiredService<InspectJobLeaseHandler>()
            .HandleAsync(
                new InspectJobLeaseQuery(work.JobId, work.Credentials),
                cancellationToken);
        if (!inspection.IsCurrent)
        {
            throw new ApplicationConflictException(
                "The claimed package lease is no longer current.");
        }

        var job = await scope.ServiceProvider
            .GetRequiredService<IJobRepository>()
            .GetByIdAsync(work.JobId, cancellationToken)
            ?? throw new AutomationPackageTrustException(
                "The claimed package job could not be loaded.");
        var now = await scope.ServiceProvider
            .GetRequiredService<IWorkerCoordinationClock>()
            .GetUtcNowAsync(cancellationToken);
        job.ValidateWorkLease(work.Credentials, JobWorkKind.DryRun, now);
        if (job.ScriptVersionId != work.ScriptVersionId)
        {
            throw new AutomationPackageTrustException(
                "The claimed job script version does not match the supported route.");
        }

        var definition = await scope.ServiceProvider
            .GetRequiredService<IScriptDefinitionRepository>()
            .GetByIdAsync(job.ScriptDefinitionId, cancellationToken)
            ?? throw new AutomationPackageTrustException(
                "The pinned package definition could not be loaded.");
        var request = CreateRequest(work, job, definition);
        await CheckCurrentStateAsync(scope.ServiceProvider, job, cancellationToken);
        return request;
    }

    private async Task StartDryRunAsync(
        ClaimedJobWork work,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<StartLeasedDryRunHandler>()
            .HandleAsync(
                new StartLeasedDryRunCommand(
                    work.JobId,
                    work.Credentials,
                    Actor(work)),
                cancellationToken);
    }

    private async Task CompleteAsync(
        ClaimedJobWork work,
        TInventory inventory,
        CancellationToken cancellationToken)
    {
        const int maximumAttempts = 3;
        for (var attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            try
            {
                await CompleteAsync(scope.ServiceProvider, work, inventory, cancellationToken);
                return;
            }
            catch (ApplicationConflictException) when (attempt < maximumAttempts)
            {
                continue;
            }
        }
    }

    private async Task TerminateAsync(
        ClaimedJobWork work,
        ExecutionOutcome outcome,
        PowerShellExecutionResult? result,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await TerminateAsync(scope.ServiceProvider, work, outcome, result, cancellationToken);
    }

    private async Task<bool> IsCurrentLeaseAsync(ClaimedJobWork work)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inspection = await scope.ServiceProvider
            .GetRequiredService<InspectJobLeaseHandler>()
            .HandleAsync(
                new InspectJobLeaseQuery(work.JobId, work.Credentials),
                CancellationToken.None);
        return inspection.IsCurrent;
    }

    private void EnsureSupportedRoute(ClaimedJobWork work)
    {
        var route = new JobWorkRoute(work.WorkKind, work.ScriptVersionId);
        if (!SupportedRoutes.Contains(route))
        {
            throw new AutomationPackageTrustException(
                "The claimed work route is not supported by this package.");
        }
    }

    private static LocalHostInventoryProcessResult ToReportingResult(
        PowerShellExecutionResult result) =>
        new(
            result.ExecutionId.Value,
            result.StartedUtc,
            result.CompletedUtc,
            result.ExitCode,
            result.StandardOutput,
            result.StandardError,
            result.StandardOutputTruncated,
            result.StandardErrorTruncated,
            result.TerminationReason == PowerShellTerminationReason.Exited);
}
