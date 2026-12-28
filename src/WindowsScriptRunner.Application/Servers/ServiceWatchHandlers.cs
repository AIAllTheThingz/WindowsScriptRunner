using System.Globalization;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.Application.Servers;

/// <summary><c>ExpectedUpdatedUtc</c> is the rule the user saw, or null when there was none.</summary>
public sealed record SaveServiceWatchCommand(
    ManagedServerId WatchedServerId,
    ManagedServerId SecondServerId,
    DateTimeOffset? ExpectedUpdatedUtc);

public sealed class SaveServiceWatchHandler(
    IServiceWatchRepository watchRepository,
    IManagedServerRepository serverRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock,
    ICurrentUser currentUser)
{
    public async Task HandleAsync(SaveServiceWatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = currentUser.User;
        var existing = await watchRepository.GetAsync(cancellationToken);
        if (existing?.UpdatedUtc != command.ExpectedUpdatedUtc)
        {
            throw new ApplicationConflictException("The rule changed after it was opened for editing.");
        }

        var properties = await DescribeAsync(command.WatchedServerId, command.SecondServerId, cancellationToken);
        if (existing is not null)
        {
            if (existing.WatchedServerId == command.WatchedServerId &&
                existing.SecondServerId == command.SecondServerId)
            {
                return;
            }

            properties = ServerAudit.WithPrevious(
                properties,
                await DescribeAsync(existing.WatchedServerId, existing.SecondServerId, cancellationToken));
        }

        // A new rule instead of a changed one, so that nothing the old rule saw counts for the new one.
        var watch = new ServiceWatch(
            command.WatchedServerId,
            command.SecondServerId,
            actor,
            await coordinationClock.GetUtcNowAsync(cancellationToken));
        await (existing is null
            ? watchRepository.AddAsync(watch, cancellationToken)
            : watchRepository.UpdateAsync(watch, cancellationToken));
        await auditWriter.WriteAsync(
            new AuditEvent(
                AuditEventId.New(),
                "ServiceWatchSaved",
                nameof(ServiceWatch),
                ServiceWatch.ServiceName,
                actor,
                watch.UpdatedUtc,
                "The service watch rule was saved.",
                properties),
            cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
    }

    private async Task<Dictionary<string, string>> DescribeAsync(
        ManagedServerId watchedServerId,
        ManagedServerId secondServerId,
        CancellationToken cancellationToken) =>
        new()
        {
            ["WatchedServer"] = await GetNameAsync(watchedServerId, cancellationToken),
            ["SecondServer"] = await GetNameAsync(secondServerId, cancellationToken),
        };

    private async Task<string> GetNameAsync(ManagedServerId id, CancellationToken cancellationToken) =>
        (await serverRepository.GetByIdAsync(id, cancellationToken))?.Name.Value
            ?? throw new EntityNotFoundException(nameof(ManagedServer), id.ToString());
}

/// <summary>Asks the watched server once and records the answer. It cannot start or change anything.</summary>
public sealed class CheckServiceWatchHandler(
    IServiceWatchRepository watchRepository,
    IManagedServerRepository serverRepository,
    IWatchedServiceReader serviceReader,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock)
{
    // Every Worker checks once a minute. After a certain answer the others need not ask the server again. A check
    // without one does not count, because a Worker that never gets an answer could hold up one that does.
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(50);
    private static readonly UserIdentity Actor = new("system:service-watch");

    /// <summary>Returns null when there is no rule, or when a certain answer came a moment ago.</summary>
    /// <exception cref="ApplicationConflictException">
    /// The rule was saved or checked by another Worker in the meantime, so this answer was thrown away.
    /// </exception>
    public async Task<ServiceWatchResult?> HandleAsync(CancellationToken cancellationToken)
    {
        // The row is not read again after the server was asked. The commit accepts the answer only if the row is
        // still the one that was read here.
        var watch = await watchRepository.GetAsync(cancellationToken);
        if (watch is null)
        {
            return null;
        }

        var now = await coordinationClock.GetUtcNowAsync(cancellationToken);
        if (watch.LastAnsweredUtc is { } lastAnsweredUtc && (now - lastAnsweredUtc).Duration() < MinimumInterval)
        {
            return null;
        }

        var server = await serverRepository.GetByIdAsync(watch.WatchedServerId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ManagedServer), watch.WatchedServerId.ToString());
        var reading = server.IsEnabled
            ? await serviceReader.ReadAsync(server.Name, cancellationToken)
            : new WatchedServiceReading(ServiceWatchResult.Blocked);
        var decision = watch.RecordCheck(now, reading.Result, reading.ProcessCreatedUtc);
        await watchRepository.UpdateAsync(watch, cancellationToken);
        if (decision is not null)
        {
            await auditWriter.WriteAsync(
                new AuditEvent(
                    AuditEventId.New(),
                    "WatchedServiceStarted",
                    nameof(ServiceWatch),
                    ServiceWatch.ServiceName,
                    Actor,
                    now,
                    "A new start of the watched service was seen. Nothing was started.",
                    new Dictionary<string, string>
                    {
                        ["WatchedServer"] = server.Name.Value,
                        ["ProcessCreatedUtc"] =
                            reading.ProcessCreatedUtc!.Value.ToString("O", CultureInfo.InvariantCulture),
                        ["Decision"] = decision.Value.ToString(),
                    }),
                cancellationToken);
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return reading.Result;
    }
}
