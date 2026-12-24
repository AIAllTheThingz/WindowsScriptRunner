using Microsoft.Extensions.DependencyInjection;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Scripts;

namespace WindowsScriptRunner.Automation;

internal static class ReviewedPackageRegistration
{
    /// <summary>Adds the reviewed package once. Returns false when it is already there and still matches.</summary>
    internal static async Task<bool> RegisterAsync(
        IServiceScopeFactory scopeFactory,
        ScriptDefinitionId definitionId,
        Func<DateTimeOffset, ScriptDefinition> create,
        Action<ScriptDefinition> validate,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RegisterInFreshScopeAsync();
        }
        catch (ApplicationConflictException)
        {
            return await RegisterInFreshScopeAsync();
        }

        async Task<bool> RegisterInFreshScopeAsync()
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var scriptRepository = scope.ServiceProvider
                .GetRequiredService<IScriptDefinitionRepository>();
            var existing = await scriptRepository.GetByIdAsync(definitionId, cancellationToken);
            if (existing is not null)
            {
                validate(existing);
                return false;
            }

            var now = await scope.ServiceProvider
                .GetRequiredService<IWorkerCoordinationClock>()
                .GetUtcNowAsync(cancellationToken);
            var definition = create(now);
            await scriptRepository.AddAsync(definition, cancellationToken);
            await scope.ServiceProvider
                .GetRequiredService<IAuditWriter>()
                .WriteAsync(
                    new AuditEvent(
                        AuditEventId.New(),
                        "AutomationPackageRegistered",
                        nameof(ScriptDefinition),
                        definition.Id.ToString(),
                        definition.CreatedBy,
                        now,
                        "The reviewed production automation package was registered.",
                        new Dictionary<string, string>
                        {
                            ["PackageId"] = definition.Name.Value,
                            ["PackageVersion"] = definition.Versions.Single().Version.ToString(),
                            ["RiskLevel"] = definition.RiskLevel.ToString(),
                        }),
                    cancellationToken);
            await scope.ServiceProvider
                .GetRequiredService<IUnitOfWork>()
                .CommitAsync(cancellationToken);
            return true;
        }
    }
}
