using System.Globalization;
using System.Text.Json;
using static WindowsScriptRunner.Reporting.LocalHostInventoryReportParser;

namespace WindowsScriptRunner.Reporting;

public sealed record ValidatedServerInventory
{
    internal ValidatedServerInventory(
        string osName,
        string osEdition,
        int build,
        int revision,
        DateOnly? lastUpdateDate,
        DateTimeOffset lastStartUtc,
        bool restartPending)
    {
        OsName = osName;
        OsEdition = osEdition;
        Build = build;
        Revision = revision;
        LastUpdateDate = lastUpdateDate;
        LastStartUtc = lastStartUtc;
        RestartPending = restartPending;
    }

    public string OsName { get; }
    public string OsEdition { get; }
    public int Build { get; }
    public int Revision { get; }
    public DateOnly? LastUpdateDate { get; }
    public DateTimeOffset LastStartUtc { get; }
    public bool RestartPending { get; }
}

/// <summary>
/// Reads the one JSON document a server returned. The server may be compromised, so anything unexpected is rejected.
/// </summary>
public static class RemoteServerInventoryReportParser
{
    public const int MaximumOsNameLength = 128;
    public const int MaximumOsEditionLength = 64;
    public const int MaximumBuildNumber = 999_999;

    private static readonly DateTimeOffset EarliestDate = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // Kerberos already limits how far two clocks may differ, but an update date has no time zone.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromDays(1);

    public static ValidatedServerInventory Parse(
        LocalHostInventoryProcessResult result,
        string expectedServerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedServerName);
        var utf8 = ReadDocument(result);
        try
        {
            return ParseDocument(utf8, expectedServerName, result.CompletedUtc + ClockTolerance);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException reports text that is not valid Unicode.
            throw Invalid("Inventory output is not valid strict JSON.", exception);
        }
    }

    private static ValidatedServerInventory ParseDocument(
        ReadOnlySpan<byte> utf8,
        string expectedServerName,
        DateTimeOffset latestDate)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 1 });
        RequireRead(ref reader, JsonTokenType.StartObject);
        var properties = new HashSet<string>(StringComparer.Ordinal);
        string? schemaVersion = null;
        string? computerName = null;
        string? osName = null;
        string? osEdition = null;
        var build = 0;
        var revision = 0;
        string? lastUpdateDate = null;
        string? lastStartUtc = null;
        var restartPending = false;
        while (ReadPropertyNameOrEnd(ref reader, properties, out var propertyName))
        {
            switch (propertyName)
            {
                case "schemaVersion":
                    schemaVersion = ReadRequiredString(ref reader, propertyName);
                    break;
                case "computerName":
                    computerName = ReadRequiredString(ref reader, propertyName);
                    break;
                case "osName":
                    osName = ReadRequiredString(ref reader, propertyName);
                    break;
                case "osEdition":
                    osEdition = ReadRequiredString(ref reader, propertyName);
                    break;
                case "build":
                    build = ReadNumber(ref reader, propertyName, minimum: 1);
                    break;
                case "revision":
                    revision = ReadNumber(ref reader, propertyName, minimum: 0);
                    break;
                case "lastUpdateDate":
                    lastUpdateDate = ReadOptionalString(ref reader, propertyName);
                    break;
                case "lastStartUtc":
                    lastStartUtc = ReadRequiredString(ref reader, propertyName);
                    break;
                case "restartPending":
                    restartPending = ReadBoolean(ref reader, propertyName);
                    break;
                default:
                    throw Invalid("Inventory output contains an unexpected property.");
            }
        }

        if (reader.Read())
        {
            throw Invalid("Inventory output contains trailing content.");
        }

        RequireExactProperties(
            properties,
            "schemaVersion",
            "computerName",
            "osName",
            "osEdition",
            "build",
            "revision",
            "lastUpdateDate",
            "lastStartUtc",
            "restartPending");
        if (schemaVersion != "1.0")
        {
            throw Invalid("Inventory schema version is unsupported.");
        }

        if (!string.Equals(computerName, expectedServerName, StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("The inventory was not returned by the requested server.");
        }

        return new ValidatedServerInventory(
            ValidateText(osName, "OS name", MaximumOsNameLength),
            ValidateText(osEdition, "OS edition", MaximumOsEditionLength),
            build,
            revision,
            lastUpdateDate is null
                ? null
                : DateOnly.FromDateTime(ReadDate(lastUpdateDate, "yyyy-MM-dd", latestDate).UtcDateTime),
            ReadDate(
                lastStartUtc ?? throw Invalid("Inventory last start is missing."),
                "yyyy-MM-dd'T'HH:mm:ss'Z'",
                latestDate),
            restartPending);
    }

    private static int ReadNumber(ref Utf8JsonReader reader, string fieldName, int minimum) =>
        reader.Read() &&
        reader.TokenType == JsonTokenType.Number &&
        reader.TryGetInt32(out var value) &&
        value >= minimum &&
        value <= MaximumBuildNumber
            ? value
            : throw Invalid($"Inventory field '{fieldName}' must be a whole number in the supported range.");

    internal static string? ReadOptionalString(ref Utf8JsonReader reader, string fieldName) =>
        reader.Read() && reader.TokenType is JsonTokenType.String or JsonTokenType.Null
            ? reader.GetString()
            : throw Invalid($"Inventory field '{fieldName}' must be a string or null.");

    private static bool ReadBoolean(ref Utf8JsonReader reader, string fieldName) =>
        reader.Read() && reader.TokenType is JsonTokenType.True or JsonTokenType.False
            ? reader.GetBoolean()
            : throw Invalid($"Inventory field '{fieldName}' must be true or false.");

    private static DateTimeOffset ReadDate(string text, string format, DateTimeOffset latestDate) =>
        DateTimeOffset.TryParseExact(
            text,
            format,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var value) &&
        value >= EarliestDate &&
        value <= latestDate
            ? value
            : throw Invalid("An inventory date is malformed or outside the supported range.");
}
