using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Contracts.Jobs;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Contracts.Workers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Infrastructure.Persistence.Entities;

namespace WindowsScriptRunner.Infrastructure.Persistence.Repositories;

public sealed class SqlPortalOverviewReader(
    WindowsScriptRunnerDbContext dbContext,
    ILogger<SqlPortalOverviewReader> logger) : IPortalOverviewReader
{
    internal static readonly string[] FinishedStatuses =
    [
        nameof(JobStatus.Completed),
        nameof(JobStatus.CompletedWithWarnings),
        nameof(JobStatus.Failed),
        nameof(JobStatus.Rejected),
        nameof(JobStatus.Cancelled),
        nameof(JobStatus.TimedOut),
        nameof(JobStatus.Blocked),
        nameof(JobStatus.NotRun),
    ];

    public async Task<IReadOnlyList<JobSummaryResponse>> ListJobsAsync(
        UserIdentity? requester,
        JobStatus? status,
        int skip,
        int maximumCount,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ValidateMaximumCount(maximumCount);
        var jobs = JobsFor(requester);
        if (status is not null)
        {
            var statusName = status.Value.ToString();
            jobs = jobs.Where(item => item.Status == statusName);
        }

        return await SqlExceptionTranslator.ExecuteAsync(
            () => jobs
                .OrderByDescending(item => item.CreatedUtc)
                .ThenBy(item => item.Id)
                .Skip(skip)
                .Take(maximumCount)
                .Select(item => new JobSummaryResponse(
                    item.Id,
                    item.ScriptDefinitionId,
                    item.ScriptVersionId,
                    dbContext.ScriptDefinitions
                        .Where(script => script.Id == item.ScriptDefinitionId)
                        .Select(script => script.DisplayName)
                        .First(),
                    item.RequestedPhase,
                    item.Status,
                    item.RequestedBy,
                    item.CreatedUtc,
                    item.UpdatedUtc,
                    item.SubmittedUtc,
                    item.Description))
                .ToListAsync(cancellationToken),
            logger);
    }

    public async Task<IReadOnlyDictionary<JobStatus, int>> CountJobsAsync(
        UserIdentity? requester,
        DateTimeOffset finishedSinceUtc,
        CancellationToken cancellationToken)
    {
        var counts = await SqlExceptionTranslator.ExecuteAsync(
            () => JobsFor(requester)
                .Where(item => !FinishedStatuses.Contains(item.Status) || item.UpdatedUtc >= finishedSinceUtc)
                .GroupBy(item => item.Status)
                .Select(group => new { Status = group.Key, Count = group.Count() })
                .ToListAsync(cancellationToken),
            logger);
        return counts.ToDictionary(item => Enum.Parse<JobStatus>(item.Status), item => item.Count);
    }

    public async Task<IReadOnlyList<WorkerSummaryResponse>> ListWorkersAsync(
        int maximumCount,
        CancellationToken cancellationToken)
    {
        ValidateMaximumCount(maximumCount);
        var workers = await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.WorkerNodes
                .AsNoTracking()
                .OrderBy(item => item.Name)
                .ThenBy(item => item.Id)
                .Take(maximumCount)
                .Include(item => item.Capabilities)
                .ToListAsync(cancellationToken),
            logger);
        return workers
            .Select(item => new WorkerSummaryResponse(
                item.Id,
                item.Name,
                item.IsEnabled,
                item.RegisteredUtc,
                item.LastHeartbeatUtc,
                item.Capabilities.ToDictionary(capability => capability.Name, capability => capability.Value)))
            .ToArray();
    }

    public async Task<IReadOnlyList<ServerSummaryResponse>> ListServersAsync(
        string? search,
        int skip,
        int maximumCount,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ValidateMaximumCount(maximumCount);
        var servers = dbContext.Servers.AsNoTracking();
        if (!string.IsNullOrEmpty(search))
        {
            servers = servers.Where(item =>
                item.Name.Contains(search) ||
                item.Environment.Contains(search) ||
                item.Owner.Contains(search));
        }

        return await SqlExceptionTranslator.ExecuteAsync(
            () => servers
                .OrderBy(item => item.Name)
                .Skip(skip)
                .Take(maximumCount)
                .Select(item => new ServerSummaryResponse(
                    item.Id,
                    item.Name,
                    item.Environment,
                    item.Owner,
                    item.IsEnabled,
                    item.UpdatedUtc))
                .ToListAsync(cancellationToken),
            logger);
    }

    public async Task<IReadOnlyList<string>> ListEnabledServerEnvironmentsAsync(
        CancellationToken cancellationToken) =>
        await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.Servers
                .Where(item => item.IsEnabled)
                .Select(item => item.Environment)
                .Distinct()
                .OrderBy(environment => environment)
                .ToListAsync(cancellationToken),
            logger);

    public async Task<IReadOnlyList<ServerCollectionRunResponse>> ListCollectionRunsAsync(
        UserIdentity? requester,
        Guid? runId,
        int maximumCount,
        CancellationToken cancellationToken)
    {
        ValidateMaximumCount(maximumCount);
        // Every job in a run has the same requester and creation time.
        return await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.ServerCollections
                .Where(item => runId == null || item.RunId == runId)
                .Join(
                    JobsFor(requester),
                    item => item.JobId,
                    job => job.Id,
                    (item, job) => new { item.RunId, item.CollectedUtc, job.RequestedBy, job.CreatedUtc, job.Status })
                .GroupBy(item => new { item.RunId, item.RequestedBy, item.CreatedUtc })
                .OrderByDescending(run => run.Key.CreatedUtc)
                .ThenBy(run => run.Key.RunId)
                .Take(maximumCount)
                .Select(run => new ServerCollectionRunResponse(
                    run.Key.RunId,
                    run.Key.RequestedBy,
                    run.Key.CreatedUtc,
                    run.Count(),
                    run.Count(item => FinishedStatuses.Contains(item.Status)),
                    run.Count(item => item.CollectedUtc != null)))
                .ToListAsync(cancellationToken),
            logger);
    }

    public async Task<IReadOnlyList<ServerCollectionResponse>> ListCollectionsAsync(
        UserIdentity? requester,
        Guid runId,
        int skip,
        int maximumCount,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ValidateMaximumCount(maximumCount);
        return await SqlExceptionTranslator.ExecuteAsync(
            () => CollectionsFor(requester)
                .Where(item => item.RunId == runId)
                .OrderBy(item => item.Server.Name)
                .Skip(skip)
                .Take(maximumCount)
                .Select(item => new ServerCollectionResponse(
                    item.JobId,
                    item.Server.Name,
                    item.Job.Status,
                    item.Failure,
                    item.CollectedUtc,
                    item.OsName,
                    item.OsEdition,
                    item.Build,
                    item.Revision,
                    item.LastUpdateDate,
                    item.LastStartUtc,
                    item.RestartPending))
                .ToListAsync(cancellationToken),
            logger);
    }

    public async Task<IReadOnlyList<ServerPatchStateResponse>> ListPatchStatesAsync(
        CancellationToken cancellationToken) =>
        await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.Servers
                .Where(server => server.IsEnabled)
                // A join, because EF reads FirstOrDefault once per column and could then mix two collections.
                .SelectMany(
                    server => dbContext.ServerCollections
                        .Where(item => item.ServerId == server.Id && item.CollectedUtc != null)
                        .OrderByDescending(item => item.CollectedUtc)
                        .Take(1)
                        .DefaultIfEmpty(),
                    (server, last) => new { Server = server, Last = last })
                .OrderBy(item => item.Server.Name)
                .Select(item => new ServerPatchStateResponse(
                    item.Server.Name,
                    item.Server.Environment,
                    item.Server.Owner,
                    item.Last!.CollectedUtc,
                    item.Last.OsName,
                    item.Last.Build,
                    item.Last.Revision,
                    item.Last.RestartPending))
                .ToListAsync(cancellationToken),
            logger);

    private IQueryable<ServerCollectionEntity> CollectionsFor(UserIdentity? requester)
    {
        var collections = dbContext.ServerCollections.AsNoTracking();
        return requester is null
            ? collections
            : collections.Where(item => item.Job.RequestedBy == requester.Value);
    }

    private IQueryable<JobEntity> JobsFor(UserIdentity? requester)
    {
        var jobs = dbContext.Jobs.AsNoTracking();
        return requester is null ? jobs : jobs.Where(item => item.RequestedBy == requester.Value);
    }

    private static void ValidateMaximumCount(int maximumCount)
    {
        if (maximumCount is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCount));
        }
    }
}
