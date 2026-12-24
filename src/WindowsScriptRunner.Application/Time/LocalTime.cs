using System.Globalization;

namespace WindowsScriptRunner.Application.Time;

/// <summary>Stored times are UTC. People read them in the configured time zone.</summary>
public static class LocalTime
{
    public static string Format(this TimeZoneInfo timeZone, DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, timeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>"Central Time" for the Windows zone "Central Standard Time", which also covers its daylight time.</summary>
    public static string Describe(this TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        return timeZone.Id.Replace(" Standard Time", " Time", StringComparison.Ordinal);
    }
}
