using WindowsScriptRunner.Domain.Identifiers;

namespace WindowsScriptRunner.Application.Servers;

public sealed record AddServerCommand(string Name, string Environment, string Owner, bool IsEnabled);

/// <summary><c>ExpectedUpdatedUtc</c> is the version the user edited; a newer one is a conflict.</summary>
public sealed record UpdateServerCommand(
    ManagedServerId ServerId,
    DateTimeOffset ExpectedUpdatedUtc,
    string Environment,
    string Owner,
    bool IsEnabled);

public sealed record ImportServersCommand(TextReader Csv);

/// <summary>Nothing is saved when <c>Errors</c> is not empty.</summary>
public sealed record ImportServersResult(
    int Added,
    int Updated,
    int Unchanged,
    IReadOnlyList<string> Errors);
