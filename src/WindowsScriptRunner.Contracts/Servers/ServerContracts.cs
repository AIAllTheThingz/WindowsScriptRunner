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
