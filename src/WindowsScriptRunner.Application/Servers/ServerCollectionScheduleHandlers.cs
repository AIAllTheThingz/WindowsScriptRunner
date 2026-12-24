using System.Globalization;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Identifiers;

namespace WindowsScriptRunner.Application.Servers;

/// <summary>Starts the run of the current night, once for each night, however many Workers ask for it.</summary>
public sealed class RequestNightlyServerCollectionHandler(
    RequestServerCollectionHandler requestHandler,
    IPortalOverviewReader overviewReader,
    IWorkerCoordinationClock coordinationClock)
{
    /// <summary>How late a run may still start, for example after a Worker was down. Later than this, the night is skipped.</summary>
    public static readonly TimeSpan LatestStart = TimeSpan.FromHours(4);

    /// <summary>Returns null when no run is due, or when this night already has one.</summary>
    public async Task<RequestServerCollectionResult?> HandleAsync(
        TimeOnly start,
        TimeZoneInfo timeZone,
        CancellationToken cancellationToken)
    {
        var now = await coordinationClock.GetUtcNowAsync(cancellationToken);
        if (FindDueNight(start, timeZone, now) is not { } night)
        {
            return null;
        }

        var runId = RunIdFor(night);
        var existing = await overviewReader.ListCollectionRunsAsync(null, runId, 1, cancellationToken);
        return existing.Count > 0
            ? null
            : await requestHandler.HandleAsync(new RequestServerCollectionCommand(null, runId), cancellationToken);
    }

    /// <summary>The local date on which the latest start time passed, or null when that was too long ago.</summary>
    public static DateOnly? FindDueNight(TimeOnly start, TimeZoneInfo timeZone, DateTimeOffset now)
    {
        var night = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, timeZone).DateTime);
        if (StartOf(night) > now)
        {
            night = night.AddDays(-1);
        }

        return now - StartOf(night) <= LatestStart ? night : null;

        // GetUtcOffset answers with standard time for a local time that the clock change skips or repeats, so every
        // night has exactly one start: a skipped 02:00 becomes 03:00, and a repeated 01:30 means the second one.
        DateTimeOffset StartOf(DateOnly date)
        {
            var local = date.ToDateTime(start);
            return new DateTimeOffset(local, timeZone.GetUtcOffset(local));
        }
    }

    /// <summary>The same identifier on every Worker, which starts with the date: 20261224-0000-4000-8000-000000000000.</summary>
    public static Guid RunIdFor(DateOnly night) =>
        Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"{night:yyyyMMdd}-0000-4000-8000-000000000000"));
}

/// <summary>Deletes one small batch of old collections with their jobs. It never deletes audit events.</summary>
public sealed class DeleteOldServerCollectionsHandler(
    IServerCollectionRepository collectionRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock,
    ICurrentUser currentUser)
{
    public const int BatchSize = 200;

    /// <summary>Returns how many collections were deleted.</summary>
    public async Task<int> HandleAsync(int retentionDays, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retentionDays);
        var now = await coordinationClock.GetUtcNowAsync(cancellationToken);
        // Whole days, so that the results of one night expire together and not minute by minute.
        var finishedBeforeUtc = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-retentionDays);
        var deleted = await collectionRepository.DeleteFinishedBeforeAsync(
            finishedBeforeUtc,
            BatchSize,
            cancellationToken);
        if (deleted == 0)
        {
            return 0;
        }

        var id = AuditEventId.New();
        await auditWriter.WriteAsync(
            new AuditEvent(
                id,
                "ServerCollectionsDeleted",
                "ServerCollectionRetention",
                id.ToString(),
                currentUser.User,
                now,
                "Old server collections were deleted with their jobs.",
                new Dictionary<string, string>
                {
                    ["Deleted"] = deleted.ToString(CultureInfo.InvariantCulture),
                    ["FinishedBeforeUtc"] = finishedBeforeUtc.ToString("O", CultureInfo.InvariantCulture),
                    ["RetentionDays"] = retentionDays.ToString(CultureInfo.InvariantCulture),
                }),
            cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return deleted;
    }
}
