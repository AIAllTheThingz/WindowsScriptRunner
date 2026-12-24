using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Infrastructure;
using WindowsScriptRunner.Worker;

namespace WindowsScriptRunner.WorkerTests;

public sealed class ServerCollectionScheduleServiceTests
{
    private readonly RecordingLogger<ServerCollectionScheduleService> _logger = new();

    [Theory]
    [InlineData(true, null, 0)]
    [InlineData(false, "02:00", 90)]
    public async Task NothingRunsUnlessItIsConfiguredAndThePackageIsEnabled(bool enabled, string? start, int retentionDays)
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var service = Service(provider, enabled, start, retentionDays);

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(_logger.Messages);
    }

    [Fact]
    public async Task AFailedStepIsLoggedAndTriedAgain()
    {
        // Without registered handlers, both steps fail every minute.
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var service = Service(provider, enabled: true, "02:00", retentionDays: 90);

        await service.StartAsync(CancellationToken.None);
        for (var wait = 0; wait < 500 && Warnings() < 4; wait++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(4, Warnings());
        Assert.False(service.ExecuteTask!.IsCompleted);
        await service.StopAsync(CancellationToken.None);
        Assert.Equal(4, Warnings());
    }

    [Theory]
    [InlineData("02:00", 0)]
    [InlineData(null, 90)]
    [InlineData("02:00", 90)]
    public async Task EachPartRunsEveryMinuteWithItsOwnSetting(string? start, int retentionDays)
    {
        // 09:00 UTC is 03:00 in Central Time, so the run of this night is due. It exists already, so nothing is requested.
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
        var runId = Guid.Parse("20261224-0000-4000-8000-000000000000");
        IReadOnlyList<ServerCollectionRunResponse> runs = [new(runId, "schedule", clock.UtcNow, 1, 1, 1)];
        var asked = new ConcurrentQueue<object?>();
        var reader = Fake.Of<IPortalOverviewReader>(arguments =>
        {
            asked.Enqueue(arguments[1]);
            return Task.FromResult(runs);
        });
        var repository = Fake.Of<IServerCollectionRepository>(arguments =>
        {
            asked.Enqueue(arguments[0]);
            return Task.FromResult(0);
        });
        using var provider = new ServiceCollection()
            .AddSingleton(new RequestNightlyServerCollectionHandler(null!, reader, clock))
            .AddSingleton(new DeleteOldServerCollectionsHandler(repository, null!, null!, clock, null!))
            .BuildServiceProvider();
        using var service = Service(provider, enabled: true, start, retentionDays);
        List<object?> expected = [];
        for (var minute = 0; minute < 2; minute++)
        {
            expected.AddRange(start is null ? [] : [runId]);
            expected.AddRange(retentionDays == 0 ? [] : [new DateTimeOffset(2026, 9, 25, 0, 0, 0, TimeSpan.Zero)]);
        }

        await service.StartAsync(CancellationToken.None);
        for (var wait = 0; wait < 500 && asked.Count < expected.Count; wait++)
        {
            await Task.Delay(10);
        }

        await service.StopAsync(CancellationToken.None);
        Assert.Equal(expected, asked);
        Assert.Equal(0, Warnings());
    }

    [Theory]
    [InlineData("", "0", null, 0)]
    [InlineData("02:00", "90", "02:00", 90)]
    [InlineData("23:30", "3650", "23:30", 3650)]
    public void SettingsAreReadFromTheWorkerConfiguration(string start, string retention, string? expectedStart, int days)
    {
        using var provider = Worker(start, retention);

        var options = provider.GetRequiredService<IOptions<RemoteServerInventoryPackageOptions>>().Value;

        Assert.Equal((expectedStart, days), (options.NightlyRunTime?.ToString("HH:mm"), options.RetentionDays));
    }

    [Theory]
    [InlineData("25:00", "0")]
    [InlineData("tonight", "0")]
    [InlineData("02:00", "-1")]
    [InlineData("02:00", "3651")]
    [InlineData("02:00", "many")]
    public void UnusableSettingsStopTheWorkerAtStartup(string start, string retention)
    {
        using var provider = Worker(start, retention);

        Assert.ThrowsAny<Exception>(() => provider.GetRequiredService<IStartupValidator>().Validate());
    }

    [Fact]
    public void TheReplacedUtcSettingStopsTheWorkerAtStartup()
    {
        using var provider = Worker("", "0", nightlyRunUtc: "08:00");

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains("NightlyRunTime", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Nowhere Standard Time")]
    public void AnUnknownTimeZoneStopsTheWorkerAtStartup(string? timeZone)
    {
        using var provider = Worker("02:00", "0", timeZone);

        // The host creates its services when it starts.
        Assert.ThrowsAny<Exception>(() => provider.GetServices<IHostedService>().ToArray());
    }

    [Fact]
    public void TheWorkerActsUnderASystemIdentity()
    {
        using var provider = Worker("02:00", "90");
        using var scope = provider.CreateScope();

        Assert.Equal(
            "system:server-collection-schedule",
            scope.ServiceProvider.GetRequiredService<ICurrentUser>().User.Value);
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<RequestNightlyServerCollectionHandler>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<DeleteOldServerCollectionsHandler>());
        Assert.Single(provider.GetServices<IHostedService>().OfType<ServerCollectionScheduleService>());
    }

    private int Warnings()
    {
        lock (_logger.Messages)
        {
            return _logger.Levels.Count(level => level == LogLevel.Warning);
        }
    }

    private ServerCollectionScheduleService Service(
        ServiceProvider provider,
        bool enabled,
        string? start,
        int retentionDays) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new AdvancingDelay(new MutableClock(DateTimeOffset.UnixEpoch), maximumCompletions: 2),
            Options.Create(new RemoteServerInventoryPackageOptions
            {
                Enabled = enabled,
                NightlyRunTime = start is null ? null : TimeOnly.ParseExact(start, "HH:mm"),
                RetentionDays = retentionDays,
            }),
            TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time"),
            _logger);

    /// <summary>The same registrations as the Worker's own Program.cs. Nothing connects to SQL Server.</summary>
    private static ServiceProvider Worker(
        string start,
        string retention,
        string? timeZone = "Central Standard Time",
        string? nightlyRunUtc = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WindowsScriptRunner"] = "Server=unused.invalid",
                ["Worker:NodeId"] = "46ca2650-e59f-49b9-8b87-092f33d2de8e",
                ["Worker:Name"] = "schedule-tests",
                ["TimeZone"] = timeZone,
                ["Automation:RemoteServerInventory:NightlyRunTime"] = start,
                ["Automation:RemoteServerInventory:NightlyRunUtc"] = nightlyRunUtc,
                ["Automation:RemoteServerInventory:RetentionDays"] = retention,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(Environments.Production));
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddProductionAutomation(configuration);
        services.AddWorkerServices(configuration);
        return services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>Answers every method of an interface with one function, for an interface of which one method is used.</summary>
    public class Fake : DispatchProxy
    {
        private Func<object?[], object?> _answer = _ => null;

        public static T Of<T>(Func<object?[], object?> answer)
            where T : class
        {
            var fake = Create<T, Fake>();
            ((Fake)(object)fake)._answer = answer;
            return fake;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => _answer(args!);
    }
}
