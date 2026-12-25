using System.Globalization;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Application.Servers;

public sealed record AddPatchBaselineCommand(int Build, int Revision, DateOnly ReleaseDate);

/// <summary><c>ExpectedUpdatedUtc</c> is the version the user edited; a newer one is a conflict.</summary>
public sealed record UpdatePatchBaselineCommand(
    int Build,
    DateTimeOffset ExpectedUpdatedUtc,
    int Revision,
    DateOnly ReleaseDate);

public sealed class AddPatchBaselineHandler(
    IPatchBaselineRepository baselineRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock,
    ICurrentUser currentUser)
{
    public async Task HandleAsync(AddPatchBaselineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = currentUser.User;
        var baseline = new PatchBaseline(
            command.Build,
            command.Revision,
            command.ReleaseDate,
            await coordinationClock.GetUtcNowAsync(cancellationToken));
        await baselineRepository.AddAsync(baseline, cancellationToken);
        await auditWriter.WriteAsync(PatchBaselineAudit.Added(baseline, actor), cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
    }
}

public sealed class UpdatePatchBaselineHandler(
    IPatchBaselineRepository baselineRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock,
    ICurrentUser currentUser)
{
    public async Task HandleAsync(UpdatePatchBaselineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = currentUser.User;
        var baseline = await baselineRepository.GetByBuildAsync(command.Build, cancellationToken)
            ?? throw new EntityNotFoundException(
                nameof(PatchBaseline),
                command.Build.ToString(CultureInfo.InvariantCulture));
        if (baseline.UpdatedUtc != command.ExpectedUpdatedUtc)
        {
            throw new ApplicationConflictException("The baseline changed after it was opened for editing.");
        }

        var before = PatchBaselineAudit.Describe(baseline);
        if (!baseline.Update(
            command.Revision,
            command.ReleaseDate,
            await coordinationClock.GetUtcNowAsync(cancellationToken)))
        {
            return;
        }

        await baselineRepository.UpdateAsync(baseline, cancellationToken);
        await auditWriter.WriteAsync(PatchBaselineAudit.Updated(baseline, before, actor), cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
    }
}

/// <summary>
/// Sets the baseline of every Windows build in Microsoft's update feed. Baselines of other builds stay as they are.
/// </summary>
public sealed class ApplyUpdateFeedHandler(
    IPatchBaselineRepository baselineRepository,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IWorkerCoordinationClock coordinationClock)
{
    private static readonly UserIdentity Actor = new("system:patch-baseline-feed");

    /// <summary>Returns how many baselines were added or changed.</summary>
    public async Task<int> HandleAsync(IReadOnlyList<byte[]> months, CancellationToken cancellationToken)
    {
        var updates = MicrosoftUpdateFeedParser.FindLatest(months);
        var now = await coordinationClock.GetUtcNowAsync(cancellationToken);
        var changed = 0;
        foreach (var update in updates)
        {
            var baseline = await baselineRepository.GetByBuildAsync(update.Build, cancellationToken);
            if (baseline is null)
            {
                baseline = new PatchBaseline(update.Build, update.Revision, update.ReleaseDate, now);
                await baselineRepository.AddAsync(baseline, cancellationToken);
                await auditWriter.WriteAsync(PatchBaselineAudit.Added(baseline, Actor), cancellationToken);
            }
            else
            {
                var before = PatchBaselineAudit.Describe(baseline);
                if (!baseline.Update(update.Revision, update.ReleaseDate, now))
                {
                    continue;
                }

                await baselineRepository.UpdateAsync(baseline, cancellationToken);
                await auditWriter.WriteAsync(PatchBaselineAudit.Updated(baseline, before, Actor), cancellationToken);
            }

            changed++;
        }

        if (changed > 0)
        {
            await unitOfWork.CommitAsync(cancellationToken);
        }

        return changed;
    }
}

internal static class PatchBaselineAudit
{
    public static AuditEvent Added(PatchBaseline baseline, UserIdentity actor) =>
        Create("PatchBaselineAdded", baseline, actor, "A patch baseline was added.", Describe(baseline));

    public static AuditEvent Updated(PatchBaseline baseline, Dictionary<string, string> before, UserIdentity actor) =>
        Create(
            "PatchBaselineUpdated",
            baseline,
            actor,
            "A patch baseline was changed.",
            ServerAudit.WithPrevious(Describe(baseline), before));

    public static Dictionary<string, string> Describe(PatchBaseline baseline) => new()
    {
        ["Build"] = baseline.Build.ToString(CultureInfo.InvariantCulture),
        ["Revision"] = baseline.Revision.ToString(CultureInfo.InvariantCulture),
        ["ReleaseDate"] = baseline.ReleaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    private static AuditEvent Create(
        string eventType,
        PatchBaseline baseline,
        UserIdentity actor,
        string summary,
        Dictionary<string, string> properties) =>
        new(
            AuditEventId.New(),
            eventType,
            nameof(PatchBaseline),
            baseline.Build.ToString(CultureInfo.InvariantCulture),
            actor,
            baseline.UpdatedUtc,
            summary,
            properties);
}
