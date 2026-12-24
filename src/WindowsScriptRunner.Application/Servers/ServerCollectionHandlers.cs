using System.Globalization;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Jobs;
using WindowsScriptRunner.Application.Queue;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Application.Servers;

/// <summary>
/// A null environment means every enabled server. A caller that must not start the same run twice names its
/// <c>RunId</c>; the second request with that identifier fails with a conflict.
/// </summary>
public sealed record RequestServerCollectionCommand(string? Environment, Guid? RunId = null);

/// <summary><c>Skipped</c> counts servers whose previous collection has not finished.</summary>
public sealed record RequestServerCollectionResult(Guid RunId, int Requested, int Skipped);

public sealed record CompleteServerCollectionCommand(
    JobId JobId,
    JobLeaseCredentials Credentials,
    ValidatedServerInventory Inventory,
    UserIdentity ActingUser);

public sealed record FailServerCollectionCommand(
    JobId JobId,
    JobLeaseCredentials Credentials,
    ExecutionOutcome Outcome,
    ServerCollectionFailure Failure,
    UserIdentity ActingUser);

/// <summary>Queues one job for each enabled server, all in one transaction and with the same run identifier.</summary>
public sealed class RequestServerCollectionHandler(
    IScriptDefinitionRepository scriptRepository,
    IManagedServerRepository serverRepository,
    IServerCollectionRepository collectionRepository,
    IJobRepository jobRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock,
    ICurrentUser currentUser)
{
    // Longer than 800 servers can take one at a time. A job that waits longer has no Worker that will take it.
    private static readonly TimeSpan AbandonedAfter = TimeSpan.FromHours(24);

    public async Task<RequestServerCollectionResult> HandleAsync(
        RequestServerCollectionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var requester = currentUser.User;
        var definition = await scriptRepository.GetByIdAsync(
            RemoteServerInventoryPackage.DefinitionId,
            cancellationToken);
        if (definition is null || !RemoteServerInventoryPackage.Matches(definition))
        {
            throw new ApplicationConflictException(
                "The reviewed Windows Remote Server Inventory package is unavailable.");
        }

        var now = await coordinationClock.GetUtcNowAsync(cancellationToken);
        var enabled = await serverRepository.ListEnabledAsync(command.Environment, cancellationToken);
        var ready = enabled
            .Where(candidate => candidate.OpenJobId is null || candidate.UnclaimedSinceUtc < now - AbandonedAfter)
            .ToArray();
        if (ready.Length == 0)
        {
            throw new ApplicationValidationException(
                enabled.Count == 0
                    ? "There are no enabled servers to collect from."
                    : "Every selected server is already being collected.");
        }

        var runId = command.RunId ?? Guid.NewGuid();
        foreach (var (server, abandonedJobId, _) in ready)
        {
            // shortcut: one job at a time takes about 17 seconds for 800 servers, load them together if that becomes common.
            if (abandonedJobId is not null)
            {
                await CancelAbandonedAsync(abandonedJobId, requester, now, cancellationToken);
            }

            var job = Job.CreateDraft(
                JobId.New(),
                definition.Id,
                RemoteServerInventoryPackage.VersionId,
                ExecutionPhase.DryRun,
                requester,
                now);
            job.AddTarget(new TargetName(server.Name.Value), requester, now);
            job.Submit(definition, requester, now);
            job.MarkValidated(requester, now);
            job.QueueDryRun(requester, now);
            await jobRepository.AddAsync(job, cancellationToken);
            await collectionRepository.AddAsync(runId, server.Id, job.Id, cancellationToken);
        }

        var skipped = enabled.Count - ready.Length;
        await auditWriter.WriteAsync(
            new AuditEvent(
                // The key of the audit table keeps one run from being saved twice, even after its jobs have finished.
                new AuditEventId(runId),
                "ServerCollectionRequested",
                "ServerCollectionRun",
                runId.ToString("D"),
                requester,
                now,
                "A read-only inventory collection from listed servers was requested.",
                new Dictionary<string, string>
                {
                    ["Environment"] = command.Environment ?? "All",
                    ["Requested"] = ready.Length.ToString(CultureInfo.InvariantCulture),
                    ["Skipped"] = skipped.ToString(CultureInfo.InvariantCulture),
                }),
            cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return new RequestServerCollectionResult(runId, ready.Length, skipped);
    }

    private async Task CancelAbandonedAsync(
        JobId jobId,
        UserIdentity requester,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var job = await AddJobTargetHandler.GetJobAsync(jobRepository, jobId, cancellationToken);
        try
        {
            job.Cancel(requester, now);
        }
        catch (DomainException exception)
        {
            throw new ApplicationConflictException("A Worker has just taken the earlier collection job.", exception);
        }

        await jobRepository.UpdateAsync(job, cancellationToken);
        await auditWriter.WriteAsync(
            CreateDraftJobHandler.Audit(
                "ServerCollectionAbandoned",
                job,
                requester,
                now,
                "No Worker took the collection job within 24 hours, so a new request replaced it."),
            cancellationToken);
    }
}

public sealed class CompleteServerCollectionHandler(
    IJobRepository jobRepository,
    IServerCollectionRepository collectionRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock)
{
    public async Task HandleAsync(
        CompleteServerCollectionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Inventory);
        var job = await AddJobTargetHandler.GetJobAsync(jobRepository, command.JobId, cancellationToken);
        ServerCollectionRules.RequireCollectionJob(job);
        if (job.Status == JobStatus.Completed &&
            job.AcceptedDryRunEvidence?.LeaseId == command.Credentials.LeaseId &&
            job.AcceptedDryRunEvidence.FencingToken == command.Credentials.FencingToken)
        {
            // An earlier attempt was saved, but its confirmation was lost.
            return;
        }

        var now = await coordinationClock.GetUtcNowAsync(cancellationToken);
        try
        {
            job.CompleteDryRun(command.Credentials, command.ActingUser, now);
            job.CompleteReadOnlyAfterDryRun(command.ActingUser, now);
        }
        catch (DomainException exception)
        {
            throw new ApplicationConflictException(
                "The server collection lease is stale, expired, or invalid.",
                exception);
        }

        await collectionRepository.RecordInventoryAsync(job.Id, command.Inventory, now, cancellationToken);
        await QueueHandlerSupport.CommitTerminalJobAuditAsync(
            jobRepository,
            auditWriter,
            unitOfWork,
            job,
            command.Credentials,
            "ServerInventoryPersisted",
            command.ActingUser,
            now,
            "A validated server inventory was saved and its job completed.",
            null,
            cancellationToken);
    }
}

/// <summary>Ends one server's job with the reason shown to the operator. Other servers in the run are not affected.</summary>
public sealed class FailServerCollectionHandler(
    IJobRepository jobRepository,
    IServerCollectionRepository collectionRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock)
{
    public async Task HandleAsync(FailServerCollectionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var job = await AddJobTargetHandler.GetJobAsync(jobRepository, command.JobId, cancellationToken);
        ServerCollectionRules.RequireCollectionJob(job);
        var now = await coordinationClock.GetUtcNowAsync(cancellationToken);
        job.TerminateDryRun(command.Credentials, command.Outcome, command.ActingUser, now);
        await collectionRepository.RecordFailureAsync(job.Id, command.Failure, cancellationToken);
        await QueueHandlerSupport.CommitTerminalJobAuditAsync(
            jobRepository,
            auditWriter,
            unitOfWork,
            job,
            command.Credentials,
            "ServerCollectionFailed",
            command.ActingUser,
            now,
            "The inventory of one server could not be collected.",
            new Dictionary<string, string>
            {
                ["Outcome"] = command.Outcome.ToString(),
                ["Failure"] = command.Failure.ToString(),
            },
            cancellationToken);
    }
}

internal static class ServerCollectionRules
{
    public static void RequireCollectionJob(Job job)
    {
        if (job.ScriptDefinitionId != RemoteServerInventoryPackage.DefinitionId ||
            job.ScriptVersionId != RemoteServerInventoryPackage.VersionId)
        {
            throw new ApplicationConflictException("The job is not a server collection job.");
        }
    }
}
