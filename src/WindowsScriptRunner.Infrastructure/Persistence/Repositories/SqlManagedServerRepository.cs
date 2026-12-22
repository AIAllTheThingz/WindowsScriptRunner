using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Infrastructure.Persistence.Entities;
using WindowsScriptRunner.Infrastructure.Persistence.Mapping;

namespace WindowsScriptRunner.Infrastructure.Persistence.Repositories;

public sealed class SqlManagedServerRepository(
    WindowsScriptRunnerDbContext dbContext,
    ILogger<SqlManagedServerRepository> logger) : IManagedServerRepository
{
    private readonly Dictionary<Guid, ServerEntity> _loaded = [];

    public async Task<ManagedServer?> GetByIdAsync(ManagedServerId id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        return (await LoadAsync(
            dbContext.Servers.Where(item => item.Id == id.Value),
            cancellationToken)).SingleOrDefault();
    }

    public Task<IReadOnlyList<ManagedServer>> ListByNameAsync(
        IReadOnlyCollection<ServerName> names,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        var values = names.Select(name => name.Value).ToArray();
        // One JSON parameter, because a full import holds more names than SQL Server allows parameters.
        return LoadAsync(
            dbContext.Servers.Where(item => EF.Parameter(values).Contains(item.Name)),
            cancellationToken);
    }

    public Task AddAsync(ManagedServer server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        cancellationToken.ThrowIfCancellationRequested();
        dbContext.Servers.Add(PersistenceMapper.ToEntity(server));
        return Task.CompletedTask;
    }

    public Task UpdateAsync(ManagedServer server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_loaded.TryGetValue(server.Id.Value, out var entity))
        {
            throw new ApplicationConflictException(
                "The server must be loaded in the current persistence scope before it can be updated.");
        }

        PersistenceMapper.Synchronize(server, entity);
        return Task.CompletedTask;
    }

    private async Task<IReadOnlyList<ManagedServer>> LoadAsync(
        IQueryable<ServerEntity> query,
        CancellationToken cancellationToken)
    {
        var entities = await SqlExceptionTranslator.ExecuteAsync(
            () => query.ToListAsync(cancellationToken),
            logger);
        foreach (var entity in entities)
        {
            _loaded[entity.Id] = entity;
        }

        return entities.ConvertAll(PersistenceMapper.ToDomain);
    }
}
