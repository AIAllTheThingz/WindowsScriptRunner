using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Infrastructure.Persistence.Entities;
using WindowsScriptRunner.Infrastructure.Persistence.Mapping;

namespace WindowsScriptRunner.Infrastructure.Persistence.Repositories;

public sealed class SqlServiceWatchRepository(
    WindowsScriptRunnerDbContext dbContext,
    ILogger<SqlServiceWatchRepository> logger) : IServiceWatchRepository
{
    public async Task<ServiceWatch?> GetAsync(CancellationToken cancellationToken)
    {
        var entity = await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.ServiceWatch.SingleOrDefaultAsync(cancellationToken),
            logger);
        return entity is null ? null : PersistenceMapper.ToDomain(entity);
    }

    public Task AddAsync(ServiceWatch watch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(watch);
        cancellationToken.ThrowIfCancellationRequested();
        var entity = new ServiceWatchEntity { Id = ServiceWatchEntity.OnlyId };
        PersistenceMapper.Synchronize(watch, entity);
        dbContext.ServiceWatch.Add(entity);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(ServiceWatch watch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(watch);
        cancellationToken.ThrowIfCancellationRequested();
        // The entity keeps the row version of its first read, so a row that changed since then is a conflict.
        var entity = dbContext.ServiceWatch.Local.FindEntry(ServiceWatchEntity.OnlyId)?.Entity
            ?? throw new ApplicationConflictException(
                "The rule must be loaded in the current persistence scope before it can be updated.");
        PersistenceMapper.Synchronize(watch, entity);
        return Task.CompletedTask;
    }
}
