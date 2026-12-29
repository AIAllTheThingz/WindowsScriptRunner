using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.UnitTests;

public sealed class ServiceWatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FirstStart = Now.AddDays(-3);
    private static readonly DateTimeOffset SecondStart = FirstStart.AddTicks(1);

    private readonly FakeContext _context = new();
    private readonly FakeAuditWriter _audits = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly ManagedServer _watched = Server("web01.contoso.com");
    private readonly ManagedServer _second = Server("web02.contoso.com");

    public ServiceWatchTests() => _context.Servers.AddRange([_watched, _second]);

    [Fact]
    public void TheFirstCertainAnswerIsOnlyTheStartingPoint()
    {
        var watch = Watch();

        Assert.Null(watch.RecordCheck(Now, ServiceWatchResult.Running, FirstStart));
        Assert.Null(watch.RecordCheck(Now.AddMinutes(1), ServiceWatchResult.Running, FirstStart));

        Assert.Equal((FirstStart, null), (watch.LastProcessCreatedUtc, watch.LastStartSeenUtc));
    }

    [Fact]
    public void ANewProcessIsANewStartAlsoWhenTheStopWasNotSeen()
    {
        var watch = Watch();
        watch.RecordCheck(Now, ServiceWatchResult.Running, FirstStart);

        // Even an earlier time counts: it comes from the other server's clock, which may have been set back.
        Assert.Equal(
            ServiceStartDecision.OnlyWatched,
            watch.RecordCheck(Now.AddMinutes(1), ServiceWatchResult.Running, SecondStart));
        Assert.Equal(
            ServiceStartDecision.OnlyWatched,
            watch.RecordCheck(Now.AddMinutes(2), ServiceWatchResult.Running, FirstStart));

        Assert.Equal((Now.AddMinutes(2), FirstStart), (watch.LastStartSeenUtc, watch.LastProcessCreatedUtc));
    }

    [Fact]
    public void AStartAfterAStopIsSeenOnceAndAStopIsNotAStart()
    {
        var watch = Watch();

        Assert.Null(watch.RecordCheck(Now, ServiceWatchResult.Stopped));
        Assert.Equal(
            ServiceStartDecision.OnlyWatched,
            watch.RecordCheck(Now.AddMinutes(1), ServiceWatchResult.Running, FirstStart));
        Assert.Null(watch.RecordCheck(Now.AddMinutes(2), ServiceWatchResult.Stopped));
        Assert.Null(watch.RecordCheck(Now.AddMinutes(3), ServiceWatchResult.Running, FirstStart));
        Assert.Equal(Now.AddMinutes(1), watch.LastStartSeenUtc);
    }

    [Theory]
    [InlineData(ServiceWatchResult.Unknown)]
    [InlineData(ServiceWatchResult.Unreachable)]
    [InlineData(ServiceWatchResult.AccessDenied)]
    [InlineData(ServiceWatchResult.InvalidAnswer)]
    [InlineData(ServiceWatchResult.EndpointMissing)]
    [InlineData(ServiceWatchResult.Blocked)]
    [InlineData(ServiceWatchResult.Failed)]
    public void AnythingElseIsNeitherAStartNorAnAnswer(ServiceWatchResult result)
    {
        var fresh = Watch();
        Assert.Null(fresh.RecordCheck(Now, result));
        Assert.Null(fresh.RecordCheck(Now.AddMinutes(1), ServiceWatchResult.Running, FirstStart));

        var watch = Watch();
        watch.RecordCheck(Now, ServiceWatchResult.Running, FirstStart);
        Assert.Null(watch.RecordCheck(Now.AddMinutes(10), result));

        Assert.Equal((Now.AddMinutes(10), result), (watch.LastCheckUtc, watch.LastResult));
        Assert.Equal((Now, FirstStart), (watch.LastAnsweredUtc, watch.LastProcessCreatedUtc));
        Assert.Null(watch.RecordCheck(Now.AddMinutes(11), ServiceWatchResult.Running, FirstStart));
    }

    [Fact]
    public void AStartIsTooLateMoreThanTenMinutesAfterTheLastCertainAnswer()
    {
        ServiceStartDecision? StartAfter(TimeSpan wait)
        {
            var watch = Watch();
            watch.RecordCheck(Now, ServiceWatchResult.Running, FirstStart);
            watch.RecordCheck(Now.AddMinutes(9), ServiceWatchResult.Unreachable);
            var decision = watch.RecordCheck(Now + wait, ServiceWatchResult.Running, SecondStart);
            Assert.Null(watch.RecordCheck(Now + wait.Add(TimeSpan.FromMinutes(1)), ServiceWatchResult.Running, SecondStart));
            Assert.Equal(decision, watch.LastStartDecision);
            return decision;
        }

        Assert.Equal(ServiceStartDecision.OnlyWatched, StartAfter(TimeSpan.FromMinutes(10)));
        Assert.Equal(ServiceStartDecision.TooLate, StartAfter(TimeSpan.FromMinutes(10).Add(TimeSpan.FromTicks(1))));
        // SQL Server's clock was set back, so the real age is not known.
        Assert.Equal(ServiceStartDecision.TooLate, StartAfter(TimeSpan.FromMinutes(-5)));
    }

    [Fact]
    public void ImpossibleRulesAndChecksAreRejected()
    {
        Assert.Throws<DomainValidationException>(() => new ServiceWatch(_watched.Id, _watched.Id, _context.User, Now));
        Assert.Throws<DomainValidationException>(() => Watch().RecordCheck(Now, ServiceWatchResult.Running));
        Assert.Throws<DomainValidationException>(() => Watch().RecordCheck(Now, ServiceWatchResult.Stopped, FirstStart));
    }

    [Fact]
    public async Task ANewRuleIsAuditedAndAChangedOneStartsAgain()
    {
        await SaveAsync(_watched, _second, expected: null);
        await Assert.ThrowsAsync<ApplicationConflictException>(() => SaveAsync(_second, _watched, expected: null));
        _context.Reading = new(ServiceWatchResult.Running, FirstStart);
        _context.Now = Now.AddMinutes(1);
        Assert.Equal(ServiceWatchResult.Running, await CheckAsync());

        // A check does not make an open form out of date, and saving the same rule changes nothing.
        await SaveAsync(_watched, _second, expected: Now);
        Assert.Equal(FirstStart, _context.Watch!.LastProcessCreatedUtc);
        await SaveAsync(_second, _watched, expected: Now);

        Assert.Equal(
            (_second.Id, _watched.Id, Now.AddMinutes(1)),
            (_context.Watch.WatchedServerId, _context.Watch.SecondServerId, _context.Watch.UpdatedUtc));
        Assert.Equal(
            (null, null, null, null),
            (_context.Watch.LastCheckUtc, _context.Watch.LastResult, _context.Watch.LastAnsweredUtc, _context.Watch.LastProcessCreatedUtc));
        Assert.Equal(3, _unitOfWork.CommitCount);
        Assert.Equal(["ServiceWatchSaved", "ServiceWatchSaved"], _audits.Events.Select(audit => audit.EventType));
        Assert.All(_audits.Events, audit => Assert.Equal(_context.User, audit.Actor));
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["WatchedServer"] = "web02.contoso.com",
                ["SecondServer"] = "web01.contoso.com",
                ["PreviousWatchedServer"] = "web01.contoso.com",
                ["PreviousSecondServer"] = "web02.contoso.com",
            },
            _audits.Events[1].Properties);
    }

    [Fact]
    public async Task ARuleNeedsTwoDifferentKnownServers()
    {
        await Assert.ThrowsAsync<EntityNotFoundException>(
            () => SaveAsync(_watched, Server("unknown.contoso.com"), expected: null));
        await Assert.ThrowsAsync<DomainValidationException>(() => SaveAsync(_watched, _watched, expected: null));

        Assert.Null(_context.Watch);
        Assert.Empty(_audits.Events);
        Assert.Equal(0, _unitOfWork.CommitCount);
    }

    [Fact]
    public async Task ANewStartIsAuditedWithTheCheck()
    {
        _context.Watch = Watch();
        _context.Reading = new(ServiceWatchResult.Stopped);
        await CheckAsync();
        Assert.Empty(_audits.Events);

        _context.Now = Now.AddMinutes(1);
        _context.Reading = new(ServiceWatchResult.Running, FirstStart);
        await CheckAsync();

        var audit = Assert.Single(_audits.Events);
        Assert.Equal(
            ("WatchedServiceStarted", "ServiceWatch", "WsrDummy", "system:service-watch", Now.AddMinutes(1)),
            (audit.EventType, audit.EntityType, audit.EntityId, audit.Actor.Value, audit.OccurredUtc));
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["WatchedServer"] = "web01.contoso.com",
                ["ProcessCreatedUtc"] = "2026-12-25T12:00:00.0000000+00:00",
                ["Decision"] = "OnlyWatched",
            },
            audit.Properties);
        Assert.Equal(2, _unitOfWork.CommitCount);
    }

    [Fact]
    public async Task TheServerIsAskedOnlyWhenItIsTime()
    {
        Assert.Null(await CheckAsync());
        _context.Watch = Watch();
        await CheckAsync();
        _context.Now = Now.AddSeconds(49);
        Assert.Null(await CheckAsync());
        Assert.Equal((1, 1), (_context.Asked.Count, _unitOfWork.CommitCount));

        _context.Now = Now.AddSeconds(50);
        Assert.NotNull(await CheckAsync());
        // SQL Server's clock was set back by a day. Without the absolute value nothing would be checked for a day.
        _context.Now = Now.AddDays(-1);
        Assert.NotNull(await CheckAsync());

        Assert.Equal(Enumerable.Repeat("web01.contoso.com", 3), _context.Asked);
    }

    [Fact]
    public async Task ACheckWithoutAnAnswerDoesNotHoldUpAnotherWorker()
    {
        _context.Watch = Watch();
        _context.Reading = new(ServiceWatchResult.AccessDenied);
        await CheckAsync();

        _context.Now = Now.AddSeconds(1);
        _context.Reading = new(ServiceWatchResult.Stopped);
        Assert.Equal(ServiceWatchResult.Stopped, await CheckAsync());

        Assert.Equal(2, _context.Asked.Count);
    }

    [Fact]
    public async Task ADisabledServerIsNotAsked()
    {
        _watched.Update("Production", "Web team", false, Now);
        _context.Watch = Watch();

        Assert.Equal(ServiceWatchResult.Blocked, await CheckAsync());

        Assert.Empty(_context.Asked);
        Assert.Equal(ServiceWatchResult.Blocked, _context.Watch.LastResult);
        Assert.Equal(1, _unitOfWork.CommitCount);
    }

    private ServiceWatch Watch() => new(_watched.Id, _second.Id, _context.User, Now);

    private static ManagedServer Server(string name) =>
        new(ManagedServerId.New(), new ServerName(name), "Production", "Web team", true, Now.AddDays(-9));

    private Task SaveAsync(ManagedServer watched, ManagedServer second, DateTimeOffset? expected) =>
        new SaveServiceWatchHandler(_context, _context, _audits, _unitOfWork, _context, _context)
            .HandleAsync(new SaveServiceWatchCommand(watched.Id, second.Id, expected), CancellationToken.None);

    private Task<ServiceWatchResult?> CheckAsync() =>
        new CheckServiceWatchHandler(_context, _context, _context, _audits, _unitOfWork, _context)
            .HandleAsync(CancellationToken.None);

    private sealed class FakeContext :
        IServiceWatchRepository,
        IManagedServerRepository,
        IWatchedServiceReader,
        IWorkerCoordinationClock,
        ICurrentUser
    {
        public DateTimeOffset Now { get; set; } = ServiceWatchTests.Now;
        public UserIdentity User { get; } = new("sid:S-1-5-21-1001-1002-1003-1004");
        public ServiceWatch? Watch { get; set; }
        public List<ManagedServer> Servers { get; } = [];
        public List<string> Asked { get; } = [];
        public WatchedServiceReading Reading { get; set; } = new(ServiceWatchResult.Stopped);

        public Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken) => Task.FromResult(Now);

        public Task<WatchedServiceReading> ReadAsync(ServerName server, CancellationToken cancellationToken)
        {
            Asked.Add(server.Value);
            return Task.FromResult(Reading);
        }

        public Task<ServiceWatch?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Watch);

        public Task AddAsync(ServiceWatch watch, CancellationToken cancellationToken)
        {
            Assert.Null(Watch);
            Watch = watch;
            return Task.CompletedTask;
        }

        public Task UpdateAsync(ServiceWatch watch, CancellationToken cancellationToken)
        {
            Assert.NotNull(Watch);
            Watch = watch;
            return Task.CompletedTask;
        }

        public Task<ManagedServer?> GetByIdAsync(ManagedServerId id, CancellationToken cancellationToken) =>
            Task.FromResult(Servers.SingleOrDefault(server => server.Id == id));

        public Task<IReadOnlyList<ManagedServer>> ListByNameAsync(
            IReadOnlyCollection<ServerName> names,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<EnabledServer>> ListEnabledAsync(
            string? environment,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task AddAsync(ManagedServer server, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task UpdateAsync(ManagedServer server, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
