using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Infrastructure;
using WindowsScriptRunner.Worker;
using Fake = WindowsScriptRunner.WorkerTests.ServerCollectionScheduleServiceTests.Fake;

namespace WindowsScriptRunner.WorkerTests;

public sealed class PatchBaselineFeedServiceTests
{
    private const string November = "https://api.msrc.microsoft.com/cvrf/v3.0/cvrf/2026-Nov";
    private const string December = "https://api.msrc.microsoft.com/cvrf/v3.0/cvrf/2026-Dec";
    private const string Month =
        """
        {
          "ProductTree": { "FullProductName": [{ "ProductID": "1", "Value": "Windows Server 2022" }] },
          "Vulnerability": [{
            "Remediations": [{ "SubType": "Security Update", "FixedBuild": "10.0.20348.5870", "ProductID": ["1"] }],
            "RevisionHistory": [{ "Date": "2026-11-10T08:00:00" }]
          }]
        }
        """;

    private readonly RecordingLogger<PatchBaselineFeedService> _logger = new();
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly ConcurrentQueue<object?> _saved = new();
    private readonly MutableClock _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task NothingIsReadUnlessItIsConfiguredAndThePackageIsEnabled(bool enabled, bool update)
    {
        await RunAsync(_ => (HttpStatusCode.OK, Month), enabled, update);

        Assert.Empty(_requests);
        Assert.Empty(_logger.Messages);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task TheMonthBeforeAndThisMonthAreReadOnceADay(HttpStatusCode thisMonth)
    {
        await RunAsync(url => url == December ? (thisMonth, Month) : (HttpStatusCode.OK, Month));

        Assert.Equal([November, December, November, December], _requests);
        Assert.Equal(2, _saved.Count);
        Assert.All(_saved, saved => Assert.Equal(5870, Assert.IsType<PatchBaseline>(saved).Revision));
        Assert.Equal(TimeSpan.FromDays(1), _clock.UtcNow - _clock.InitialUtc);
        Assert.DoesNotContain(LogLevel.Warning, _logger.Levels);
    }

    [Theory]
    [InlineData(November, HttpStatusCode.NotFound, Month)]
    [InlineData(December, HttpStatusCode.InternalServerError, Month)]
    [InlineData(December, HttpStatusCode.Redirect, Month)]
    [InlineData(December, HttpStatusCode.OK, "<html>sign in</html>")]
    public async Task AFailureSavesNothingAndIsTriedAgainInAnHour(string failing, HttpStatusCode status, string body)
    {
        await RunAsync(url => url == failing ? (status, body) : (HttpStatusCode.OK, Month));

        Assert.Empty(_saved);
        Assert.Equal(TimeSpan.FromHours(1), _clock.UtcNow - _clock.InitialUtc);
        Assert.Equal(2, _logger.Levels.Count(level => level == LogLevel.Warning));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", true)]
    public void TheWorkerReadsTheSettingAndFollowsNoRedirect(string? setting, bool expected)
    {
        // The same registrations as the Worker's own Program.cs. Nothing connects to SQL Server or the internet.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WindowsScriptRunner"] = "Server=unused.invalid",
                ["Worker:NodeId"] = "46ca2650-e59f-49b9-8b87-092f33d2de8e",
                ["Worker:Name"] = "feed-tests",
                ["TimeZone"] = "Central Standard Time",
                ["Automation:RemoteServerInventory:UpdateBaselinesFromMicrosoft"] = setting,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(Environments.Production));
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddProductionAutomation(configuration);
        services.AddWorkerServices(configuration);
        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.Equal(
            expected,
            provider.GetRequiredService<IOptions<RemoteServerInventoryPackageOptions>>().Value.UpdateBaselinesFromMicrosoft);
        Assert.Single(provider.GetServices<IHostedService>().OfType<PatchBaselineFeedService>());
        Assert.False(Assert.IsType<SocketsHttpHandler>(provider.GetRequiredService<HttpMessageHandler>()).AllowAutoRedirect);
    }

    /// <summary>Runs the service through its first wait and its second attempt.</summary>
    private async Task RunAsync(
        Func<string, (HttpStatusCode Status, string Body)> answer,
        bool enabled = true,
        bool update = true)
    {
        // The database never has the baseline, so every successful attempt adds it.
        var repository = Fake.Of<IPatchBaselineRepository>(arguments =>
        {
            if (arguments[0] is int)
            {
                return Task.FromResult<PatchBaseline?>(null);
            }

            _saved.Enqueue(arguments[0]);
            return Task.CompletedTask;
        });
        using var provider = new ServiceCollection()
            .AddSingleton<IWorkerCoordinationClock>(_clock)
            .AddSingleton(new ApplyUpdateFeedHandler(
                repository,
                Fake.Of<IAuditWriter>(_ => Task.CompletedTask),
                Fake.Of<IUnitOfWork>(_ => Task.CompletedTask),
                _clock))
            .BuildServiceProvider();
        using var handler = new FakeFeed(url =>
        {
            _requests.Enqueue(url);
            return answer(url);
        });
        using var service = new PatchBaselineFeedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new AdvancingDelay(_clock, maximumCompletions: 1),
            Options.Create(new RemoteServerInventoryPackageOptions
            {
                Enabled = enabled,
                UpdateBaselinesFromMicrosoft = update,
            }),
            handler,
            _logger);

        await service.StartAsync(CancellationToken.None);
        for (var wait = 0; wait < 500 && !service.ExecuteTask!.IsCompleted && Attempts() < 2; wait++)
        {
            await Task.Delay(10);
        }

        await service.StopAsync(CancellationToken.None);
    }

    private int Attempts()
    {
        lock (_logger.Messages)
        {
            return _logger.Messages.Count;
        }
    }

    private sealed class FakeFeed(Func<string, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Assert.Equal("application/json", request.Headers.Accept.ToString());
            var (status, body) = answer(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
