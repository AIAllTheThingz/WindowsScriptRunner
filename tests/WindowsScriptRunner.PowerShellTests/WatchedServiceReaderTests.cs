using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.PowerShell;

namespace WindowsScriptRunner.PowerShellTests;

public sealed class WatchedServiceReaderTests : IReviewedPowerShellArtifactFactory, IPowerShellExecutionBoundary
{
    private const string Running =
        """{"schemaVersion":"1.0","computerName":"web01.contoso.com","serviceName":"WsrDummy","state":"Running","processCreatedUtc":"2026-12-26T12:34:56.1234560Z"}""";

    private readonly List<PowerShellExecutionRequest> _requests = [];
    private readonly List<ReviewedPowerShellArtifact> _resolved = [];
    private PowerShellTerminationReason _reason = PowerShellTerminationReason.Exited;
    private int? _exitCode = 0;
    private string _output = Running;
    private Exception? _error;

    [Fact]
    public async Task TheReviewedScriptIsAskedAboutOneServer()
    {
        var reading = await ReadAsync();

        Assert.Equal(ServiceWatchResult.Running, reading.Result);
        Assert.Equal(DateTimeOffset.Parse("2026-12-26T12:34:56.1234560Z", null), reading.ProcessCreatedUtc);
        var request = Assert.Single(_requests);
        Assert.Equal(WatchedServiceReader.Artifact.Sha256, request.Script.Sha256);
        Assert.Equal(("ServerName", "web01.contoso.com"), Assert.Single(request.Arguments.Select(item => (item.Name, item.Value))));
        // Shorter than the minute between two checks.
        Assert.Equal(TimeSpan.FromSeconds(30), request.Timeout);
    }

    [Theory]
    [InlineData("Stopped", ServiceWatchResult.Stopped)]
    [InlineData("Unknown", ServiceWatchResult.Unknown)]
    [InlineData("Running", ServiceWatchResult.InvalidAnswer)]
    public async Task AStateWithoutACreationTimeIsRead(string state, ServiceWatchResult expected)
    {
        _output = Running
            .Replace("Running", state, StringComparison.Ordinal)
            .Replace("\"2026-12-26T12:34:56.1234560Z\"", "null", StringComparison.Ordinal);

        Assert.Equal(new WatchedServiceReading(expected), await ReadAsync());
    }

    [Theory]
    [InlineData(10, ServiceWatchResult.Unreachable)]
    [InlineData(11, ServiceWatchResult.AccessDenied)]
    [InlineData(12, ServiceWatchResult.InvalidAnswer)]
    [InlineData(13, ServiceWatchResult.EndpointMissing)]
    [InlineData(1, ServiceWatchResult.Failed)]
    public async Task AnExitCodeTellsWhyThereIsNoAnswer(int exitCode, ServiceWatchResult expected)
    {
        // The output still says Running, and must not be believed.
        _exitCode = exitCode;

        Assert.Equal(new WatchedServiceReading(expected), await ReadAsync());
    }

    [Theory]
    [InlineData(PowerShellTerminationReason.TimedOut)]
    [InlineData(PowerShellTerminationReason.OutputLimitExceeded)]
    public async Task AStoppedScriptHasNoAnswer(PowerShellTerminationReason reason)
    {
        _reason = reason;

        Assert.Equal(new WatchedServiceReading(ServiceWatchResult.Failed), await ReadAsync());
    }

    [Fact]
    public async Task PowerShellThatDoesNotRunIsAFailedCheck()
    {
        _error = new PowerShellRuntimeNotFoundException("PowerShell 7 was not found.");
        Assert.Equal(new WatchedServiceReading(ServiceWatchResult.Failed), await ReadAsync());

        // A Worker that stops did not fail.
        _error = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => ReadAsync());
    }

    [Theory]
    [InlineData("web01.fabrikam.com")]
    [InlineData("web01.notcontoso.com")]
    public async Task AServerOutsideTheAllowedDomainsIsNotAsked(string server)
    {
        Assert.Equal(new WatchedServiceReading(ServiceWatchResult.Blocked), await ReadAsync(server));

        Assert.Empty(_requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheScriptIsCheckedAtStartupOnlyWhenTheWatchIsOn(bool watchService)
    {
        var service = new RemoteServerInventoryPackageStartupService(
            null!, // Used only to register the package.
            this,
            Options.Create(new RemoteServerInventoryPackageOptions { WatchService = watchService }),
            NullLogger<RemoteServerInventoryPackageStartupService>.Instance);

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(watchService, _resolved.Contains(WatchedServiceReader.Artifact));
    }

    TrustedPowerShellScript IReviewedPowerShellArtifactFactory.Resolve(ReviewedPowerShellArtifact artifact)
    {
        _resolved.Add(artifact);
        return new(artifact.ArtifactName, @"C:\unused.ps1", artifact.Sha256, artifact.AllowedParameterNames);
    }

    Task<PowerShellExecutionResult> IPowerShellExecutionBoundary.ExecuteAsync(
        PowerShellExecutionRequest request,
        CancellationToken cancellationToken)
    {
        _requests.Add(request);
        if (_error is not null)
        {
            throw _error;
        }

        var started = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        return Task.FromResult(new PowerShellExecutionResult(
            request.ExecutionId,
            new PowerShellRuntimeInfo("omitted", new Version(7, 4), "Core", "Win32NT", "Windows", "X64", false),
            started,
            started.AddSeconds(1),
            TimeSpan.FromSeconds(1),
            _exitCode,
            _output,
            string.Empty,
            _output.Length,
            0,
            false,
            false,
            _reason));
    }

    private Task<WatchedServiceReading> ReadAsync(string server = "web01.contoso.com") =>
        new WatchedServiceReader(
            this,
            this,
            Options.Create(new RemoteServerInventoryPackageOptions { AllowedDomainSuffixes = { "Contoso.com" } }),
            NullLogger<WatchedServiceReader>.Instance)
            .ReadAsync(new ServerName(server), CancellationToken.None);
}
