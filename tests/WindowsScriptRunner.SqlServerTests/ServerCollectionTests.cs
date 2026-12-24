using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WindowsScriptRunner.Application;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Queue;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Domain.Workers;
using WindowsScriptRunner.Infrastructure;
using WindowsScriptRunner.PowerShell;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.SqlServerTests;

public sealed class ServerCollectionTests
{
    [Fact]
    public async Task EightHundredServersAreRequestedTogetherAndNeverTwiceAtOnce()
    {
        await using var environment = await CollectionEnvironment.CreateAsync();
        await environment.AddServersAsync(
            [.. Enumerable.Range(1, 800).Select(number => Server($"server{number:D4}.contoso.com"))]);
        await environment.AddServersAsync(
            [Server("test01.contoso.com", "Test"), Server("retired.contoso.com", isEnabled: false)]);

        var test = await environment.RequestAsync("Test");
        var all = await environment.RequestAsync(null);

        Assert.Equal((1, 0), (test.Requested, test.Skipped));
        Assert.Equal((800, 1), (all.Requested, all.Skipped));
        await Assert.ThrowsAsync<ApplicationValidationException>(() => environment.RequestAsync(null));
        await Assert.ThrowsAsync<ApplicationValidationException>(() => environment.RequestAsync("Unknown"));
        await using var scope = environment.Provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IPortalOverviewReader>();
        var runs = await reader.ListCollectionRunsAsync(null, null, 10, CancellationToken.None);
        Assert.Equal([800, 1], runs.Select(run => run.Servers));
        Assert.All(runs, run => Assert.Equal((0, 0), (run.Finished, run.Succeeded)));
        Assert.Equal(["Production", "Test"], await reader.ListEnabledServerEnvironmentsAsync(CancellationToken.None));
        await using var context = environment.Database.CreateContext();
        Assert.Equal(2, await context.AuditEvents.CountAsync(audit => audit.EventType == "ServerCollectionRequested"));
    }

    [Fact]
    public async Task EachServerGetsItsOwnResultAndCanBeCollectedAgain()
    {
        await using var environment = await CollectionEnvironment.CreateAsync();
        await environment.AddServersAsync(
        [
            Server("blocked.example.net"),
            Server("denied.contoso.com"),
            Server("garbled.contoso.com"),
            Server("good.contoso.com"),
            Server("impostor.contoso.com"),
            Server("offline.contoso.com"),
            Server("plain.contoso.com"),
            Server("slow.contoso.com"),
        ]);
        environment.Answer = server => server.Split('.')[0] switch
        {
            "denied" => Result(11),
            "garbled" => Result(12),
            "impostor" => Result(0, Answer("good.contoso.com")),
            "offline" => Result(10),
            "plain" => Result(13),
            "slow" => Result(null) with { TerminationReason = PowerShellTerminationReason.TimedOut },
            _ => Result(0, Answer(server)),
        };

        var run = await environment.RequestAsync(null);
        var work = await environment.RunQueueAsync();

        Assert.DoesNotContain("blocked.example.net", environment.Contacted);
        await using var scope = environment.Provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IPortalOverviewReader>();
        var items = await reader.ListCollectionsAsync(null, run.RunId, 0, 50, CancellationToken.None);
        Assert.Equal(
            [
                ("blocked", nameof(JobStatus.Blocked), null),
                ("denied", nameof(JobStatus.Failed), nameof(ServerCollectionFailure.AccessDenied)),
                ("garbled", nameof(JobStatus.Failed), nameof(ServerCollectionFailure.InvalidAnswer)),
                ("good", nameof(JobStatus.Completed), null),
                ("impostor", nameof(JobStatus.Failed), nameof(ServerCollectionFailure.InvalidAnswer)),
                ("offline", nameof(JobStatus.Failed), nameof(ServerCollectionFailure.Unreachable)),
                ("plain", nameof(JobStatus.Failed), nameof(ServerCollectionFailure.EndpointMissing)),
                ("slow", nameof(JobStatus.TimedOut), (string?)null),
            ],
            items.Select(item => (item.ServerName.Split('.')[0], item.JobStatus, item.Failure)));
        var good = Assert.Single(items, item => item.CollectedUtc is not null);
        Assert.Equal(
            ("good.contoso.com", "Windows Server 2022 Standard", 20348, 5622, new DateOnly(2026, 7, 14), false),
            (good.ServerName, good.OsName, good.Build, good.Revision, good.LastUpdateDate, good.RestartPending));
        var summary = Assert.Single(
            await reader.ListCollectionRunsAsync(SqlServerTestData.Requester, run.RunId, 1, CancellationToken.None));
        Assert.Equal((8, 8, 1), (summary.Servers, summary.Finished, summary.Succeeded));
        var stranger = new UserIdentity("sid:S-1-5-21-9-9-9-9999");
        Assert.Empty(await reader.ListCollectionRunsAsync(stranger, null, 10, CancellationToken.None));
        Assert.Empty(await reader.ListCollectionsAsync(stranger, run.RunId, 0, 50, CancellationToken.None));

        await AssertReplayChangesNothingAsync(environment, work.Single(item => item.JobId.Value == good.JobId));
        var again = await environment.RequestAsync(null);
        Assert.Equal((8, 0), (again.Requested, again.Skipped));
    }

    [Fact]
    public async Task AServerDisabledWhileItsJobWaitsIsNotContacted()
    {
        await using var environment = await CollectionEnvironment.CreateAsync();
        await environment.AddServersAsync([Server("web01.contoso.com")]);
        await environment.RequestAsync(null);
        await using var context = environment.Database.CreateContext();
        await context.Servers.ExecuteUpdateAsync(update => update.SetProperty(server => server.IsEnabled, false));

        await environment.RunQueueAsync();

        Assert.Empty(environment.Contacted);
        Assert.Equal(nameof(JobStatus.Blocked), await context.Jobs.Select(job => job.Status).SingleAsync());
    }

    [Fact]
    public async Task AJobThatNoWorkerTakesForADayIsReplaced()
    {
        await using var environment = await CollectionEnvironment.CreateAsync();
        await environment.AddServersAsync([Server("web01.contoso.com")]);
        var first = await environment.RequestAsync(null);
        await Assert.ThrowsAsync<ApplicationValidationException>(() => environment.RequestAsync(null));
        await using var context = environment.Database.CreateContext();
        await context.Jobs.ExecuteUpdateAsync(update =>
            update.SetProperty(job => job.CreatedUtc, job => job.CreatedUtc.AddHours(-25)));

        var second = await environment.RequestAsync(null);

        Assert.Equal((1, 0), (second.Requested, second.Skipped));
        var statuses = await context.ServerCollections
            .Select(item => new { item.RunId, item.Job.Status })
            .ToDictionaryAsync(item => item.RunId, item => item.Status);
        Assert.Equal(nameof(JobStatus.Cancelled), statuses[first.RunId]);
        Assert.Equal(nameof(JobStatus.DryRunQueued), statuses[second.RunId]);
        Assert.Equal(1, await context.AuditEvents.CountAsync(audit => audit.EventType == "ServerCollectionAbandoned"));
    }

    [Fact]
    public async Task TwoRequestsAtTheSameMomentCannotBothCollectFromAServer()
    {
        await using var environment = await CollectionEnvironment.CreateAsync();
        await environment.AddServersAsync([Server("web01.contoso.com")]);
        await using var scope = environment.Provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var overtaken = new RequestServerCollectionHandler(
            services.GetRequiredService<IScriptDefinitionRepository>(),
            services.GetRequiredService<IManagedServerRepository>(),
            services.GetRequiredService<IServerCollectionRepository>(),
            services.GetRequiredService<IJobRepository>(),
            services.GetRequiredService<IAuditWriter>(),
            new OvertakenUnitOfWork(
                services.GetRequiredService<IUnitOfWork>(),
                () => environment.RequestAsync(null)),
            services.GetRequiredService<IWorkerCoordinationClock>(),
            services.GetRequiredService<ICurrentUser>());

        await Assert.ThrowsAsync<ApplicationConflictException>(
            () => overtaken.HandleAsync(new RequestServerCollectionCommand(null), CancellationToken.None));

        await using var context = environment.Database.CreateContext();
        Assert.Equal(1, await context.ServerCollections.CountAsync());
        Assert.Equal(1, await context.Jobs.CountAsync());
    }

    [Fact]
    public async Task TheSameJobCannotBeAddedTwice()
    {
        await using var database = await SqlServerDatabase.CreateAsync(applyMigrations: false);
        await using var scope = new PersistenceTestScope(database);
        var version = SqlServerTestData.Version();
        var job = SqlServerTestData.DraftJob(SqlServerTestData.Script(version), version);
        await scope.Jobs.AddAsync(job, CancellationToken.None);

        await Assert.ThrowsAsync<ApplicationConflictException>(
            () => scope.Jobs.AddAsync(job, CancellationToken.None));
    }

    private static async Task AssertReplayChangesNothingAsync(CollectionEnvironment environment, ClaimedJobWork work)
    {
        await using var before = environment.Database.CreateContext();
        var audits = await before.AuditEvents.CountAsync();
        await using var scope = environment.Provider.CreateAsyncScope();
        var process = new LocalHostInventoryProcessResult(
            work.JobId.Value,
            SqlServerTestData.Time,
            SqlServerTestData.Time,
            0,
            Answer("good.contoso.com"),
            string.Empty,
            false,
            false,
            true);

        await scope.ServiceProvider.GetRequiredService<CompleteServerCollectionHandler>().HandleAsync(
            new CompleteServerCollectionCommand(
                work.JobId,
                work.Credentials,
                RemoteServerInventoryReportParser.Parse(process, "good.contoso.com"),
                SqlServerTestData.Requester),
            CancellationToken.None);

        Assert.Equal(audits, await before.AuditEvents.CountAsync());
    }

    private static ManagedServer Server(string name, string environment = "Production", bool isEnabled = true) =>
        new(ManagedServerId.New(), new ServerName(name), environment, "Web team", isEnabled, SqlServerTestData.Time);

    private static string Answer(string server) =>
        $$"""
        {"schemaVersion":"1.0","computerName":"{{server}}","osName":"Windows Server 2022 Standard","osEdition":"ServerStandard","build":20348,"revision":5622,"lastUpdateDate":"2026-07-14","lastStartUtc":"2026-07-15T08:00:00Z","restartPending":false}
        """;

    private static PowerShellExecutionResult Result(int? exitCode, string output = "") =>
        new(
            PowerShellExecutionId.New(),
            new PowerShellRuntimeInfo("omitted", new Version(7, 4), "Core", "Win32NT", "Windows", "X64", false),
            SqlServerTestData.Time,
            SqlServerTestData.Time.AddSeconds(1),
            TimeSpan.FromSeconds(1),
            exitCode,
            output,
            string.Empty,
            output.Length,
            0,
            false,
            false,
            PowerShellTerminationReason.Exited);

    private sealed class OvertakenUnitOfWork(IUnitOfWork inner, Func<Task> overtake) : IUnitOfWork
    {
        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await overtake();
            await inner.CommitAsync(cancellationToken);
        }
    }

    /// <summary>The real services and database, with only the PowerShell process replaced.</summary>
    private sealed class CollectionEnvironment : IAsyncDisposable, IPowerShellExecutionBoundary, ICurrentUser
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "WindowsScriptRunner.ServerCollectionTests",
            Guid.NewGuid().ToString("N"));
        private readonly WorkerNodeId _workerId = WorkerNodeId.New();

        private CollectionEnvironment(SqlServerDatabase database)
        {
            Database = database;
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:WindowsScriptRunner"] = database.ConnectionString,
                    ["Automation:RemoteServerInventory:Enabled"] = "true",
                    ["Automation:RemoteServerInventory:RegisterOnStartup"] = "true",
                    ["Automation:RemoteServerInventory:AllowedDomainSuffixes:0"] = "contoso.com",
                    ["PowerShellExecution:AllowedScriptRoot"] = Path.Combine(_root, "allowed"),
                    ["PowerShellExecution:WorkingRoot"] = Path.Combine(_root, "working"),
                })
                .Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddApplication();
            services.AddWebPortalApplication();
            services.AddInfrastructure(configuration);
            services.AddProductionAutomation(configuration);
            services.AddSingleton<IPowerShellExecutionBoundary>(this);
            services.AddSingleton<ICurrentUser>(this);
            Provider = services.BuildServiceProvider();
        }

        public SqlServerDatabase Database { get; }
        public ServiceProvider Provider { get; }
        public List<string> Contacted { get; } = [];
        public Func<string, PowerShellExecutionResult> Answer { get; set; } = _ => throw new NotSupportedException();
        public UserIdentity User => SqlServerTestData.Requester;

        public static async Task<CollectionEnvironment> CreateAsync()
        {
            var environment = new CollectionEnvironment(await SqlServerDatabase.CreateAsync());
            var script = Path.Combine(environment._root, "allowed", RemoteServerInventoryPackage.RelativeScriptPath);
            Directory.CreateDirectory(Path.GetDirectoryName(script)!);
            Directory.CreateDirectory(Path.Combine(environment._root, "working"));
            // The Automation project copies the reviewed script next to every assembly that uses it.
            File.Copy(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "automation",
                    RemoteServerInventoryPackage.RelativeScriptPath),
                script);
            // The second start finds the package registered and must accept it.
            for (var start = 0; start < 2; start++)
            {
                await Assert.Single(environment.Provider.GetServices<IHostedService>()
                    .OfType<RemoteServerInventoryPackageStartupService>()).StartAsync(CancellationToken.None);
            }

            await using var scope = environment.Provider.CreateAsyncScope();
            var now = await scope.ServiceProvider.GetRequiredService<IWorkerCoordinationClock>()
                .GetUtcNowAsync(CancellationToken.None);
            var worker = new WorkerNode(environment._workerId, "collection-worker", now);
            worker.RecordHeartbeat(now);
            await scope.ServiceProvider.GetRequiredService<IWorkerNodeRepository>()
                .AddAsync(worker, CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().CommitAsync(CancellationToken.None);
            return environment;
        }

        public async Task AddServersAsync(ManagedServer[] servers)
        {
            await using var scope = Provider.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IManagedServerRepository>();
            foreach (var server in servers)
            {
                await repository.AddAsync(server, CancellationToken.None);
            }

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().CommitAsync(CancellationToken.None);
        }

        public async Task<RequestServerCollectionResult> RequestAsync(string? environment)
        {
            await using var scope = Provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<RequestServerCollectionHandler>()
                .HandleAsync(new RequestServerCollectionCommand(environment), CancellationToken.None);
        }

        public async Task<IReadOnlyList<ClaimedJobWork>> RunQueueAsync()
        {
            var handler = Assert.Single(Provider.GetServices<IJobWorkHandler>());
            var finished = new List<ClaimedJobWork>();
            await using var scope = Provider.CreateAsyncScope();
            var now = await scope.ServiceProvider.GetRequiredService<IWorkerCoordinationClock>()
                .GetUtcNowAsync(CancellationToken.None);
            var candidates = await scope.ServiceProvider.GetRequiredService<IJobQueueCandidateSource>()
                .FindCandidatesAsync(handler.SupportedRoutes, _workerId, 50, now, CancellationToken.None);
            foreach (var candidate in candidates)
            {
                await using var claim = Provider.CreateAsyncScope();
                var work = await claim.ServiceProvider.GetRequiredService<AcquireJobLeaseHandler>().HandleAsync(
                    new AcquireJobLeaseCommand(
                        candidate.JobId,
                        candidate.WorkKind,
                        candidate.ScriptVersionId,
                        _workerId,
                        TimeSpan.FromMinutes(2),
                        TimeSpan.FromHours(1)),
                    CancellationToken.None);
                await handler.HandleAsync(work, CancellationToken.None);
                finished.Add(work);
            }

            return finished;
        }

        public Task<PowerShellExecutionResult> ExecuteAsync(
            PowerShellExecutionRequest request,
            CancellationToken cancellationToken)
        {
            var argument = Assert.Single(request.Arguments);
            Assert.Equal("ServerName", argument.Name);
            Contacted.Add(argument.Value);
            return Task.FromResult(Answer(argument.Value));
        }

        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            await Database.DisposeAsync();
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }
}
