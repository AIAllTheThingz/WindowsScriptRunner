using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.Domain.Servers;

public sealed class ManagedServer
{
    public ManagedServer(
        ManagedServerId id,
        ServerName name,
        string environment,
        string owner,
        bool isEnabled,
        DateTimeOffset createdUtc)
    {
        Id = id ?? throw new DomainValidationException("Server identifier is required.");
        Name = name ?? throw new DomainValidationException("Server name is required.");
        Environment = ValidateText(environment, nameof(Environment), 50);
        Owner = ValidateText(owner, nameof(Owner), 200);
        IsEnabled = isEnabled;
        CreatedUtc = createdUtc;
        UpdatedUtc = createdUtc;
    }

    public ManagedServerId Id { get; }
    public ServerName Name { get; }
    public string Environment { get; private set; }
    public string Owner { get; private set; }
    public bool IsEnabled { get; private set; }
    public DateTimeOffset CreatedUtc { get; }
    public DateTimeOffset UpdatedUtc { get; private set; }

    internal static ManagedServer Rehydrate(
        ManagedServerId id,
        ServerName name,
        string environment,
        string owner,
        bool isEnabled,
        DateTimeOffset createdUtc,
        DateTimeOffset updatedUtc) =>
        new(id, name, environment, owner, isEnabled, createdUtc)
        {
            UpdatedUtc = updatedUtc >= createdUtc
                ? updatedUtc
                : throw new DomainValidationException("Server update timestamp cannot precede creation."),
        };

    /// <summary>Returns false, and changes nothing, when every value already matches.</summary>
    public bool Update(string environment, string owner, bool isEnabled, DateTimeOffset updatedUtc)
    {
        environment = ValidateText(environment, nameof(Environment), 50);
        owner = ValidateText(owner, nameof(Owner), 200);
        if (environment == Environment && owner == Owner && isEnabled == IsEnabled)
        {
            return false;
        }

        if (updatedUtc < UpdatedUtc)
        {
            throw new DomainValidationException("Server update timestamps cannot move backward.");
        }

        Environment = environment;
        Owner = owner;
        IsEnabled = isEnabled;
        UpdatedUtc = updatedUtc;
        return true;
    }

    private static string ValidateText(string value, string fieldName, int maximumLength)
    {
        var normalized = Guard.RequiredTrimmed(value, fieldName, maximumLength);
        Guard.NoControlCharacters(normalized, fieldName);
        return normalized;
    }
}
