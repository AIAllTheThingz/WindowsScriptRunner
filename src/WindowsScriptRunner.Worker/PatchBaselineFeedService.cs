using System.Globalization;
using System.Net;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;

namespace WindowsScriptRunner.Worker;

/// <summary>
/// Sets the patch baselines from Microsoft's public update feed once a day, when it is configured. This is the only
/// connection to the internet. The requests contain nothing but the month.
/// </summary>
public sealed class PatchBaselineFeedService(
    IServiceScopeFactory scopeFactory,
    IWorkerDelay delay,
    IOptions<RemoteServerInventoryPackageOptions> options,
    HttpMessageHandler httpHandler,
    ILogger<PatchBaselineFeedService> logger) : BackgroundService
{
    // The largest month of 2026 has 33 MB.
    private const int MaximumMonthBytes = 128 * 1024 * 1024;

    private static readonly Uri Feed = new("https://api.msrc.microsoft.com/cvrf/v3.0/cvrf/");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !options.Value.UpdateBaselinesFromMicrosoft)
        {
            return;
        }

        using var client = new HttpClient(httpHandler, disposeHandler: false)
        {
            BaseAddress = Feed,
            MaxResponseContentBufferSize = MaximumMonthBytes,
            Timeout = TimeSpan.FromMinutes(5),
        };
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = TimeSpan.FromDays(1);
            try
            {
                await UpdateAsync(client, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // No failure here may stop the Worker from running jobs.
                wait = TimeSpan.FromHours(1);
                logger.LogWarning(
                    exception,
                    "The patch baselines were not updated from Microsoft's feed and stay as they are. It is tried again in an hour.");
            }

            await delay.DelayAsync(wait, stoppingToken);
        }
    }

    private async Task UpdateAsync(HttpClient client, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var now = await scope.ServiceProvider
            .GetRequiredService<IWorkerCoordinationClock>()
            .GetUtcNowAsync(cancellationToken);
        List<byte[]> months = [];
        foreach (var month in new[] { now.AddMonths(-1), now })
        {
            using var response = await client.GetAsync(
                month.ToString("yyyy-MMM", CultureInfo.InvariantCulture),
                cancellationToken);
            // Microsoft publishes a month on its second Tuesday. Until then only the month before exists.
            if (month == now && response.StatusCode == HttpStatusCode.NotFound)
            {
                continue;
            }

            response.EnsureSuccessStatusCode();
            months.Add(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        }

        var changed = await scope.ServiceProvider
            .GetRequiredService<ApplyUpdateFeedHandler>()
            .HandleAsync(months, cancellationToken);
        logger.LogInformation("Microsoft's update feed was read; {Changed} patch baselines changed.", changed);
    }
}
