using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Servers;

namespace WindowsScriptRunner.Worker;

public static class WorkerServiceCollectionExtensions
{
    public static IServiceCollection AddWorkerServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services
            .AddOptions<WorkerOptions>()
            .Bind(configuration.GetSection(WorkerOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<WorkerOptions>, WorkerOptionsValidator>();
        services.AddSingleton<WorkerIdentity>();
        services.AddSingleton<WorkerRuntimeState>();
        services.AddSingleton<WorkerMetrics>();
        services.AddSingleton<IWorkerDelay, SystemWorkerDelay>();
        services.AddSingleton<IWorkerRandom, SystemWorkerRandom>();
        services.AddSingleton<JobWorkHandlerRegistry>();
        services.AddHostedService<WorkerRegistrationHostedService>();
        services.AddHostedService<WorkerHeartbeatService>();
        services.AddHostedService<JobQueueWorker>();
        services.AddHostedService<ExpiredLeaseRecoveryService>();
        services.AddSingleton<ICurrentUser, ServerCollectionScheduleUser>();
        // ServerCollectionScheduleService needs it when the host starts, so an unknown zone stops the Worker there.
        services.AddSingleton(_ => TimeZoneInfo.FindSystemTimeZoneById(configuration["TimeZone"] ?? string.Empty));
        services.AddTransient<RequestServerCollectionHandler>();
        services.AddTransient<RequestNightlyServerCollectionHandler>();
        services.AddTransient<DeleteOldServerCollectionsHandler>();
        services.AddHostedService<ServerCollectionScheduleService>();
        services.AddTransient<ApplyUpdateFeedHandler>();
        // Without redirects, the Worker connects to no other address than the one in PatchBaselineFeedService.
        services.AddSingleton<HttpMessageHandler>(_ => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddHostedService<PatchBaselineFeedService>();
        services.AddHostedService<ServiceWatchService>();
        return services;
    }
}
