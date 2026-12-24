using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.UnitTests;

public sealed class ServerListTests
{
    private const string Header = "Name,Environment,Owner,Enabled\n";
    private static readonly DateTimeOffset Time = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeServerRepository _servers = new();
    private readonly FakeAuditWriter _audits = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FixedContext _context = new();

    [Theory]
    [InlineData(" WEB01.Contoso.com ", "web01.contoso.com")]
    [InlineData("3d-print.corp.contoso.com", "3d-print.corp.contoso.com")]
    public void ServerNamesAreFullDnsNamesInLowerCase(string value, string expected) =>
        Assert.Equal(expected, new ServerName(value).Value);

    [Theory]
    [InlineData("")]
    [InlineData("web01")]
    [InlineData("10.0.0.5")]
    [InlineData("::1")]
    [InlineData("web01.contoso.com.")]
    [InlineData("web01..contoso.com")]
    [InlineData("-web01.contoso.com")]
    [InlineData("web01-.contoso.com")]
    [InlineData("web 01.contoso.com")]
    [InlineData("web01.contoso.com:5985")]
    [InlineData("web01.contoso.com/path")]
    [InlineData("user@web01.contoso.com")]
    [InlineData("web01.contoso.com;whoami")]
    [InlineData("web01.contoso.com\nweb02.contoso.com")]
    [InlineData("wéb01.contoso.com")]
    public void ServerNamesRejectAnythingElse(string value) =>
        Assert.Throws<DomainValidationException>(() => new ServerName(value));

    [Fact]
    public void ServerNamesEnforceDnsLengths()
    {
        var label = new string('a', 63);
        Assert.Equal(253, new ServerName($"{label}.{label}.{label}.{label[..61]}").Value.Length);
        Assert.Throws<DomainValidationException>(() => new ServerName($"{label}.{label}.{label}.{label[..62]}"));
        Assert.Throws<DomainValidationException>(() => new ServerName($"{label}a.contoso.com"));
    }

    [Fact]
    public async Task ImportAddsUpdatesAndKeepsServersAndAuditsOnlyChanges()
    {
        var changed = Server("web01.contoso.com", "Test");
        var same = Server("web02.contoso.com", "Production");
        var omitted = Server("web03.contoso.com", "Production");
        _servers.Items.AddRange([changed, same, omitted]);

        var result = await ImportAsync(
            Header +
            "WEB01.contoso.com,Production,Web team,false\n" +
            "\n" +
            "web02.contoso.com,Production,Web team,TRUE\n" +
            "sql01.contoso.com,Production,\"Data, reporting\",TRUE\n" +
            ",,,\n");

        Assert.Equal((1, 1, 1), (result.Added, result.Updated, result.Unchanged));
        Assert.Empty(result.Errors);
        Assert.Equal(("Production", false), (changed.Environment, changed.IsEnabled));
        Assert.Equal(Time, same.UpdatedUtc);
        Assert.True(omitted.IsEnabled);
        Assert.Equal("Data, reporting", _servers.Items.Single(server => server.Name.Value == "sql01.contoso.com").Owner);
        Assert.Equal(1, _unitOfWork.CommitCount);
        Assert.Equal(["ServerUpdated", "ServerAdded"], _audits.Events.Select(item => item.EventType));
        var update = _audits.Events[0];
        Assert.Equal(changed.Id.ToString(), update.EntityId);
        Assert.Equal(_context.User, update.Actor);
        Assert.Equal("Test", update.Properties["PreviousEnvironment"]);
        Assert.Equal("Production", update.Properties["Environment"]);
        Assert.Equal("True", update.Properties["PreviousEnabled"]);
        Assert.DoesNotContain("PreviousOwner", update.Properties.Keys);
    }

    [Theory]
    [InlineData("", "The first row must be")]
    [InlineData("Name;Environment;Owner;Enabled\n", "The first row must be")]
    [InlineData(Header + "web01,Production,Web team,TRUE\n", "Row 2: Server name must be a full DNS name")]
    [InlineData(Header + "web01.contoso.com,,Web team,TRUE\n", "Row 2: Environment is required")]
    [InlineData(Header + "web01.contoso.com,Production,,TRUE\n", "Row 2: Owner is required")]
    [InlineData(Header + "web01.contoso.com,Production,Web team,yes\n", "Row 2: Enabled must be TRUE or FALSE")]
    [InlineData(Header + "web01.contoso.com,Production,Web team\n", "Row 2: Expected 4 columns but found 3")]
    [InlineData(Header + "a.contoso.com,P,T,TRUE\nA.contoso.com,P,T,TRUE\n", "Row 3: a.contoso.com is listed twice")]
    [InlineData(Header + "\"web01.contoso.com\"x,P,T,TRUE\n", "Row 2: The quotation marks")]
    [InlineData(Header + "\"web01.contoso.com,P,T,TRUE\n", "Row 2: The quotation marks")]
    [InlineData(Header, "The first row must be")]
    [InlineData(Header + "\n,,,\nweb01,P,T,TRUE\n", "Row 4: Server name")]
    public async Task ImportWithAnyProblemSavesNothing(string csv, string expected)
    {
        var result = await ImportAsync(csv);

        Assert.StartsWith(expected, Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.Empty(_servers.Items);
        Assert.Empty(_audits.Events);
        Assert.Equal(0, _unitOfWork.CommitCount);
    }

    [Fact]
    public async Task ImportReportsEveryBadRowAndLimitsTheNumberOfServers()
    {
        var problems = await ImportAsync(Header + "bad,P,T,TRUE\ngood.contoso.com,P,T,TRUE\nworse,P,T,TRUE\n");
        var full = Header + string.Concat(Enumerable.Range(1, 2_000).Select(number => $"s{number}.contoso.com,P,T,TRUE\n"));

        Assert.Equal(["Row 2", "Row 4"], problems.Errors.Select(error => error.Split(':')[0]));
        Assert.Contains("at most 2000", Assert.Single((await ImportAsync(full + "extra.contoso.com,P,T,TRUE\n")).Errors), StringComparison.Ordinal);
        Assert.Equal(2_000, (await ImportAsync(full)).Added);
        Assert.Equal(2_001, (await ImportAsync(Header + string.Concat(Enumerable.Repeat("\"a\n", 100_000)))).Errors.Count);
    }

    [Fact]
    public async Task UpdateRejectsAStaleEditAndIgnoresAnUnchangedOne()
    {
        var server = Server("web01.contoso.com", "Test");
        _servers.Items.Add(server);
        var handler = new UpdateServerHandler(_servers, _audits, _unitOfWork, _context, _context);
        Task EditAsync(DateTimeOffset expected, string environment) => handler.HandleAsync(
            new UpdateServerCommand(server.Id, expected, environment, "Web team", true),
            CancellationToken.None);

        await EditAsync(Time, "Test");
        Assert.Equal(0, _unitOfWork.CommitCount);

        await EditAsync(Time, "Production");
        await Assert.ThrowsAsync<ApplicationConflictException>(() => EditAsync(Time, "Test"));

        Assert.Equal("Production", server.Environment);
        Assert.Equal(1, _unitOfWork.CommitCount);
        Assert.Single(_audits.Events);
    }

    private Task<ImportServersResult> ImportAsync(string csv) =>
        new ImportServersHandler(_servers, _audits, _unitOfWork, _context, _context)
            .HandleAsync(new ImportServersCommand(new StringReader(csv)), CancellationToken.None);

    private static ManagedServer Server(string name, string environment) =>
        new(ManagedServerId.New(), new ServerName(name), environment, "Web team", true, Time);

    private sealed class FixedContext : IWorkerCoordinationClock, ICurrentUser
    {
        public UserIdentity User { get; } = new("sid:S-1-5-21-1001-1002-1003-1004");

        public Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Time.AddHours(1));
    }

    private sealed class FakeServerRepository : IManagedServerRepository
    {
        public List<ManagedServer> Items { get; } = [];

        public Task<ManagedServer?> GetByIdAsync(ManagedServerId id, CancellationToken cancellationToken) =>
            Task.FromResult(Items.SingleOrDefault(server => server.Id == id));

        public Task<IReadOnlyList<ManagedServer>> ListByNameAsync(
            IReadOnlyCollection<ServerName> names,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ManagedServer>>(Items.Where(server => names.Contains(server.Name)).ToArray());

        public Task<IReadOnlyList<EnabledServer>> ListEnabledAsync(
            string? environment,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task AddAsync(ManagedServer server, CancellationToken cancellationToken)
        {
            Items.Add(server);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(ManagedServer server, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
