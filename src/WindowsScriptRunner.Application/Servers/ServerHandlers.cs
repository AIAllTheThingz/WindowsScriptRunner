using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.Application.Servers;

public sealed class AddServerHandler(
    IManagedServerRepository serverRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock,
    ICurrentUser currentUser)
{
    public async Task HandleAsync(AddServerCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = currentUser.User;
        var server = new ManagedServer(
            ManagedServerId.New(),
            new ServerName(command.Name),
            command.Environment,
            command.Owner,
            command.IsEnabled,
            await coordinationClock.GetUtcNowAsync(cancellationToken));
        await serverRepository.AddAsync(server, cancellationToken);
        await auditWriter.WriteAsync(ServerAudit.Added(server, actor), cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
    }
}

public sealed class UpdateServerHandler(
    IManagedServerRepository serverRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock,
    ICurrentUser currentUser)
{
    public async Task HandleAsync(UpdateServerCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.ServerId);
        var actor = currentUser.User;
        var server = await serverRepository.GetByIdAsync(command.ServerId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ManagedServer), command.ServerId.ToString());
        if (server.UpdatedUtc != command.ExpectedUpdatedUtc)
        {
            throw new ApplicationConflictException("The server changed after it was opened for editing.");
        }

        var before = ServerAudit.Describe(server);
        if (!server.Update(
            command.Environment,
            command.Owner,
            command.IsEnabled,
            await coordinationClock.GetUtcNowAsync(cancellationToken)))
        {
            return;
        }

        await serverRepository.UpdateAsync(server, cancellationToken);
        await auditWriter.WriteAsync(ServerAudit.Updated(server, before, actor), cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
    }
}

/// <summary>Adds and updates servers from one file, all or nothing. It never removes a server the file omits.</summary>
public sealed class ImportServersHandler(
    IManagedServerRepository serverRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock,
    ICurrentUser currentUser)
{
    public async Task<ImportServersResult> HandleAsync(
        ImportServersCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Csv);
        var actor = currentUser.User;
        var now = await coordinationClock.GetUtcNowAsync(cancellationToken);
        var errors = new List<string>();
        var imported = ServerCsv.Read(command.Csv, now, errors);
        if (errors.Count > 0)
        {
            return new ImportServersResult(0, 0, 0, errors);
        }

        var existing = (await serverRepository.ListByNameAsync(
                imported.Select(server => server.Name).ToArray(),
                cancellationToken))
            .ToDictionary(server => server.Name);
        var added = 0;
        var updated = 0;
        foreach (var row in imported)
        {
            if (!existing.TryGetValue(row.Name, out var server))
            {
                await serverRepository.AddAsync(row, cancellationToken);
                await auditWriter.WriteAsync(ServerAudit.Added(row, actor), cancellationToken);
                added++;
                continue;
            }

            var before = ServerAudit.Describe(server);
            if (server.Update(row.Environment, row.Owner, row.IsEnabled, now))
            {
                await serverRepository.UpdateAsync(server, cancellationToken);
                await auditWriter.WriteAsync(ServerAudit.Updated(server, before, actor), cancellationToken);
                updated++;
            }
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return new ImportServersResult(added, updated, imported.Count - added - updated, []);
    }
}

internal static class ServerAudit
{
    public static AuditEvent Added(ManagedServer server, UserIdentity actor) =>
        Create("ServerAdded", server, actor, "A server was added to the server list.", Describe(server));

    public static AuditEvent Updated(
        ManagedServer server,
        Dictionary<string, string> before,
        UserIdentity actor) =>
        Create(
            "ServerUpdated",
            server,
            actor,
            "A server in the server list was changed.",
            WithPrevious(Describe(server), before));

    /// <summary>Adds the old value of every property that changed.</summary>
    public static Dictionary<string, string> WithPrevious(
        Dictionary<string, string> properties,
        Dictionary<string, string> before)
    {
        foreach (var (key, value) in before)
        {
            if (properties[key] != value)
            {
                properties[$"Previous{key}"] = value;
            }
        }

        return properties;
    }

    public static Dictionary<string, string> Describe(ManagedServer server) => new()
    {
        ["Name"] = server.Name.Value,
        ["Environment"] = server.Environment,
        ["Owner"] = server.Owner,
        ["Enabled"] = server.IsEnabled.ToString(),
    };

    private static AuditEvent Create(
        string eventType,
        ManagedServer server,
        UserIdentity actor,
        string summary,
        Dictionary<string, string> properties) =>
        new(
            AuditEventId.New(),
            eventType,
            nameof(ManagedServer),
            server.Id.ToString(),
            actor,
            server.UpdatedUtc,
            summary,
            properties);
}
