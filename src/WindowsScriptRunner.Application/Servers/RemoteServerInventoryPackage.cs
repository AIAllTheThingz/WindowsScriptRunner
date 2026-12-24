using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Scripts;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.Application.Servers;

/// <summary>The one reviewed version of the package that collects inventory from a server in the server list.</summary>
public static class RemoteServerInventoryPackage
{
    public const string PackageId = "windows.remote-server-inventory";
    public const string PackageVersion = "1.0.0";
    public const string RelativeScriptPath =
        "windows.remote-server-inventory/1.0.0/Collect-RemoteServerInventory.ps1";
    public const string Sha256 = "2960698bfba9535e896d91239c94a3872469640c93b8e4ef0212cbaef1686b6f";
    public const string RegistrationActor = "system:remote-inventory-package-registration";

    private const string DisplayName = "Windows Remote Server Inventory";
    private const string Description =
        "Collects a bounded, read-only inventory from one server in the server list. The job target is that server.";
    private const string MinimumPowerShellVersion = "7.4.0";
    private const int DefaultTimeoutMinutes = 1;

    public static ScriptDefinitionId DefinitionId { get; } =
        new(Guid.Parse("2f0c7a7e-6d0b-4a0b-9d7f-0f5b9c2f4a61"));

    public static ScriptVersionId VersionId { get; } =
        new(Guid.Parse("c1a4d9b8-3f52-4e63-8a27-7be0d1c95f34"));

    public static ScriptDefinition CreateDefinition(DateTimeOffset createdUtc)
    {
        var actor = new UserIdentity(RegistrationActor);
        var definition = ScriptDefinition.Create(
            DefinitionId,
            new ScriptName(PackageId),
            DisplayName,
            Description,
            RiskLevel.ReadOnly,
            actor,
            createdUtc);
        var version = new ScriptVersion(
            VersionId,
            ScriptVersionNumber.Parse(PackageVersion),
            RelativeScriptPath,
            Sha256,
            null,
            MinimumPowerShellVersion,
            DefaultTimeoutMinutes,
            [ExecutionPhase.DryRun],
            [ReportFormat.Json],
            createdUtc,
            actor);
        version.Publish();
        definition.AddVersion(version, createdUtc);
        return definition;
    }

    /// <summary>Returns false when any stored value differs from the reviewed package, or the package is disabled.</summary>
    public static bool Matches(ScriptDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Id == DefinitionId &&
            definition.IsEnabled &&
            definition.Name.Value == PackageId &&
            definition.DisplayName == DisplayName &&
            definition.Description == Description &&
            definition.RiskLevel == RiskLevel.ReadOnly &&
            definition.CreatedBy.Value == RegistrationActor &&
            definition.Versions.Count == 1 &&
            definition.Versions.Single() is var version &&
            version.Id == VersionId &&
            version.IsPublished &&
            version.Version == ScriptVersionNumber.Parse(PackageVersion) &&
            version.RelativeScriptPath == RelativeScriptPath &&
            version.Sha256 == Sha256 &&
            version.GitCommitSha is null &&
            version.MinimumPowerShellVersion == MinimumPowerShellVersion &&
            version.DefaultTimeoutMinutes == DefaultTimeoutMinutes &&
            version.CreatedBy.Value == RegistrationActor &&
            version.ParameterDefinitions.Count == 0 &&
            version.SupportedPhases.SequenceEqual([ExecutionPhase.DryRun]) &&
            version.SupportedReportFormats.SequenceEqual([ReportFormat.Json]);
    }
}
