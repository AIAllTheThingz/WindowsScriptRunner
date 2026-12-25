using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Infrastructure.Persistence.Entities;
using WindowsScriptRunner.Infrastructure.Persistence.Repositories;

namespace WindowsScriptRunner.SqlServerTests;

public sealed class PatchReportPersistenceTests
{
    private static readonly DateOnly July = new(2026, 7, 14);
    private static readonly DateOnly August = new(2026, 8, 11);

    [Fact]
    public async Task BaselinesAreSavedAuditedAndProtectedFromConcurrentChanges()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        await AddBaselineAsync(database, 20348, 5700, July);
        await AddBaselineAsync(database, 17763, 8000, July);
        await Assert.ThrowsAsync<ApplicationConflictException>(() => AddBaselineAsync(database, 20348, 1, July));

        await using var first = new PersistenceTestScope(database);
        await using var second = new PersistenceTestScope(database);
        var opened = Assert.IsType<PatchBaseline>(await first.Baselines.GetByBuildAsync(20348, CancellationToken.None));
        var overtaken = Assert.IsType<PatchBaseline>(await second.Baselines.GetByBuildAsync(20348, CancellationToken.None));
        Assert.Null(await first.Baselines.GetByBuildAsync(26100, CancellationToken.None));
        await new UpdatePatchBaselineHandler(
            first.Baselines,
            first.Audits,
            first.UnitOfWork,
            first.CoordinationClock,
            new FixedCurrentUser()).HandleAsync(
                new UpdatePatchBaselineCommand(20348, opened.UpdatedUtc, 5800, August),
                CancellationToken.None);
        overtaken.Update(5750, August, overtaken.UpdatedUtc.AddDays(1));
        await second.Baselines.UpdateAsync(overtaken, CancellationToken.None);
        await Assert.ThrowsAsync<ApplicationConflictException>(
            () => second.UnitOfWork.CommitAsync(CancellationToken.None));

        await using var check = new PersistenceTestScope(database);
        Assert.Equal(
            [(17763, 8000, July), (20348, 5800, August)],
            (await check.Baselines.ListAsync(CancellationToken.None))
                .Select(baseline => (baseline.Build, baseline.Revision, baseline.ReleaseDate)));
        Assert.Equal(
            ["PatchBaselineAdded", "PatchBaselineAdded", "PatchBaselineUpdated"],
            await check.Context.AuditEvents.Select(audit => audit.EventType).OrderBy(type => type).ToListAsync());
        await Assert.ThrowsAsync<ApplicationConflictException>(
            () => check.Baselines.UpdateAsync(overtaken, CancellationToken.None));
    }

    [Fact]
    public async Task TheUpdateFeedAddsAndChangesBaselinesInOneCommit()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        await AddBaselineAsync(database, 20348, 5700, July);
        await AddBaselineAsync(database, 17763, 8000, July);
        var month =
            """
            {
              "ProductTree": { "FullProductName": [{ "ProductID": "2", "Value": "Windows Server 2022" }] },
              "Vulnerability": [{
                "Remediations": [
                  { "SubType": "Security Update", "FixedBuild": "10.0.20348.5800", "ProductID": ["2"] },
                  { "SubType": "Security Update", "FixedBuild": "10.0.26100.33000", "ProductID": ["2"] }
                ],
                "RevisionHistory": [{ "Date": "2026-08-11T07:00:00" }]
              }]
            }
            """u8.ToArray();
        async Task<int> ApplyAsync()
        {
            await using var scope = new PersistenceTestScope(database);
            return await new ApplyUpdateFeedHandler(scope.Baselines, scope.Audits, scope.UnitOfWork, scope.CoordinationClock)
                .HandleAsync([month], CancellationToken.None);
        }

        Assert.Equal(2, await ApplyAsync());
        Assert.Equal(0, await ApplyAsync());

        await using var check = new PersistenceTestScope(database);
        Assert.Equal(
            [(17763, 8000, July), (20348, 5800, August), (26100, 33000, August)],
            (await check.Baselines.ListAsync(CancellationToken.None))
                .Select(baseline => (baseline.Build, baseline.Revision, baseline.ReleaseDate)));
        Assert.Equal(4, await check.Context.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task EightHundredServersAreReportedWithTwoQueries()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        await AddBaselineAsync(database, 20348, 5700, July);
        await SeedAsync(database);
        var commands = new CommandCounter();
        await using var context = database.CreateContext(commands);

        var report = await ReportAsync(context);

        // One for the baselines and one for the servers. The clock reads SQL Server outside EF.
        Assert.Equal(2, commands.Count);
        Assert.Equal(800, report.Count);
        Assert.Equal(report.OrderBy(item => item.Server.ServerName, StringComparer.Ordinal), report);
        Assert.Equal(
            new Dictionary<PatchResult, int>
            {
                [PatchResult.Current] = 200,
                [PatchResult.Behind] = 200,
                [PatchResult.UnknownBuild] = 200,
                [PatchResult.NoRecentData] = 200,
            },
            report.CountBy(item => item.Result).ToDictionary());
        // The first server failed today, but answered yesterday; its older answer does not count.
        var first = report[0].Server;
        Assert.Equal(
            ("server0000.contoso.com", "Production", "Web team", "Windows Server", 20348, 5700, true),
            (first.ServerName, first.Environment, first.Owner, first.OsName, first.Build, first.Revision, first.RestartPending));
        Assert.Null(report[3].Server.CollectedUtc);
    }

    private static async Task SeedAsync(SqlServerDatabase database)
    {
        await using var scope = new PersistenceTestScope(database);
        var now = await scope.CoordinationClock.GetUtcNowAsync(CancellationToken.None);
        var version = SqlServerTestData.Version();
        var script = SqlServerTestData.Script(version);
        await scope.Scripts.AddAsync(script, CancellationToken.None);
        async Task CollectAsync(ManagedServer server, int daysAgo, int build, int revision)
        {
            var item = await AddCollectionAsync(server);
            item.CollectedUtc = now.AddDays(-daysAgo);
            item.OsName = "Windows Server";
            item.OsEdition = "ServerStandard";
            item.Build = build;
            item.Revision = revision;
            item.LastStartUtc = now.AddDays(-30);
            item.RestartPending = revision == 5700;
        }

        async Task<ServerCollectionEntity> AddCollectionAsync(ManagedServer server)
        {
            var job = SqlServerTestData.DraftJob(script, version, ExecutionPhase.DryRun);
            await scope.Jobs.AddAsync(job, CancellationToken.None);
            var item = new ServerCollectionEntity
            {
                JobId = job.Id.Value,
                RunId = Guid.NewGuid(),
                ServerId = server.Id.Value,
            };
            scope.Context.ServerCollections.Add(item);
            return item;
        }

        for (var number = 0; number < 800; number++)
        {
            var server = await AddServerAsync(scope, $"server{number:D4}.contoso.com", isEnabled: true);
            switch (number % 4)
            {
                case 0:
                    await CollectAsync(server, 1, 20348, 5700);
                    await CollectAsync(server, 2, 20348, 5699);
                    break;
                case 1:
                    await CollectAsync(server, 2, 20348, 5700);
                    await CollectAsync(server, 1, 20348, 5699);
                    break;
                case 2:
                    await CollectAsync(server, 1, 14393, 1);
                    break;
                default:
                    break;
            }

            (await AddCollectionAsync(server)).Failure = nameof(ServerCollectionFailure.Unreachable);
        }

        await CollectAsync(await AddServerAsync(scope, "retired.contoso.com", isEnabled: false), 1, 20348, 5700);
        await scope.UnitOfWork.CommitAsync(CancellationToken.None);
    }

    private static async Task<ManagedServer> AddServerAsync(PersistenceTestScope scope, string name, bool isEnabled)
    {
        var server = new ManagedServer(
            ManagedServerId.New(),
            new ServerName(name),
            "Production",
            "Web team",
            isEnabled,
            SqlServerTestData.Time);
        await scope.Servers.AddAsync(server, CancellationToken.None);
        return server;
    }

    private static async Task AddBaselineAsync(SqlServerDatabase database, int build, int revision, DateOnly released)
    {
        await using var scope = new PersistenceTestScope(database);
        await new AddPatchBaselineHandler(
            scope.Baselines,
            scope.Audits,
            scope.UnitOfWork,
            scope.CoordinationClock,
            new FixedCurrentUser()).HandleAsync(
                new AddPatchBaselineCommand(build, revision, released),
                CancellationToken.None);
    }

    private static Task<IReadOnlyList<PatchReportItem>> ReportAsync(
        Infrastructure.Persistence.WindowsScriptRunnerDbContext context) =>
        new GetPatchReportHandler(
            new SqlPortalOverviewReader(context, NullLogger<SqlPortalOverviewReader>.Instance),
            new SqlPatchBaselineRepository(context, NullLogger<SqlPatchBaselineRepository>.Instance),
            new Infrastructure.Persistence.Queue.SqlWorkerCoordinationClock(
                context,
                NullLogger<Infrastructure.Persistence.Queue.SqlWorkerCoordinationClock>.Instance))
            .HandleAsync(TimeZoneInfo.Utc, CancellationToken.None);

    private sealed class FixedCurrentUser : ICurrentUser
    {
        public UserIdentity User => SqlServerTestData.Requester;
    }
}
