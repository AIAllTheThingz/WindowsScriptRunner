using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Infrastructure.Persistence.Repositories;

namespace WindowsScriptRunner.SqlServerTests;

public sealed class ServerListPersistenceTests
{
    [Fact]
    public async Task AFullImportIsSavedAuditedAndRepeatable()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        static string Csv(string owner) => "Name,Environment,Owner,Enabled\n" + string.Concat(
            Enumerable.Range(1, 2_000).Select(number => $"server{number:D4}.contoso.com,Production,{owner},TRUE\n"));

        var first = await ImportAsync(database, Csv("Web team"));
        var changed = await ImportAsync(database, Csv("Platform team"));
        var repeated = await ImportAsync(database, Csv("Platform team"));

        Assert.Equal((2_000, 0, 0), (first.Added, first.Updated, first.Unchanged));
        Assert.Equal((0, 2_000, 0), (changed.Added, changed.Updated, changed.Unchanged));
        Assert.Equal((0, 0, 2_000), (repeated.Added, repeated.Updated, repeated.Unchanged));
        await using var context = database.CreateContext();
        Assert.Equal(4_000, await context.AuditEvents.CountAsync());
        Assert.Equal(2_000, await context.Servers.CountAsync(server => server.Owner == "Platform team"));
    }

    [Fact]
    public async Task ServersAreSearchedLiterallyAndPagedByName()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        await ImportAsync(
            database,
            "Name,Environment,Owner,Enabled\n" +
            "web02.contoso.com,Production,Web team,TRUE\n" +
            "web01.contoso.com,Test,100% uptime,FALSE\n" +
            "sql01.contoso.com,Production,Data team,TRUE\n");
        await using var context = database.CreateContext();
        var reader = new SqlPortalOverviewReader(context, NullLogger<SqlPortalOverviewReader>.Instance);
        async Task<string[]> ListAsync(string? search, int skip = 0, int count = 100) =>
            (await reader.ListServersAsync(search, skip, count, CancellationToken.None))
            .Select(server => server.Name.Split('.')[0])
            .ToArray();

        Assert.Equal(["sql01", "web01", "web02"], await ListAsync(null));
        Assert.Equal(["web01"], await ListAsync(null, 1, 1));
        Assert.Equal(["web01", "web02"], await ListAsync("WEB0"));
        Assert.Equal(["sql01", "web02"], await ListAsync("prod"));
        Assert.Equal(["web01"], await ListAsync("%"));
        Assert.False((await reader.ListServersAsync("web01", 0, 1, CancellationToken.None)).Single().IsEnabled);
    }

    [Fact]
    public async Task DuplicateNamesAndConcurrentChangesAreConflicts()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        var server = Server("web01.contoso.com");
        await using (var seed = new PersistenceTestScope(database))
        {
            await seed.Servers.AddAsync(server, CancellationToken.None);
            await seed.UnitOfWork.CommitAsync(CancellationToken.None);
        }

        await using (var duplicate = new PersistenceTestScope(database))
        {
            await duplicate.Servers.AddAsync(Server("WEB01.contoso.com"), CancellationToken.None);
            await Assert.ThrowsAsync<ApplicationConflictException>(
                () => duplicate.UnitOfWork.CommitAsync(CancellationToken.None));
        }

        await using var first = new PersistenceTestScope(database);
        await using var second = new PersistenceTestScope(database);
        var firstCopy = Assert.IsType<ManagedServer>(await first.Servers.GetByIdAsync(server.Id, CancellationToken.None));
        var secondCopy = Assert.IsType<ManagedServer>(await second.Servers.GetByIdAsync(server.Id, CancellationToken.None));
        Assert.Equal(server.UpdatedUtc, firstCopy.UpdatedUtc);
        firstCopy.Update("Test", "Web team", false, SqlServerTestData.Time.AddMinutes(1));
        secondCopy.Update("Staging", "Web team", true, SqlServerTestData.Time.AddMinutes(1));
        await first.Servers.UpdateAsync(firstCopy, CancellationToken.None);
        await second.Servers.UpdateAsync(secondCopy, CancellationToken.None);
        await first.UnitOfWork.CommitAsync(CancellationToken.None);

        await Assert.ThrowsAsync<ApplicationConflictException>(
            () => second.UnitOfWork.CommitAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TheSameAuditEventCannotBeWrittenTwice()
    {
        await using var database = await SqlServerDatabase.CreateAsync(applyMigrations: false);
        await using var scope = new PersistenceTestScope(database);
        var audit = new AuditEvent(
            AuditEventId.New(),
            "ServerAdded",
            nameof(ManagedServer),
            "server",
            SqlServerTestData.Requester,
            SqlServerTestData.Time,
            "Duplicate test");
        await scope.Audits.WriteAsync(audit, CancellationToken.None);

        await Assert.ThrowsAsync<ApplicationConflictException>(
            () => scope.Audits.WriteAsync(audit, CancellationToken.None));
    }

    private static ManagedServer Server(string name) =>
        new(ManagedServerId.New(), new ServerName(name), "Production", "Web team", true, SqlServerTestData.Time);

    private static async Task<ImportServersResult> ImportAsync(SqlServerDatabase database, string csv)
    {
        await using var scope = new PersistenceTestScope(database);
        return await new ImportServersHandler(
            scope.Servers,
            scope.Audits,
            scope.UnitOfWork,
            scope.CoordinationClock,
            new FixedCurrentUser()).HandleAsync(
                new ImportServersCommand(new StringReader(csv)),
                CancellationToken.None);
    }

    private sealed class FixedCurrentUser : ICurrentUser
    {
        public UserIdentity User => SqlServerTestData.Requester;
    }
}
