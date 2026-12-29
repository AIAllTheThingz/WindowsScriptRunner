using WindowsScriptRunner.Application.Queue;
using WindowsScriptRunner.Contracts.Jobs;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Contracts.Workers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Credentials;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Domain.Reports;
using WindowsScriptRunner.Domain.Scripts;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Domain.Workers;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Application.Abstractions;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public interface IWorkerCoordinationClock
{
    Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken);
}

public interface ICurrentUser
{
    UserIdentity User { get; }
}

public interface IJobRepository
{
    Task<Job?> GetByIdAsync(JobId id, CancellationToken cancellationToken);
    Task<IReadOnlyList<Job>> ListAwaitingApprovalAsync(
        int maximumCount,
        CancellationToken cancellationToken);
    Task<bool> ExistsAsync(JobId id, CancellationToken cancellationToken);
    Task AddAsync(Job job, CancellationToken cancellationToken);
    Task UpdateAsync(Job job, CancellationToken cancellationToken);
    Task UpdateLeaseAsync(Job job, CancellationToken cancellationToken);
    Task<bool> TryRefreshLeaseAsync(
        JobId jobId,
        JobLeaseCredentials credentials,
        CancellationToken cancellationToken);
}

public interface IJobAuthorizationResourceReader
{
    Task<IReadOnlyList<JobAuthorizationResourceResponse>> ListAsync(
        IReadOnlyCollection<JobId> jobIds,
        CancellationToken cancellationToken);
}

/// <summary>Bounded, read-only lists for the portal. A null requester means every requester's jobs.</summary>
public interface IPortalOverviewReader
{
    Task<IReadOnlyList<JobSummaryResponse>> ListJobsAsync(
        UserIdentity? requester,
        JobStatus? status,
        int skip,
        int maximumCount,
        CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<JobStatus, int>> CountJobsAsync(
        UserIdentity? requester,
        DateTimeOffset finishedSinceUtc,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<WorkerSummaryResponse>> ListWorkersAsync(
        int maximumCount,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<ServerSummaryResponse>> ListServersAsync(
        string? search,
        int skip,
        int maximumCount,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> ListEnabledServerEnvironmentsAsync(CancellationToken cancellationToken);
    /// <summary>Newest first. A null run identifier means every run.</summary>
    Task<IReadOnlyList<ServerCollectionRunResponse>> ListCollectionRunsAsync(
        UserIdentity? requester,
        Guid? runId,
        int maximumCount,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<ServerCollectionResponse>> ListCollectionsAsync(
        UserIdentity? requester,
        Guid runId,
        int skip,
        int maximumCount,
        CancellationToken cancellationToken);
    /// <summary>Every enabled server by name, because the totals and the download of the patch report need them all.</summary>
    Task<IReadOnlyList<ServerPatchStateResponse>> ListPatchStatesAsync(CancellationToken cancellationToken);
}

public interface IScriptDefinitionRepository
{
    Task<ScriptDefinition?> GetByIdAsync(
        ScriptDefinitionId id,
        CancellationToken cancellationToken);
    Task AddAsync(ScriptDefinition definition, CancellationToken cancellationToken);
    Task UpdateAsync(ScriptDefinition definition, CancellationToken cancellationToken);
}

public interface IWorkerNodeRepository
{
    Task<WorkerNode?> GetByIdAsync(WorkerNodeId id, CancellationToken cancellationToken);
    Task AddAsync(WorkerNode workerNode, CancellationToken cancellationToken);
    Task UpdateAsync(WorkerNode workerNode, CancellationToken cancellationToken);
}

/// <summary>
/// An enabled server with its unfinished collection job, if any. <c>UnclaimedSinceUtc</c> is set while no Worker has
/// taken that job.
/// </summary>
public sealed record EnabledServer(
    ManagedServer Server,
    JobId? OpenJobId = null,
    DateTimeOffset? UnclaimedSinceUtc = null);

public interface IManagedServerRepository
{
    Task<ManagedServer?> GetByIdAsync(ManagedServerId id, CancellationToken cancellationToken);
    Task<IReadOnlyList<ManagedServer>> ListByNameAsync(
        IReadOnlyCollection<ServerName> names,
        CancellationToken cancellationToken);
    /// <summary>A null environment means all.</summary>
    Task<IReadOnlyList<EnabledServer>> ListEnabledAsync(
        string? environment,
        CancellationToken cancellationToken);
    Task AddAsync(ManagedServer server, CancellationToken cancellationToken);
    Task UpdateAsync(ManagedServer server, CancellationToken cancellationToken);
}

public interface IPatchBaselineRepository
{
    Task<PatchBaseline?> GetByBuildAsync(int build, CancellationToken cancellationToken);
    Task<IReadOnlyList<PatchBaseline>> ListAsync(CancellationToken cancellationToken);
    Task AddAsync(PatchBaseline baseline, CancellationToken cancellationToken);
    Task UpdateAsync(PatchBaseline baseline, CancellationToken cancellationToken);
}

/// <summary>There is one service watch rule, or none.</summary>
public interface IServiceWatchRepository
{
    Task<ServiceWatch?> GetAsync(CancellationToken cancellationToken);
    Task AddAsync(ServiceWatch watch, CancellationToken cancellationToken);

    /// <summary>Replaces the rule. The commit is a conflict if the row changed since <c>GetAsync</c>.</summary>
    Task UpdateAsync(ServiceWatch watch, CancellationToken cancellationToken);
}

/// <summary>Only a running service has a creation time.</summary>
public sealed record WatchedServiceReading(ServiceWatchResult Result, DateTimeOffset? ProcessCreatedUtc = null);

/// <summary>Asks one server about the watched service. Only the Worker has an implementation.</summary>
public interface IWatchedServiceReader
{
    Task<WatchedServiceReading> ReadAsync(ServerName server, CancellationToken cancellationToken);
}

public interface IServerCollectionRepository
{
    /// <summary>
    /// Links a new job to its run and makes it the server's current collection. The server must be loaded in this
    /// scope, so that two requests at the same moment cannot both collect from it.
    /// </summary>
    Task AddAsync(Guid runId, ManagedServerId serverId, JobId jobId, CancellationToken cancellationToken);
    Task RecordInventoryAsync(
        JobId jobId,
        ValidatedServerInventory inventory,
        DateTimeOffset collectedUtc,
        CancellationToken cancellationToken);
    Task RecordFailureAsync(
        JobId jobId,
        ServerCollectionFailure failure,
        CancellationToken cancellationToken);
    /// <summary>
    /// Deletes the oldest collections, with their jobs, that finished before the given time, and returns how many. The
    /// latest successful collection and the latest attempt of each server always stay.
    /// </summary>
    Task<int> DeleteFinishedBeforeAsync(
        DateTimeOffset finishedBeforeUtc,
        int maximumCount,
        CancellationToken cancellationToken);
}

public interface ICredentialReferenceRepository
{
    Task<CredentialReference?> GetByIdAsync(
        CredentialReferenceId id,
        CancellationToken cancellationToken);
    Task AddAsync(CredentialReference credentialReference, CancellationToken cancellationToken);
    Task UpdateAsync(CredentialReference credentialReference, CancellationToken cancellationToken);
}

public interface IJobReportRepository
{
    Task<JobReport?> GetByIdAsync(
        JobReportId id,
        CancellationToken cancellationToken);
    Task<JobReport?> GetByJobIdAsync(
        JobId jobId,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<JobReport>> ListLocalHostInventoryAsync(
        int maximumCount,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<JobReport>> ListLocalHostInventoryForRequesterAsync(
        UserIdentity requester,
        int maximumCount,
        CancellationToken cancellationToken);
    Task AddAsync(JobReport report, CancellationToken cancellationToken);
}

public interface IAuditWriter
{
    Task WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken);
}

public interface IUnitOfWork
{
    Task CommitAsync(CancellationToken cancellationToken);
}

public interface IJobFingerprintService
{
    Task<string> CreateFingerprintAsync(Job job, CancellationToken cancellationToken);

    bool IsExpectedFingerprintCurrent(string? expectedFingerprint, string currentFingerprint);
}

public interface IJobQueueCandidateSource
{
    Task<IReadOnlyList<JobQueueCandidate>> FindCandidatesAsync(
        IReadOnlySet<JobWorkRoute> supportedRoutes,
        WorkerNodeId workerNodeId,
        int maximumCount,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

public interface IExpiredJobLeaseCandidateSource
{
    Task<IReadOnlyList<ExpiredJobLeaseCandidate>> FindExpiredAsync(
        int maximumCount,
        CancellationToken cancellationToken);
}

public interface IFencingTokenSource
{
    Task<long> GetNextAsync(CancellationToken cancellationToken);
}
