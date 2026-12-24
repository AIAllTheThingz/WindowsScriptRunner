using System.Data;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Contracts.Jobs;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Infrastructure.Persistence.Entities;
using WindowsScriptRunner.Infrastructure.Persistence.Mapping;

namespace WindowsScriptRunner.Infrastructure.Persistence.Repositories;

public sealed class SqlJobRepository(
    WindowsScriptRunnerDbContext dbContext,
    ILogger<SqlJobRepository> logger) : IJobRepository, IJobAuthorizationResourceReader
{
    public async Task<Job?> GetByIdAsync(JobId id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        var stopwatch = Stopwatch.StartNew();
        var entity = FindTracked(id.Value);
        if (entity is null)
        {
            var executionStrategy = dbContext.Database.CreateExecutionStrategy();
            entity = await SqlExceptionTranslator.ExecuteAsync(
                () => executionStrategy.ExecuteAsync(
                    async strategyCancellationToken =>
                    {
                        await using var transaction = await dbContext.Database.BeginTransactionAsync(
                            IsolationLevel.Serializable,
                            strategyCancellationToken);
                        var result = await dbContext.Jobs
                            .Include(item => item.Targets)
                            .Include(item => item.Parameters)
                            .Include(item => item.Executions)
                            .Include(item => item.Approvals)
                            .Include(item => item.Lease)
                            .AsNoTrackingWithIdentityResolution()
                            .AsSplitQuery()
                            .SingleOrDefaultAsync(
                                item => item.Id == id.Value,
                                strategyCancellationToken);
                        await transaction.CommitAsync(strategyCancellationToken);
                        return result;
                    },
                    cancellationToken),
                logger);
            if (entity is not null)
            {
                dbContext.Attach(entity);
            }
        }

        logger.LogDebug(
            "Repository operation {Operation} for {EntityType} {EntityId} completed in {DurationMs} ms with {Outcome}",
            nameof(GetByIdAsync),
            nameof(Job),
            id,
            stopwatch.ElapsedMilliseconds,
            entity is null ? "NotFound" : "Found");
        return entity is null ? null : PersistenceMapper.ToDomain(entity);
    }

    public async Task<bool> ExistsAsync(JobId id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        var stopwatch = Stopwatch.StartNew();
        var exists = await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.Jobs
                .AsNoTracking()
                .AnyAsync(item => item.Id == id.Value, cancellationToken),
            logger);
        logger.LogDebug(
            "Repository operation {Operation} for {EntityType} {EntityId} completed in {DurationMs} ms with {Outcome}",
            nameof(ExistsAsync),
            nameof(Job),
            id,
            stopwatch.ElapsedMilliseconds,
            exists ? "Found" : "NotFound");
        return exists;
    }

    public async Task<IReadOnlyList<Job>> ListAwaitingApprovalAsync(
        int maximumCount,
        CancellationToken cancellationToken)
    {
        if (maximumCount is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCount));
        }

        var stopwatch = Stopwatch.StartNew();
        var executionStrategy = dbContext.Database.CreateExecutionStrategy();
        var entities = await SqlExceptionTranslator.ExecuteAsync(
            () => executionStrategy.ExecuteAsync(
                async strategyCancellationToken =>
                {
                    await using var transaction = await dbContext.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable,
                        strategyCancellationToken);
                    var result = await dbContext.Jobs
                        .Where(item => item.Status == nameof(JobStatus.AwaitingApproval))
                        .OrderBy(item => item.UpdatedUtc)
                        .ThenBy(item => item.Id)
                        .Take(maximumCount)
                        .Include(item => item.Targets)
                        .Include(item => item.Parameters)
                        .Include(item => item.Executions)
                        .Include(item => item.Approvals)
                        .Include(item => item.Lease)
                        .AsNoTrackingWithIdentityResolution()
                        .AsSplitQuery()
                        .ToListAsync(strategyCancellationToken);
                    await transaction.CommitAsync(strategyCancellationToken);
                    return result;
                },
                cancellationToken),
            logger);
        logger.LogDebug(
            "Repository operation {Operation} completed in {DurationMs} ms with {ResultCount} results.",
            nameof(ListAwaitingApprovalAsync),
            stopwatch.ElapsedMilliseconds,
            entities.Count);
        return entities.Select(PersistenceMapper.ToDomain).ToArray();
    }

    public async Task<IReadOnlyList<JobAuthorizationResourceResponse>> ListAsync(
        IReadOnlyCollection<JobId> jobIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobIds);
        var ids = jobIds.Select(id =>
        {
            ArgumentNullException.ThrowIfNull(id);
            return id.Value;
        }).Distinct().ToArray();
        if (ids.Length > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(jobIds));
        }

        if (ids.Length == 0)
        {
            return [];
        }

        return await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.Jobs
                .AsNoTracking()
                .Where(item => ids.Contains(item.Id))
                .Select(item => new JobAuthorizationResourceResponse(
                    item.Id,
                    item.Status,
                    item.RequestedBy))
                .ToListAsync(cancellationToken),
            logger);
    }

    public Task AddAsync(Job job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        try
        {
            // EF checks the key itself; scanning every tracked entity per job makes large collection runs quadratic.
            dbContext.Jobs.Add(PersistenceMapper.ToEntity(job));
        }
        catch (InvalidOperationException exception)
        {
            throw new ApplicationConflictException(
                "A job with the same identifier is already tracked in this persistence scope.",
                exception);
        }

        logger.LogDebug(
            "Repository operation {Operation} for {EntityType} {EntityId} completed in {DurationMs} ms with {Outcome}",
            nameof(AddAsync),
            nameof(Job),
            job.Id,
            stopwatch.ElapsedMilliseconds,
            "Staged");
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Job job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var entity = FindTracked(job.Id.Value) ??
            throw new ApplicationConflictException(
                "The job must be loaded in the current persistence scope before it can be updated.");
        PersistenceMapper.Synchronize(job, entity);
        dbContext.Entry(entity).Property(item => item.UpdatedUtc).IsModified = true;
        logger.LogDebug(
            "Repository operation {Operation} for {EntityType} {EntityId} completed in {DurationMs} ms with {Outcome}",
            nameof(UpdateAsync),
            nameof(Job),
            job.Id,
            stopwatch.ElapsedMilliseconds,
            "Staged");
        return Task.CompletedTask;
    }

    public Task UpdateLeaseAsync(Job job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var entity = FindTracked(job.Id.Value) ??
            throw new ApplicationConflictException(
                "The job must be loaded in the current persistence scope before its lease can be updated.");
        if (job.Lease is null || entity.Lease is null)
        {
            throw new ApplicationConflictException(
                "The job must have an active tracked lease before it can be updated.");
        }

        PersistenceMapper.SynchronizeLease(job, entity);
        logger.LogDebug(
            "Repository operation {Operation} for {EntityType} {EntityId} completed in {DurationMs} ms with {Outcome}",
            nameof(UpdateLeaseAsync),
            nameof(JobLease),
            job.Id,
            stopwatch.ElapsedMilliseconds,
            "Staged");
        return Task.CompletedTask;
    }

    public async Task<bool> TryRefreshLeaseAsync(
        JobId jobId,
        JobLeaseCredentials credentials,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();
        dbContext.ChangeTracker.DetectChanges();
        var jobEntry = dbContext.ChangeTracker
            .Entries<JobEntity>()
            .SingleOrDefault(entry => entry.Entity.Id == jobId.Value);
        var leaseEntry = dbContext.ChangeTracker
            .Entries<JobLeaseEntity>()
            .SingleOrDefault(entry =>
                entry.Entity.JobId == jobId.Value &&
                entry.Entity.LeaseId == credentials.LeaseId.Value &&
                entry.Entity.WorkerNodeId == credentials.WorkerNodeId.Value &&
                entry.Entity.FencingToken == credentials.FencingToken &&
                entry.State == EntityState.Deleted);
        if (jobEntry is null || leaseEntry is null)
        {
            return false;
        }

        var current = await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.JobLeases
                .AsNoTracking()
                .Where(entity =>
                    entity.JobId == jobId.Value &&
                    entity.LeaseId == credentials.LeaseId.Value &&
                    entity.WorkerNodeId == credentials.WorkerNodeId.Value &&
                    entity.FencingToken == credentials.FencingToken)
                .Select(entity => new LeaseRetrySnapshot(
                    entity.Job.RowVersion,
                    entity.RowVersion))
                .SingleOrDefaultAsync(cancellationToken),
            logger);
        var originalJobRowVersion = jobEntry.OriginalValues
            .GetValue<byte[]>(nameof(JobEntity.RowVersion));
        if (current is null ||
            !current.JobRowVersion.AsSpan().SequenceEqual(originalJobRowVersion))
        {
            return false;
        }

        leaseEntry.Property(entity => entity.RowVersion).OriginalValue =
            current.LeaseRowVersion;
        leaseEntry.Property(entity => entity.RowVersion).CurrentValue =
            current.LeaseRowVersion;
        logger.LogDebug(
            "Refreshed the current lease concurrency token for terminal retry on job {JobId}.",
            jobId);
        return true;
    }

    private JobEntity? FindTracked(Guid id) =>
        dbContext.ChangeTracker
            .Entries<JobEntity>()
            .Select(entry => entry.Entity)
            .SingleOrDefault(entity => entity.Id == id);

    private sealed record LeaseRetrySnapshot(
        byte[] JobRowVersion,
        byte[] LeaseRowVersion);
}
