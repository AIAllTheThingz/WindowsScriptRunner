using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Infrastructure.Persistence.Entities;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Infrastructure.Persistence.Repositories;

public sealed class SqlServerCollectionRepository(
    WindowsScriptRunnerDbContext dbContext,
    ILogger<SqlServerCollectionRepository> logger) : IServerCollectionRepository
{
    public async Task AddAsync(
        Guid runId,
        ManagedServerId serverId,
        JobId jobId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serverId);
        ArgumentNullException.ThrowIfNull(jobId);
        // Changing the server row makes a second request at the same moment fail on the row version.
        var server = await dbContext.Servers.FindAsync([serverId.Value], cancellationToken) ??
            throw new EntityNotFoundException("Server", serverId.ToString());
        server.LastCollectionJobId = jobId.Value;
        dbContext.ServerCollections.Add(new ServerCollectionEntity
        {
            JobId = jobId.Value,
            RunId = runId,
            ServerId = serverId.Value,
        });
    }

    public async Task RecordInventoryAsync(
        JobId jobId,
        ValidatedServerInventory inventory,
        DateTimeOffset collectedUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var entity = await LoadAsync(jobId, cancellationToken);
        entity.CollectedUtc = collectedUtc.ToUniversalTime();
        entity.OsName = inventory.OsName;
        entity.OsEdition = inventory.OsEdition;
        entity.Build = inventory.Build;
        entity.Revision = inventory.Revision;
        entity.LastUpdateDate = inventory.LastUpdateDate;
        entity.LastStartUtc = inventory.LastStartUtc;
        entity.RestartPending = inventory.RestartPending;
    }

    public async Task RecordFailureAsync(
        JobId jobId,
        ServerCollectionFailure failure,
        CancellationToken cancellationToken) =>
        (await LoadAsync(jobId, cancellationToken)).Failure = failure.ToString();

    public async Task<int> DeleteFinishedBeforeAsync(
        DateTimeOffset finishedBeforeUtc,
        int maximumCount,
        CancellationToken cancellationToken)
    {
        var expired = await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.ServerCollections
                .Include(item => item.Job)
                .Where(item =>
                    SqlPortalOverviewReader.FinishedStatuses.Contains(item.Job.Status) &&
                    item.Job.UpdatedUtc < finishedBeforeUtc)
                .Where(item => !dbContext.Servers.Any(server => server.LastCollectionJobId == item.JobId))
                // The patch report reads the newest successful collection, however old it is.
                .Where(item => item.CollectedUtc == null || dbContext.ServerCollections.Any(newer =>
                    newer.ServerId == item.ServerId && newer.CollectedUtc > item.CollectedUtc))
                .OrderBy(item => item.Job.UpdatedUtc)
                .Take(maximumCount)
                .ToListAsync(cancellationToken),
            logger);
        // SQL Server removes the targets, attempts and leases together with each job.
        dbContext.ServerCollections.RemoveRange(expired);
        dbContext.Jobs.RemoveRange(expired.Select(item => item.Job));
        return expired.Count;
    }

    private async Task<ServerCollectionEntity> LoadAsync(JobId jobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        return await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.ServerCollections.SingleOrDefaultAsync(
                item => item.JobId == jobId.Value,
                cancellationToken),
            logger) ??
            throw new ApplicationConflictException("The job does not belong to a server collection run.");
    }
}
