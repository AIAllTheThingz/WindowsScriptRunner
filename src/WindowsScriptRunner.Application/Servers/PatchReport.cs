using System.Globalization;
using System.Text.RegularExpressions;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Time;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Servers;

namespace WindowsScriptRunner.Application.Servers;

/// <summary><c>DaysBehind</c> counts from the release of the baseline and is set only for a server that is behind.</summary>
public sealed record PatchReportItem(
    ServerPatchStateResponse Server,
    PatchResult Result,
    PatchBaseline? Baseline,
    int? DaysBehind);

/// <summary>Compares the last successful collection of every enabled server with the baseline of its build.</summary>
public sealed class GetPatchReportHandler(
    IPortalOverviewReader overviewReader,
    IPatchBaselineRepository baselineRepository,
    IWorkerCoordinationClock coordinationClock)
{
    public async Task<IReadOnlyList<PatchReportItem>> HandleAsync(
        TimeZoneInfo timeZone,
        CancellationToken cancellationToken)
    {
        // Local, so that the days behind change at local midnight.
        var now = TimeZoneInfo.ConvertTime(await coordinationClock.GetUtcNowAsync(cancellationToken), timeZone);
        var baselines = (await baselineRepository.ListAsync(cancellationToken))
            .ToDictionary(baseline => baseline.Build);
        var servers = await overviewReader.ListPatchStatesAsync(cancellationToken);
        return servers.Select(server => PatchReport.Compare(server, baselines, now)).ToArray();
    }
}

public static class PatchReport
{
    private static readonly TimeSpan RecentFor = TimeSpan.FromDays(7);

    // A spreadsheet runs a cell that starts with one of these signs. Some languages split cells at a semicolon,
    // so a sign after a separator counts too.
    private static readonly Regex FormulaStart = new(
        """(?<=^|[,;\t])(?=[\s"]*[=+\-@＝＋－＠])""",
        RegexOptions.CultureInvariant);

    public static PatchReportItem Compare(
        ServerPatchStateResponse server,
        IReadOnlyDictionary<int, PatchBaseline> baselines,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(baselines);
        var baseline = server.Build is { } build ? baselines.GetValueOrDefault(build) : null;
        if (server.CollectedUtc is null || server.CollectedUtc < now - RecentFor)
        {
            return new PatchReportItem(server, PatchResult.NoRecentData, baseline, null);
        }

        if (baseline is null)
        {
            return new PatchReportItem(server, PatchResult.UnknownBuild, null, null);
        }

        return server.Revision >= baseline.Revision
            ? new PatchReportItem(server, PatchResult.Current, baseline, null)
            : new PatchReportItem(
                server,
                PatchResult.Behind,
                baseline,
                // A baseline may be released on today's UTC date, which can still be tomorrow here.
                Math.Max(0, DateOnly.FromDateTime(now.DateTime).DayNumber - baseline.ReleaseDate.DayNumber));
    }

    public static string Describe(PatchResult result) => result switch
    {
        PatchResult.UnknownBuild => "Unknown build",
        PatchResult.NoRecentData => "No recent data",
        _ => result.ToString(),
    };

    public static string ToCsv(IEnumerable<PatchReportItem> items, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(items);
        // Build and revision stay apart, because a spreadsheet reads 20348.5700 as the number 20348.57.
        return string.Concat(items
            .Select(item => new object?[]
            {
                item.Server.ServerName,
                item.Server.Environment,
                item.Server.Owner,
                Describe(item.Result),
                item.DaysBehind,
                item.Server.RestartPending switch { true => "Yes", false => "No", null => null },
                item.Server.OsName,
                item.Server.Build,
                item.Server.Revision,
                item.Baseline?.Revision,
                item.Baseline?.ReleaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                item.Server.CollectedUtc is { } collected ? timeZone.Format(collected) : null,
            })
            .Prepend(
            [
                "Server",
                "Environment",
                "Owner",
                "Result",
                "Days behind",
                "Restart pending",
                "Windows",
                "Build",
                "Revision",
                "Baseline revision",
                "Baseline released",
                $"Collected ({timeZone.Describe()})",
            ])
            .Select(cells => string.Join(',', cells.Select(ToCell)) + "\r\n"));
    }

    private static string ToCell(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        return $"\"{FormulaStart.Replace(text, "'").Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
