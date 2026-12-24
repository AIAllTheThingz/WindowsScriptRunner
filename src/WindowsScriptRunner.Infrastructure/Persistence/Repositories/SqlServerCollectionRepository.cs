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
