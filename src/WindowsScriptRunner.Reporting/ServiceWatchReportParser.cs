using System.Globalization;
using System.Text.Json;
using static WindowsScriptRunner.Reporting.LocalHostInventoryReportParser;
using static WindowsScriptRunner.Reporting.RemoteServerInventoryReportParser;

namespace WindowsScriptRunner.Reporting;

/// <summary>
/// The state of the watched service. <c>IsRunning</c> is null when the server itself could not tell, and only a running
/// service has a <c>ProcessCreatedUtc</c>.
/// </summary>
public sealed record ValidatedServiceState
{
    internal ValidatedServiceState(bool? isRunning, DateTimeOffset? processCreatedUtc)
    {
        IsRunning = isRunning;
        ProcessCreatedUtc = processCreatedUtc;
    }

    public bool? IsRunning { get; }
    public DateTimeOffset? ProcessCreatedUtc { get; }
}

/// <summary>
/// Reads the one JSON document the watched server returned. The server may be compromised, so anything unexpected is
/// rejected.
/// </summary>
public static class ServiceWatchReportParser
{
    public static ValidatedServiceState Parse(
        LocalHostInventoryProcessResult result,
        string expectedServerName,
        string expectedServiceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedServerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedServiceName);
        var utf8 = ReadDocument(result);
        try
        {
            return ParseDocument(utf8, expectedServerName, expectedServiceName);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException reports text that is not valid Unicode.
            throw Invalid("The service state is not valid strict JSON.", exception);
        }
    }

    private static ValidatedServiceState ParseDocument(
        ReadOnlySpan<byte> utf8,
        string expectedServerName,
        string expectedServiceName)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 1 });
        RequireRead(ref reader, JsonTokenType.StartObject);
        var properties = new HashSet<string>(StringComparer.Ordinal);
        string? schemaVersion = null;
        string? computerName = null;
        string? serviceName = null;
        string? state = null;
        string? processCreatedUtc = null;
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
                case "serviceName":
                    serviceName = ReadRequiredString(ref reader, propertyName);
                    break;
                case "state":
                    state = ReadRequiredString(ref reader, propertyName);
                    break;
                case "processCreatedUtc":
                    processCreatedUtc = ReadOptionalString(ref reader, propertyName);
                    break;
                default:
                    throw Invalid("The service state contains an unexpected property.");
            }
        }

        if (reader.Read())
        {
            throw Invalid("The service state contains trailing content.");
        }

        RequireExactProperties(
            properties, "schemaVersion", "computerName", "serviceName", "state", "processCreatedUtc");
        if (schemaVersion != "1.0" ||
            !string.Equals(computerName, expectedServerName, StringComparison.OrdinalIgnoreCase) ||
            serviceName != expectedServiceName)
        {
            throw Invalid("The answer has another version, or is not about the requested server and service.");
        }

        return (state, processCreatedUtc) switch
        {
            ("Running", not null) => new ValidatedServiceState(true, ReadTime(processCreatedUtc)),
            ("Stopped", null) => new ValidatedServiceState(false, null),
            ("Unknown", null) => new ValidatedServiceState(null, null),
            _ => throw Invalid("The service state is not supported, or does not match the creation time."),
        };
    }

    // The value only identifies one start, so it is not compared with a clock.
    private static DateTimeOffset ReadTime(string text) =>
        DateTimeOffset.TryParseExact(
            text,
            "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var value)
            ? value
            : throw Invalid("The creation time of the process is malformed.");
}
