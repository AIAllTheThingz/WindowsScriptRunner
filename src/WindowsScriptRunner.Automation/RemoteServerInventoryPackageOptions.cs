using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.Automation;

public sealed class RemoteServerInventoryPackageOptions
{
    public const string SectionName = "Automation:RemoteServerInventory";

    public bool Enabled { get; set; }

    public bool RegisterOnStartup { get; set; }

    /// <summary>
    /// The Worker connects only to servers under these DNS suffixes, whatever the database or the portal asks for.
    /// </summary>
    public IList<string> AllowedDomainSuffixes { get; } = [];

    /// <summary>
    /// When the nightly run for every enabled server starts, in the Worker's TimeZone setting, such as 02:00. Empty
    /// means no nightly run.
    /// </summary>
    public TimeOnly? NightlyRunTime { get; set; }

    /// <summary>How many days finished collections stay in the database. 0 keeps them all.</summary>
    public int RetentionDays { get; set; }

    /// <summary>Whether the Worker sets the patch baselines from Microsoft's update feed, over the internet.</summary>
    public bool UpdateBaselinesFromMicrosoft { get; set; }

    /// <summary>Whether the Worker checks the service of the service watch rule once a minute.</summary>
    public bool WatchService { get; set; }

    internal bool Allows(ServerName server) =>
        AllowedDomainSuffixes.Any(suffix => server.Value.EndsWith($".{suffix}", StringComparison.OrdinalIgnoreCase));
}
