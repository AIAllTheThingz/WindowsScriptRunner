using Microsoft.Extensions.Logging.Abstractions;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Domain.Workers;
using WindowsScriptRunner.Infrastructure.Persistence.Repositories;

namespace WindowsScriptRunner.SqlServerTests;

public sealed class PortalOverviewTests
{
    [Fact]
    public async Task JobListsAndCountsAreScopedFilteredAndPaged()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        var version = SqlServerTestData.Version();
        var script = SqlServerTestData.Script(version);
        Job Draft(UserIdentity requester, int minutes) => Job.CreateDraft(
            JobId.New(),
            script.Id,
            version.Id,
            ExecutionPhase.Execute,
            requester,
            SqlServerTestData.Time.AddMinutes(minutes),
            "Overview test");
        var oldest = Draft(SqlServerTestData.Requester, 0);
        var other = Draft(SqlServerTestData.Approver, 1);
        var cancelled = Draft(SqlServerTestData.Requester, 2);
        cancelled.AddTarget(new TargetName("server-01"), SqlServerTestData.Requester, SqlServerTestData.Time.AddMinutes(3));
        cancelled.Submit(script, SqlServerTestData.Requester, SqlServerTestData.Time.AddMinutes(3));
        cancelled.Cancel(SqlServerTestData.Requester, SqlServerTestData.Time.AddMinutes(3));
        await using (var seed = new PersistenceTestScope(database))
        {
            await seed.Scripts.AddAsync(script, CancellationToken.None);
            foreach (var job in new[] { oldest, other, cancelled })
            {
                await seed.Jobs.AddAsync(job, CancellationToken.None);
            }

            await seed.UnitOfWork.CommitAsync(CancellationToken.None);
        }

        await using var context = database.CreateContext();
        var reader = new SqlPortalOverviewReader(context, NullLogger<SqlPortalOverviewReader>.Instance);
        async Task<Guid[]> ListAsync(UserIdentity? requester, JobStatus? status, int skip, int count) =>
            (await reader.ListJobsAsync(requester, status, skip, count, CancellationToken.None))
            .Select(job => job.Id)
            .ToArray();

        Assert.Equal([cancelled.Id.Value, other.Id.Value, oldest.Id.Value], await ListAsync(null, null, 0, 100));
        Assert.Equal([other.Id.Value], await ListAsync(null, null, 1, 1));
        Assert.Equal(
            [cancelled.Id.Value, oldest.Id.Value],
            await ListAsync(SqlServerTestData.Requester, null, 0, 100));
        Assert.Equal([cancelled.Id.Value], await ListAsync(null, JobStatus.Cancelled, 0, 100));

        Assert.All(
            await reader.ListJobsAsync(null, null, 0, 100, CancellationToken.None),
            job => Assert.Equal(script.DisplayName, job.ScriptDisplayName));

        var recent = await reader.CountJobsAsync(null, SqlServerTestData.Time, CancellationToken.None);
        var later = await reader.CountJobsAsync(
            SqlServerTestData.Requester,
            SqlServerTestData.Time.AddDays(1),
            CancellationToken.None);
        Assert.Equal(2, recent[JobStatus.Draft]);
        Assert.Equal(1, recent[JobStatus.Cancelled]);
        Assert.Equal(1, Assert.Single(later).Value);
    }

    [Fact]
    public async Task WorkersAreListedByNameWithHeartbeatAndCapabilities()
    {
        await using var database = await SqlServerDatabase.CreateAsync();
        var second = new WorkerNode(WorkerNodeId.New(), "worker-b", SqlServerTestData.Time);
        var first = new WorkerNode(WorkerNodeId.New(), "worker-a", SqlServerTestData.Time, isEnabled: false);
        second.RegisterCapability(new WorkerCapability("PowerShell", "7.4"));
        second.RecordHeartbeat(SqlServerTestData.Time.AddMinutes(1));
        await using (var seed = new PersistenceTestScope(database))
        {
            await seed.Workers.AddAsync(second, CancellationToken.None);
            await seed.Workers.AddAsync(first, CancellationToken.None);
            await seed.UnitOfWork.CommitAsync(CancellationToken.None);
        }

        await using var context = database.CreateContext();
        var reader = new SqlPortalOverviewReader(context, NullLogger<SqlPortalOverviewReader>.Instance);

        var workers = await reader.ListWorkersAsync(100, CancellationToken.None);

        Assert.Equal(["worker-a", "worker-b"], workers.Select(worker => worker.Name));
        Assert.False(workers[0].IsEnabled);
        Assert.Null(workers[0].LastHeartbeatUtc);
        Assert.Equal(SqlServerTestData.Time.AddMinutes(1), workers[1].LastHeartbeatUtc);
        Assert.Equal("7.4", workers[1].Capabilities["PowerShell"]);
    }
}
