using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Infrastructure.Persistence.Mapping;

namespace WindowsScriptRunner.Infrastructure.Persistence.Repositories;

public sealed class SqlPatchBaselineRepository(
    WindowsScriptRunnerDbContext dbContext,
    ILogger<SqlPatchBaselineRepository> logger) : IPatchBaselineRepository
{
    public async Task<PatchBaseline?> GetByBuildAsync(int build, CancellationToken cancellationToken)
    {
        var entity = await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.PatchBaselines.SingleOrDefaultAsync(item => item.Build == build, cancellationToken),
            logger);
        return entity is null ? null : PersistenceMapper.ToDomain(entity);
    }

    public async Task<IReadOnlyList<PatchBaseline>> ListAsync(CancellationToken cancellationToken) =>
        (await SqlExceptionTranslator.ExecuteAsync(
            () => dbContext.PatchBaselines.AsNoTracking().OrderBy(item => item.Build).ToListAsync(cancellationToken),
            logger))
        .ConvertAll(PersistenceMapper.ToDomain);

    public Task AddAsync(PatchBaseline baseline, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        cancellationToken.ThrowIfCancellationRequested();
        dbContext.PatchBaselines.Add(PersistenceMapper.ToEntity(baseline));
        return Task.CompletedTask;
    }

    public Task UpdateAsync(PatchBaseline baseline, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        cancellationToken.ThrowIfCancellationRequested();
        var entity = dbContext.PatchBaselines.Local.FindEntry(baseline.Build)?.Entity
            ?? throw new ApplicationConflictException(
                "The baseline must be loaded in the current persistence scope before it can be updated.");
        PersistenceMapper.Synchronize(baseline, entity);
        return Task.CompletedTask;
    }
}
