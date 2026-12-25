using System.Text;
using System.Text.Json;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.UnitTests;

public sealed class PatchReportTests
{
    private const int Build = 20348;
    private static readonly DateTimeOffset Now = new(2026, 7, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Released = new(2026, 7, 14);
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    private readonly FakeBaselineRepository _baselines = new();
    private readonly FakeAuditWriter _audits = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FixedContext _context = new();

    [Theory]
    [InlineData(Build, 5701, PatchResult.Current, null)]
    [InlineData(Build, 5700, PatchResult.Current, null)]
    [InlineData(Build, 5699, PatchResult.Behind, 10)]
    [InlineData(Build + 1, 5700, PatchResult.UnknownBuild, null)]
    public void ARecentAnswerIsComparedWithTheBaselineOfItsBuild(
        int build,
        int revision,
        PatchResult expected,
        int? daysBehind)
    {
        var item = Compare(Now, build, revision);

        Assert.Equal((expected, daysBehind), (item.Result, item.DaysBehind));
    }

    [Fact]
    public void AnAnswerCountsForExactlySevenDays()
    {
        Assert.Equal(PatchResult.Current, Compare(Now - Week, Build, 5700).Result);
        Assert.Equal(PatchResult.NoRecentData, Compare(Now - Week - TimeSpan.FromTicks(1), Build, 5700).Result);
        Assert.Equal(PatchResult.NoRecentData, Compare(Now - Week - Week, Build, 1).Result);
        Assert.Equal(PatchResult.NoRecentData, Compare(Now - Week - Week, Build + 1, 1).Result);
        Assert.Equal(PatchResult.NoRecentData, Compare(null, null, null).Result);
    }

    [Fact]
    public void DaysBehindCountFromTheReleaseDay()
    {
        var releaseDay = new DateTimeOffset(2026, 7, 14, 23, 59, 59, TimeSpan.Zero);

        Assert.Equal(0, Compare(releaseDay, Build, 1, releaseDay).DaysBehind);
        Assert.Equal(1, Compare(releaseDay, Build, 1, releaseDay.AddSeconds(1)).DaysBehind);

        // 19:00 in Central Time is already the next day in UTC, and a baseline may have that date.
        var evening = new DateTimeOffset(2026, 7, 14, 19, 0, 0, TimeSpan.FromHours(-5));
        Assert.Equal(0, Compare(evening, Build, 1, evening).DaysBehind);
        Assert.Equal(0, Compare(evening, Build, 1, evening.AddDays(-1)).DaysBehind);
    }

    [Theory]
    [InlineData("Central Standard Time", "2026-01-24T12:00:00Z", "Central Time", "2026-01-24 06:00:00")]
    [InlineData("Central Standard Time", "2026-07-24T02:00:00Z", "Central Time", "2026-07-23 21:00:00")]
    [InlineData("UTC", "2026-07-24T02:00:00Z", "UTC", "2026-07-24 02:00:00")]
    public void TheDownloadShowsLocalTimeAndNamesTheZone(string zone, string collected, string name, string expected)
    {
        var collectedUtc = DateTimeOffset.Parse(collected, System.Globalization.CultureInfo.InvariantCulture);

        var csv = PatchReport.ToCsv(
            [Compare(collectedUtc, Build, 5700, collectedUtc)],
            TimeZoneInfo.FindSystemTimeZoneById(zone));

        Assert.Contains($",\"Collected ({name})\"\r\n", csv, StringComparison.Ordinal);
        Assert.EndsWith($",\"{expected}\"\r\n", csv, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Web team", "Web team")]
    [InlineData("Data, reporting", "Data, reporting")]
    [InlineData("The \"A\" team", "The \"\"A\"\" team")]
    [InlineData("ops@contoso.com + 24-7", "ops@contoso.com + 24-7")]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(1)", "'@SUM(1)")]
    [InlineData("＝1+1", "'＝1+1")]
    [InlineData("\u00A0=1+1", "'\u00A0=1+1")]
    [InlineData("\"=1+1", "'\"\"=1+1")]
    [InlineData("team;=1+1", "team;'=1+1")]
    [InlineData("team;\"=1+1", "team;'\"\"=1+1")]
    public void TextCannotStartAFormulaInASpreadsheet(string owner, string expected)
    {
        var item = Compare(Now, Build, 5700);

        var csv = PatchReport.ToCsv(
            [item with { Server = item.Server with { Owner = owner, OsName = owner } }],
            TimeZoneInfo.Utc);

        Assert.Equal(
            "\"Server\",\"Environment\",\"Owner\",\"Result\",\"Days behind\",\"Restart pending\",\"Windows\"," +
            "\"Build\",\"Revision\",\"Baseline revision\",\"Baseline released\",\"Collected (UTC)\"\r\n" +
            $"\"web01.contoso.com\",\"Production\",\"{expected}\",\"Current\",\"\",\"Yes\",\"{expected}\"," +
            "\"20348\",\"5700\",\"5700\",\"2026-07-14\",\"2026-07-24 12:00:00\"\r\n",
            csv);
    }

    [Fact]
    public void AServerWithoutAnswersHasEmptyCells() =>
        Assert.EndsWith(
            "\"web01.contoso.com\",\"Production\",\"Web team\",\"No recent data\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\"\r\n",
            PatchReport.ToCsv([Compare(null, null, null)], TimeZoneInfo.Utc),
            StringComparison.Ordinal);

    [Theory]
    [InlineData(0, 1, "2026-07-14", "Build must be")]
    [InlineData(1_000_000, 1, "2026-07-14", "Build must be")]
    [InlineData(Build, -1, "2026-07-14", "Revision must be")]
    [InlineData(Build, 1_000_000, "2026-07-14", "Revision must be")]
    [InlineData(Build, 1, "1999-12-31", "Release date must be")]
    [InlineData(Build, 1, "2026-07-25", "Release date must be")]
    public async Task ABaselineOutsideTheAllowedRangeIsNotSaved(int build, int revision, string released, string expected)
    {
        var exception = await Assert.ThrowsAsync<DomainValidationException>(
            () => AddAsync(build, revision, DateOnly.Parse(released, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.StartsWith(expected, exception.Message, StringComparison.Ordinal);
        Assert.Empty(_baselines.Items);
        Assert.Empty(_audits.Events);
        Assert.Equal(0, _unitOfWork.CommitCount);
    }

    [Fact]
    public async Task EveryBaselineChangeIsAuditedWithTheOldValues()
    {
        Assert.Equal(RemoteServerInventoryReportParser.MaximumBuildNumber, PatchBaseline.MaximumNumber);
        await AddAsync(Build, 5700, Released);
        var opened = Assert.Single(_baselines.Items).UpdatedUtc;

        await UpdateAsync(opened, 5700, Released);
        Assert.Equal(1, _unitOfWork.CommitCount);
        _context.Now = Now.AddDays(1);
        await UpdateAsync(opened, 5800, Released);
        await Assert.ThrowsAsync<ApplicationConflictException>(() => UpdateAsync(opened, 5900, Released));
        await Assert.ThrowsAsync<EntityNotFoundException>(() => UpdateAsync(opened, 1, Released, Build + 1));

        Assert.Equal(2, _unitOfWork.CommitCount);
        Assert.Equal(["PatchBaselineAdded", "PatchBaselineUpdated"], _audits.Events.Select(audit => audit.EventType));
        Assert.All(_audits.Events, audit => Assert.Equal(("20348", _context.User), (audit.EntityId, audit.Actor)));
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["Build"] = "20348",
                ["Revision"] = "5800",
                ["ReleaseDate"] = "2026-07-14",
                ["PreviousRevision"] = "5700",
            },
            _audits.Events[1].Properties.ToDictionary());
    }

    [Fact]
    public void TheFeedGivesTheNewestSecurityUpdateOfEachWindowsServerBuild()
    {
        var june = FeedMonth(
            ("Windows Server 2022", "Security Update", "10.0.20348.5600", "2026-06-09"),
            // Published in June, but fixed by the update of July.
            ("Windows Server 2022", "Security Update", "10.0.20348.5700", "2026-06-25"),
            ("Windows Server 2019", "Security Update", "10.0.17763.8000", "2026-06-09"));
        var july = FeedMonth(
            ("Windows Server 2022", "Security Update", "10.0.20348.5700", "2026-07-14"),
            ("Windows Server 2022 (Server Core installation)", "Security Update", "10.0.20348.5700", "2026-07-14"),
            ("Windows Server 2022", "Security Update", "10.0.20348.5600", "2026-07-14"),
            ("Windows Server 2022", "Servicing Stack Update", "10.0.20348.5900", "2026-07-14"),
            ("Windows Server 2022", "Security Update", "", "2026-07-14"),
            ("Windows Server 2022", null, null, "2026-07-14"),
            ("Windows Server 2025", "Security Update", "10.0.26100.34029", "2026-07-14"),
            ("Windows Server 2025", "Security Hotpatch Update", "10.0.26100.35000", "2026-07-14"),
            ("Windows 11 Version 24H2 for x64-based Systems", "Security Update", "10.0.26100.99999", "2026-07-14"),
            ("Windows Server 2012 R2", "Monthly Rollup", "6.3.9600.23470", "2026-07-14"),
            ("Windows Server 2012 R2", "Security Update", "6.3.9600.23470", "2026-07-14"));

        Assert.Equal(
            [
                new WindowsServerUpdate(17763, 8000, new DateOnly(2026, 6, 9)),
                new WindowsServerUpdate(20348, 5700, Released),
                new WindowsServerUpdate(26100, 34029, Released),
            ],
            MicrosoftUpdateFeedParser.FindLatest([june, july]).OrderBy(update => update.Build));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("<html></html>")]
    [InlineData("""{"ProductTree":{"FullProductName":[]},"Vulnerability":null}""")]
    [InlineData("""{"ProductTree":{"FullProductName":[]},"Vulnerability":[]}""")]
    [InlineData("""{"ProductTree":{"FullProductName":[]},"Vulnerability":[],"Vulnerability":[]}""")]
    public async Task AnUnusableFeedChangesNothing(string document)
    {
        await Assert.ThrowsAnyAsync<Exception>(() => ApplyFeedAsync(Encoding.UTF8.GetBytes(document)));

        Assert.Empty(_baselines.Items);
        Assert.Equal(0, _unitOfWork.CommitCount);
    }

    [Fact]
    public async Task TheFeedSetsTheBaselinesOfItsBuildsAndAuditsEachChange()
    {
        await AddAsync(Build, 5600, new DateOnly(2026, 6, 9));
        await AddAsync(Build + 1, 1, Released);
        var month = FeedMonth(
            ("Windows Server 2022", "Security Update", "10.0.20348.5700", "2026-07-14"),
            ("Windows Server 2025", "Security Update", "10.0.26100.34029", "2026-07-14"));

        Assert.Equal(2, await ApplyFeedAsync(month));
        Assert.Equal(0, await ApplyFeedAsync(month));

        Assert.Equal(
            [(Build, 5700), (Build + 1, 1), (26100, 34029)],
            _baselines.Items.Select(baseline => (baseline.Build, baseline.Revision)));
        Assert.Equal(3, _unitOfWork.CommitCount);
        var changes = _audits.Events.Skip(2).ToArray();
        Assert.Equal(["PatchBaselineUpdated", "PatchBaselineAdded"], changes.Select(audit => audit.EventType));
        Assert.All(changes, audit => Assert.Equal("system:patch-baseline-feed", audit.Actor.Value));
        Assert.Equal("5600", changes[0].Properties["PreviousRevision"]);
    }

    private Task<int> ApplyFeedAsync(byte[] month) =>
        new ApplyUpdateFeedHandler(_baselines, _audits, _unitOfWork, _context)
            .HandleAsync([month], CancellationToken.None);

    /// <summary>One vulnerability for each fix, with some of the many fields that are not read.</summary>
    private static byte[] FeedMonth(params (string Product, string? SubType, string? FixedBuild, string Date)[] fixes) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            DocumentTitle = new { Value = "Security Updates" },
            ProductTree = new { FullProductName = fixes.Select((fix, id) => new { ProductID = $"{id}", Value = fix.Product }) },
            Vulnerability = fixes.Select((fix, id) => new
            {
                CVE = $"CVE-2026-{id}",
                Remediations = new object[]
                {
                    new { URL = "https://example.com" },
                    new { fix.SubType, fix.FixedBuild, ProductID = new[] { $"{id}" } },
                },
                // A later correction of the text does not change the release date.
                RevisionHistory = new[] { new { Date = "2026-07-20T08:00:00" }, new { Date = $"{fix.Date}T08:00:00" } },
            }),
        });

    private static PatchReportItem Compare(
        DateTimeOffset? collected,
        int? build,
        int? revision,
        DateTimeOffset? now = null) =>
        PatchReport.Compare(
            new ServerPatchStateResponse(
                "web01.contoso.com",
                "Production",
                "Web team",
                collected,
                collected is null ? null : "Windows Server 2022 Standard",
                build,
                revision,
                collected is null ? null : true),
            new Dictionary<int, PatchBaseline> { [Build] = new(Build, 5700, Released, Now) },
            now ?? Now);

    private Task AddAsync(int build, int revision, DateOnly released) =>
        new AddPatchBaselineHandler(_baselines, _audits, _unitOfWork, _context, _context)
            .HandleAsync(new AddPatchBaselineCommand(build, revision, released), CancellationToken.None);

    private Task UpdateAsync(DateTimeOffset expected, int revision, DateOnly released, int build = Build) =>
        new UpdatePatchBaselineHandler(_baselines, _audits, _unitOfWork, _context, _context)
            .HandleAsync(new UpdatePatchBaselineCommand(build, expected, revision, released), CancellationToken.None);

    private sealed class FixedContext : IWorkerCoordinationClock, ICurrentUser
    {
        public DateTimeOffset Now { get; set; } = PatchReportTests.Now;
        public UserIdentity User { get; } = new("sid:S-1-5-21-1001-1002-1003-1004");

        public Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken) => Task.FromResult(Now);
    }

    private sealed class FakeBaselineRepository : IPatchBaselineRepository
    {
        public List<PatchBaseline> Items { get; } = [];

        public Task<PatchBaseline?> GetByBuildAsync(int build, CancellationToken cancellationToken) =>
            Task.FromResult(Items.SingleOrDefault(baseline => baseline.Build == build));

        public Task<IReadOnlyList<PatchBaseline>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PatchBaseline>>(Items);

        public Task AddAsync(PatchBaseline baseline, CancellationToken cancellationToken)
        {
            Items.Add(baseline);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(PatchBaseline baseline, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
