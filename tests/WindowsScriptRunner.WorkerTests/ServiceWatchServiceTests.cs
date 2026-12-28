using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Exceptions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Infrastructure;
using WindowsScriptRunner.Worker;
using Fake = WindowsScriptRunner.WorkerTests.ServerCollectionScheduleServiceTests.Fake;

namespace WindowsScriptRunner.WorkerTests;

public sealed class ServiceWatchServiceTests
{
    private readonly RecordingLogger<ServiceWatchService> _logger = new();
    private readonly MutableClock _clock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
    private int _checks;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task NothingIsCheckedUnlessItIsConfiguredAndThePackageIsEnabled(bool enabled, bool watch)
    {
        await RunAsync(1, () => ServiceWatchResult.Running, enabled, watch);

        Assert.Equal(0, _checks);
        Assert.Empty(_logger.Messages);
    }

    [Fact]
    public async Task TheServiceIsCheckedEveryMinuteAndOnlyAChangeIsLogged()
    {
        await RunAsync(4, () => _checks < 3 ? ServiceWatchResult.Unreachable : ServiceWatchResult.Stopped);

        Assert.Equal(4, _checks);
        Assert.Equal(TimeSpan.FromMinutes(4), _clock.UtcNow - _clock.InitialUtc);
        Assert.Equal([LogLevel.Information, LogLevel.Warning, LogLevel.Information], _logger.Levels);
        Assert.Contains("Unreachable", _logger.Messages[1], StringComparison.Ordinal);
        Assert.Contains("Stopped", _logger.Messages[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedOrOvertakenCheckIsLoggedAndTriedAgain()
    {
        await RunAsync(
            3,
            () => _checks switch
            {
                1 => throw new ApplicationConflictException("Another Worker was faster."),
                2 => throw new InvalidOperationException("The database is not there."),
                _ => ServiceWatchResult.Stopped,
            },
            delays: 4);

        Assert.Equal(3, _checks);
        // Half a minute more after the conflict, so that two Workers do not stay in step.
        Assert.Equal(TimeSpan.FromMinutes(3.5), _clock.UtcNow - _clock.InitialUtc);
        Assert.Equal(
            [LogLevel.Information, LogLevel.Information, LogLevel.Warning, LogLevel.Information],
            _logger.Levels);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", true)]
    public void TheWorkerReadsTheSetting(string? setting, bool expected)
    {
        // The same registrations as the Worker's own Program.cs. Nothing connects to SQL Server or another server.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WindowsScriptRunner"] = "Server=unused.invalid",
                ["Worker:NodeId"] = "46ca2650-e59f-49b9-8b87-092f33d2de8e",
                ["Worker:Name"] = "watch-tests",
                ["TimeZone"] = "Central Standard Time",
                ["PowerShellExecution:AllowedScriptRoot"] = Path.Combine(AppContext.BaseDirectory, "automation"),
                ["PowerShellExecution:WorkingRoot"] = Path.Combine(AppContext.BaseDirectory, "working"),
                ["Automation:RemoteServerInventory:Enabled"] = "true",
                ["Automation:RemoteServerInventory:AllowedDomainSuffixes:0"] = "contoso.com",
                ["Automation:RemoteServerInventory:WatchService"] = setting,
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
        using var scope = provider.CreateScope();

        Assert.Equal(
            expected,
            provider.GetRequiredService<IOptions<RemoteServerInventoryPackageOptions>>().Value.WatchService);
        Assert.Single(provider.GetServices<IHostedService>().OfType<ServiceWatchService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<CheckServiceWatchHandler>());
    }

    private async Task RunAsync(
        int checks,
        Func<ServiceWatchResult> answer,
        bool enabled = true,
        bool watch = true,
        int? delays = null)
    {
        var server = new ManagedServer(
            ManagedServerId.New(), new ServerName("web01.contoso.com"), "Production", "Web team", true, _clock.UtcNow);
        var rule = new ServiceWatch(server.Id, ManagedServerId.New(), new UserIdentity("test"), _clock.UtcNow);
        using var provider = new ServiceCollection()
            .AddScoped(_ => new CheckServiceWatchHandler(
                Fake.Of<IServiceWatchRepository>(arguments =>
                    arguments.Length == 1 ? Task.FromResult<ServiceWatch?>(rule) : Task.CompletedTask),
                Fake.Of<IManagedServerRepository>(_ => Task.FromResult<ManagedServer?>(server)),
                Fake.Of<IWatchedServiceReader>(_ =>
                {
                    _checks++;
                    return Task.FromResult(new WatchedServiceReading(answer()));
                }),
                Fake.Of<IAuditWriter>(_ => Task.CompletedTask),
                Fake.Of<IUnitOfWork>(_ => Task.CompletedTask),
                _clock))
            .BuildServiceProvider();
        var delay = new AdvancingDelay(_clock, delays ?? checks);
        using var service = new ServiceWatchService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            delay,
            Options.Create(new RemoteServerInventoryPackageOptions { Enabled = enabled, WatchService = watch }),
            _logger);

        await service.StartAsync(CancellationToken.None);
        for (var wait = 0; wait < 500 && !service.ExecuteTask!.IsCompleted && Volatile.Read(ref _checks) < checks; wait++)
        {
            await Task.Delay(10);
        }

        // Stopping waits for the check that is running.
        await service.StopAsync(CancellationToken.None);
    }
}
