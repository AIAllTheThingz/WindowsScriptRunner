using Microsoft.Extensions.DependencyInjection;

namespace WindowsScriptRunner.Automation;

internal sealed class LocalHostInventoryPackageRegistrar(
    IServiceScopeFactory scopeFactory)
{
    internal Task<bool> RegisterAsync(CancellationToken cancellationToken) =>
        ReviewedPackageRegistration.RegisterAsync(
            scopeFactory,
            LocalHostInventoryPackageMetadata.DefinitionId,
            LocalHostInventoryPackageMetadata.CreateDefinition,
            existing => LocalHostInventoryArtifactCatalog.ValidatePackage(
                existing,
                existing.Versions.SingleOrDefault(candidate =>
                    candidate.Id == LocalHostInventoryPackageMetadata.VersionId)
                    ?? throw new AutomationPackageTrustException(
                        "The registered package does not contain the reviewed version.")),
            cancellationToken);
}
