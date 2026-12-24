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
}
