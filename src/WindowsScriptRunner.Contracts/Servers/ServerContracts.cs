namespace WindowsScriptRunner.Contracts.Servers;

public sealed record ServerSummaryResponse(
    Guid Id,
    string Name,
    string Environment,
    string Owner,
    bool IsEnabled,
    DateTimeOffset UpdatedUtc);

public sealed record ServerCollectionRunResponse(
    Guid RunId,
    string RequestedBy,
    DateTimeOffset RequestedUtc,
    int Servers,
    int Finished,
    int Succeeded);

/// <summary>An enabled server with its last successful collection. The inventory values are null if it has none.</summary>
public sealed record ServerPatchStateResponse(
    string ServerName,
    string Environment,
    string Owner,
    DateTimeOffset? CollectedUtc,
    string? OsName,
    int? Build,
    int? Revision,
    bool? RestartPending);

/// <summary>One server in a run. The inventory values are null until the server has answered.</summary>
public sealed record ServerCollectionResponse(
    Guid JobId,
    string ServerName,
    string JobStatus,
    string? Failure,
    DateTimeOffset? CollectedUtc,
    string? OsName,
    string? OsEdition,
    int? Build,
    int? Revision,
    DateOnly? LastUpdateDate,
    DateTimeOffset? LastStartUtc,
    bool? RestartPending);
