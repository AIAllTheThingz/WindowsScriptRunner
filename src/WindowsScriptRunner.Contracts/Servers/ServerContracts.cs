namespace WindowsScriptRunner.Contracts.Servers;

public sealed record ServerSummaryResponse(
    Guid Id,
    string Name,
    string Environment,
    string Owner,
    bool IsEnabled,
    DateTimeOffset UpdatedUtc);
