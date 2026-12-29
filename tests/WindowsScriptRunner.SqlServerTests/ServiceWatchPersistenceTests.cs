using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.SqlServerTests;

public sealed class ServiceWatchPersistenceTests
{
    private static readonly DateTimeOffset Created = new DateTimeOffset(2026, 12, 26, 12, 34, 56, TimeSpan.Zero).AddTicks(1_234_567);

    [Fact]
    public async Task ARuleIsSavedAuditedAndProtectedFromConcurrentChanges()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        var (first, second) = await AddServersAsync(database);
        // Neither of the two forms had a rule, and the table can hold only one.
        await using var overtaken = new PersistenceTestScope(database);
        Assert.Null(await overtaken.ServiceWatch.GetAsync(CancellationToken.None));
        await SaveAsync(database, first, second, expected: null);
        await Assert.ThrowsAsync<ApplicationConflictException>(async () =>
        {
            await overtaken.ServiceWatch.AddAsync(
                new ServiceWatch(second, first, SqlServerTestData.Requester, SqlServerTestData.Time),
                CancellationToken.None);
            await overtaken.UnitOfWork.CommitAsync(CancellationToken.None);
        });

        var saved = await GetAsync(database);
        Assert.Equal((first, second, SqlServerTestData.Requester), (saved.WatchedServerId, saved.SecondServerId, saved.SavedBy));
        Assert.Equal((null, null, null), (saved.LastCheckUtc, saved.LastResult, saved.LastStartDecision));

        // Every column survives, and a changed rule forgets what the old one saw.
        await SetLastCheckAsync(database, "Stopped");
        Assert.Equal(ServiceWatchResult.Running, await CheckAsync(database, new(ServiceWatchResult.Running, Created)));
        var started = await GetAsync(database);
        Assert.Equal(saved.UpdatedUtc, started.UpdatedUtc);
        Assert.Equal(
            (ServiceWatchResult.Running, Created, ServiceStartDecision.OnlyWatched),
            (started.LastResult, started.LastProcessCreatedUtc, started.LastStartDecision));
        Assert.Equal((started.LastCheckUtc, started.LastCheckUtc), (started.LastAnsweredUtc, started.LastStartSeenUtc));

        await SaveAsync(database, second, first, saved.UpdatedUtc);
        var changed = await GetAsync(database);
        Assert.Equal((second, first), (changed.WatchedServerId, changed.SecondServerId));
        Assert.Equal(
            (null, null, null, null, null, null),
            (changed.LastCheckUtc, changed.LastResult, changed.LastAnsweredUtc, changed.LastProcessCreatedUtc, changed.LastStartSeenUtc, changed.LastStartDecision));
        await using var check = new PersistenceTestScope(database);
        Assert.Equal(
            ["ServiceWatchSaved", "ServiceWatchSaved", "WatchedServiceStarted"],
            await check.Context.AuditEvents.Select(audit => audit.EventType).OrderBy(type => type).ToListAsync());
    }

    [Fact]
    public async Task TwoWorkersThatSeeTheSameStartRecordItOnce()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        var (first, second) = await AddServersAsync(database);
        await SaveAsync(database, first, second, expected: null);
        await SetLastCheckAsync(database, "Stopped");

        // While one Worker waits for the server, another asks it too and is faster.
        await Assert.ThrowsAsync<ApplicationConflictException>(() => CheckAsync(
            database,
            new(ServiceWatchResult.Running, Created),
            meanwhile: async () => Assert.Equal(
                ServiceWatchResult.Running,
                await CheckAsync(database, new(ServiceWatchResult.Running, Created)))));
        // The next check comes too early for any Worker.
        Assert.Null(await CheckAsync(database, new(ServiceWatchResult.Running, Created)));

        Assert.Equal(1, await CountStartsAsync(database));
    }

    [Fact]
    public async Task AnAnswerForAReplacedRuleIsThrownAway()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        var (first, second) = await AddServersAsync(database);
        await SaveAsync(database, first, second, expected: null);
        await SetLastCheckAsync(database, "Stopped");
        var opened = await GetAsync(database);

        await Assert.ThrowsAsync<ApplicationConflictException>(() => CheckAsync(
            database,
            new(ServiceWatchResult.Running, Created),
            meanwhile: () => SaveAsync(database, second, first, opened.UpdatedUtc)));

        var saved = await GetAsync(database);
        Assert.Equal((second, null, null), (saved.WatchedServerId, saved.LastCheckUtc, saved.LastProcessCreatedUtc));
        Assert.Equal(0, await CountStartsAsync(database));
    }

    [Fact]
    public async Task EveryResultAndDecisionCanBeSaved()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        var (first, second) = await AddServersAsync(database);
        await SaveAsync(database, first, second, expected: null);

        // The names are also text in the check constraints.
        foreach (var result in Enum.GetNames<ServiceWatchResult>())
        {
            await SetLastCheckAsync(database, result);
        }

        foreach (var decision in Enum.GetNames<ServiceStartDecision>())
        {
            await database.ApplySqlScriptAsync(
                $"""
                UPDATE [wsr].[ServiceWatch]
                SET [LastProcessCreatedUtc] = SYSUTCDATETIME(),
                    [LastStartSeenUtc] = SYSUTCDATETIME(),
                    [LastStartDecision] = '{decision}';
                """);
            Assert.Equal(decision, (await GetAsync(database)).LastStartDecision.ToString());
        }
    }

    [Theory]
    [InlineData("[Id] = 2")]
    [InlineData("[SecondServerId] = [WatchedServerId]")]
    [InlineData("[WatchedServerId] = NEWID()")]
    [InlineData("[LastResult] = 'stopped'")]
    [InlineData("[LastResult] = NULL")]
    [InlineData("[LastCheckUtc] = NULL")]
    [InlineData("[LastStartDecision] = 'TooLate'")]
    [InlineData("[LastStartSeenUtc] = SYSUTCDATETIME(), [LastStartDecision] = 'TooLate'")]
    public async Task ImpossibleRowsAreRejected(string change)
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        var (first, second) = await AddServersAsync(database);
        await SaveAsync(database, first, second, expected: null);
        await SetLastCheckAsync(database, "Stopped");

        await Assert.ThrowsAsync<SqlException>(
            () => database.ApplySqlScriptAsync($"UPDATE [wsr].[ServiceWatch] SET {change};"));
        await Assert.ThrowsAsync<SqlException>(() => database.ApplySqlScriptAsync("DELETE FROM [wsr].[Servers];"));
    }

    private static async Task<(ManagedServerId First, ManagedServerId Second)> AddServersAsync(SqlServerDatabase database)
    {
        await using var scope = new PersistenceTestScope(database);
        var servers = new[] { "web01.contoso.com", "web02.contoso.com" }
            .Select(name => new ManagedServer(
                ManagedServerId.New(), new ServerName(name), "Production", "Web team", true, SqlServerTestData.Time))
            .ToArray();
        foreach (var server in servers)
        {
            await scope.Servers.AddAsync(server, CancellationToken.None);
        }

        await scope.UnitOfWork.CommitAsync(CancellationToken.None);
        return (servers[0].Id, servers[1].Id);
    }

    private static async Task SaveAsync(
        SqlServerDatabase database,
        ManagedServerId watched,
        ManagedServerId second,
        DateTimeOffset? expected)
    {
        await using var scope = new PersistenceTestScope(database);
        await new SaveServiceWatchHandler(
            scope.ServiceWatch,
            scope.Servers,
            scope.Audits,
            scope.UnitOfWork,
            scope.CoordinationClock,
            new Contact(null!, null)).HandleAsync(
                new SaveServiceWatchCommand(watched, second, expected),
                CancellationToken.None);
    }

    private static async Task<ServiceWatchResult?> CheckAsync(
        SqlServerDatabase database,
        WatchedServiceReading reading,
        Func<Task>? meanwhile = null)
    {
        await using var scope = new PersistenceTestScope(database);
        return await new CheckServiceWatchHandler(
            scope.ServiceWatch,
            scope.Servers,
            new Contact(reading, meanwhile),
            scope.Audits,
            scope.UnitOfWork,
            scope.CoordinationClock).HandleAsync(CancellationToken.None);
    }

    /// <summary>The row after a check two minutes ago, so that the next check is due.</summary>
    private static async Task SetLastCheckAsync(SqlServerDatabase database, string result)
    {
        await using var context = database.CreateContext();
        Assert.Equal(1, await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE [wsr].[ServiceWatch]
            SET [LastCheckUtc] = DATEADD(minute, -2, SYSUTCDATETIME()),
                [LastAnsweredUtc] = DATEADD(minute, -2, SYSUTCDATETIME()),
                [LastResult] = {result};
            """));
    }

    private static async Task<ServiceWatch> GetAsync(SqlServerDatabase database)
    {
        await using var scope = new PersistenceTestScope(database);
        return Assert.IsType<ServiceWatch>(await scope.ServiceWatch.GetAsync(CancellationToken.None));
    }

    private static async Task<int> CountStartsAsync(SqlServerDatabase database)
    {
        await using var scope = new PersistenceTestScope(database);
        return await scope.Context.AuditEvents.CountAsync(audit => audit.EventType == "WatchedServiceStarted");
    }

    private sealed class Contact(WatchedServiceReading reading, Func<Task>? meanwhile) :
        IWatchedServiceReader,
        ICurrentUser
    {
        public UserIdentity User => SqlServerTestData.Requester;

        public async Task<WatchedServiceReading> ReadAsync(ServerName server, CancellationToken cancellationToken)
        {
            if (meanwhile is not null)
            {
                await meanwhile();
            }

            return reading;
        }
    }
}
