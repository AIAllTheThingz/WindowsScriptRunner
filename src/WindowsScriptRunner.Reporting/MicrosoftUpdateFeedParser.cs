using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WindowsScriptRunner.Reporting;

/// <summary>A security update of one Windows Server build, and the day it was released.</summary>
public sealed record WindowsServerUpdate(int Build, int Revision, DateOnly ReleaseDate);

/// <summary>
/// Reads Microsoft's security update feed, which has one JSON document for each month. Only the few fields used here
/// are checked, because the rest of a document is large and changes often.
/// </summary>
public static partial class MicrosoftUpdateFeedParser
{
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>Returns the newest security update of each Windows Server build in these months.</summary>
    public static IReadOnlyList<WindowsServerUpdate> FindLatest(IEnumerable<byte[]> months)
    {
        ArgumentNullException.ThrowIfNull(months);
        var latest = months
            .SelectMany(ReadUpdates)
            .GroupBy(update => update.Build)
            .Select(build => build
                .GroupBy(update => update.Revision)
                .MaxBy(revision => revision.Key)!
                // One update fixes many vulnerabilities, and a few are published on another day than the update.
                .CountBy(update => update)
                .MaxBy(update => update.Value)
                .Key)
            .ToArray();
        return latest.Length > 0
            ? latest
            : throw new InvalidDataException("The update feed lists no security update for Windows Server.");
    }

    private static IEnumerable<WindowsServerUpdate> ReadUpdates(byte[] month)
    {
        var feed = JsonSerializer.Deserialize<Feed>(month, Options)
            ?? throw new InvalidDataException("The update feed is empty.");
        var servers = feed.ProductTree.FullProductName
            .Where(product => product.Value.StartsWith("Windows Server ", StringComparison.Ordinal))
            .Select(product => product.ProductID)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var vulnerability in feed.Vulnerability)
        {
            foreach (var remediation in vulnerability.Remediations)
            {
                // Hotpatches have lower revisions than the full update of the same day, so they are left out.
                if (remediation.SubType == "Security Update" &&
                    remediation.ProductID?.Any(servers.Contains) == true &&
                    WindowsVersion().Match(remediation.FixedBuild ?? string.Empty) is { Success: true } version)
                {
                    yield return new WindowsServerUpdate(
                        int.Parse(version.Groups[1].ValueSpan, CultureInfo.InvariantCulture),
                        int.Parse(version.Groups[2].ValueSpan, CultureInfo.InvariantCulture),
                        DateOnly.FromDateTime(vulnerability.RevisionHistory.Min(revision => revision.Date)));
                }
            }
        }
    }

    // Versions before Windows Server 2016 start with 6 and have no cumulative revision to compare.
    [GeneratedRegex(@"\A10\.0\.([0-9]{1,6})\.([0-9]{1,6})\z", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsVersion();

    private sealed record Feed(ProductTree ProductTree, Vulnerability[] Vulnerability);

    private sealed record ProductTree(Product[] FullProductName);

    private sealed record Product(string ProductID, string Value);

    private sealed record Vulnerability(Remediation[] Remediations, Revision[] RevisionHistory);

    private sealed record Remediation(string? SubType = null, string? FixedBuild = null, string[]? ProductID = null);

    private sealed record Revision(DateTime Date);
}
