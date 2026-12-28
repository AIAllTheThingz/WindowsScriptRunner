using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Queue;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.PowerShell;
using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.Automation;

public static class DependencyInjection
{
    public static IServiceCollection AddProductionAutomation(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(
            LocalHostInventoryPackageOptions.SectionName);
        services.AddOptions<LocalHostInventoryPackageOptions>()
            .Bind(section)
            .Validate(
                options => !options.RegisterOnStartup || options.Enabled,
                "Package registration requires package enablement.")
            .ValidateOnStart();
        var remoteSection = configuration.GetSection(RemoteServerInventoryPackageOptions.SectionName);
        services.AddOptions<RemoteServerInventoryPackageOptions>()
            .Bind(remoteSection)
            .Validate(
                options => options.RetentionDays is >= 0 and <= 3650,
                "RetentionDays must be between 0, which keeps everything, and 3650.")
            // An ignored old setting would end the nightly runs without a word.
            .Validate(
                _ => string.IsNullOrEmpty(remoteSection["NightlyRunUtc"]),
                "NightlyRunUtc was replaced by NightlyRunTime, which is local time in the TimeZone setting.")
            .ValidateOnStart();

        var localEnabled = IsEnabled(section);
        var remoteEnabled = IsEnabled(remoteSection);
        if (!localEnabled && !remoteEnabled)
        {
            return services;
        }

        EnsureCompatiblePowerShellConfiguration(configuration);
        services.AddPowerShellExecutionBoundary(configuration);
        if (localEnabled)
        {
            services.AddSingleton<LocalHostInventoryArtifactCatalog>();
            services.AddSingleton<LocalHostInventoryReportParser>();
            services.AddSingleton<LocalHostInventoryPackageRegistrar>();
            services.AddSingleton<IJobWorkHandler, LocalHostInventoryJobWorkHandler>();
            services.AddHostedService<LocalHostInventoryPackageStartupService>();
        }

        if (remoteEnabled)
        {
            EnsureDomainSuffixes(remoteSection);
            services.AddSingleton<IJobWorkHandler, RemoteServerInventoryJobWorkHandler>();
            services.AddHostedService<RemoteServerInventoryPackageStartupService>();
            services.AddSingleton<IWatchedServiceReader, WatchedServiceReader>();
            services.AddTransient<CheckServiceWatchHandler>();
        }

        return services;
    }

    private static bool IsEnabled(IConfigurationSection section)
    {
        var enabled = ReadBoolean(section, nameof(LocalHostInventoryPackageOptions.Enabled));
        if (!enabled && ReadBoolean(section, nameof(LocalHostInventoryPackageOptions.RegisterOnStartup)))
        {
            throw new InvalidOperationException(
                "Package registration requires package enablement.");
        }

        return enabled;
    }

    private static void EnsureDomainSuffixes(IConfigurationSection section)
    {
        var suffixes = section
            .GetSection(nameof(RemoteServerInventoryPackageOptions.AllowedDomainSuffixes))
            .Get<string[]>() ?? [];
        try
        {
            // A suffix has the same form as a server name: at least two labels, no wildcard and no leading period.
            if (suffixes.Length > 0 && suffixes.All(suffix =>
                string.Equals(new ServerName(suffix).Value, suffix, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
        }
        catch (DomainValidationException)
        {
        }

        throw new InvalidOperationException(
            $"'{section.Path}:{nameof(RemoteServerInventoryPackageOptions.AllowedDomainSuffixes)}' must list at least " +
            "one full DNS domain, such as corp.contoso.com.");
    }

    private static bool ReadBoolean(IConfigurationSection section, string key)
    {
        var value = section[key];
        if (value is null)
        {
            return false;
        }

        return bool.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException(
                $"Configuration value '{section.Path}:{key}' must be true or false.");
    }

    private static void EnsureCompatiblePowerShellConfiguration(
        IConfiguration configuration)
    {
        var defaults = new PowerShellExecutionOptions();
        var configuredValue = configuration[
            $"{PowerShellExecutionOptions.SectionName}:{nameof(PowerShellExecutionOptions.MinimumVersion)}"]
            ?? defaults.MinimumVersion;
        if (!Version.TryParse(configuredValue, out var configuredMinimum) ||
            !Version.TryParse(
                LocalHostInventoryPackageMetadata.MinimumPowerShellVersion,
                out var packageMinimum) ||
            configuredMinimum < packageMinimum)
        {
            throw new InvalidOperationException(
                "The enabled automation package requires a compatible minimum PowerShell version.");
        }

        var maximumTimeoutValue = configuration[
            $"{PowerShellExecutionOptions.SectionName}:{nameof(PowerShellExecutionOptions.MaximumTimeoutSeconds)}"]
            ?? defaults.MaximumTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        if (!int.TryParse(
                maximumTimeoutValue,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var maximumTimeoutSeconds) ||
            maximumTimeoutSeconds <
                LocalHostInventoryPackageMetadata.DefaultTimeoutMinutes * 60)
        {
            throw new InvalidOperationException(
                "The enabled automation package requires a compatible maximum execution timeout.");
        }
    }
}
