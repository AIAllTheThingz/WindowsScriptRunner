using System.Globalization;
using WindowsScriptRunner.Application.Servers;

namespace WindowsScriptRunner.UnitTests;

public sealed class ServerCollectionScheduleTests
{
    [Theory]
    [InlineData("08:00", "2026-12-24T07:59:59Z", null)]
    [InlineData("08:00", "2026-12-24T08:00:00Z", "2026-12-24")]
    [InlineData("08:00", "2026-12-24T12:00:00Z", "2026-12-24")]
    [InlineData("08:00", "2026-12-24T12:00:01Z", null)]
    [InlineData("08:00", "2026-12-24T03:00:00-06:00", "2026-12-24")]
    [InlineData("22:00", "2026-12-24T22:00:00Z", "2026-12-24")]
    [InlineData("22:00", "2026-12-25T01:59:00Z", "2026-12-24")]
    [InlineData("22:00", "2026-12-25T02:00:01Z", null)]
    [InlineData("22:00", "2027-01-01T00:30:00Z", "2026-12-31")]
    [InlineData("00:00", "2026-12-24T00:00:00Z", "2026-12-24")]
    [InlineData("00:00", "2026-12-23T23:59:59Z", null)]
    public void ANightIsDueForFourHoursAfterItsStart(string start, string now, string? expected)
    {
        var night = RequestNightlyServerCollectionHandler.FindDueNight(
            TimeOnly.Parse(start, CultureInfo.InvariantCulture),
            TimeZoneInfo.Utc,
            DateTimeOffset.Parse(now, CultureInfo.InvariantCulture));

        Assert.Equal(expected, night?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    [Theory]
    // 02:00 in winter and in summer.
    [InlineData("02:00", "2026-12-24T07:59:59Z", null)]
    [InlineData("02:00", "2026-12-24T08:00:00Z", "2026-12-24")]
    [InlineData("02:00", "2027-07-01T06:59:59Z", null)]
    [InlineData("02:00", "2027-07-01T07:00:00Z", "2027-07-01")]
    // The night belongs to the local date, not to the UTC date.
    [InlineData("23:30", "2026-12-25T05:30:00Z", "2026-12-24")]
    [InlineData("23:30", "2026-12-25T06:30:00Z", "2026-12-24")]
    // On 14 March 2027 the clock goes from 02:00 to 03:00, so the run starts at 03:00.
    [InlineData("02:00", "2027-03-14T07:59:59Z", null)]
    [InlineData("02:00", "2027-03-14T08:00:00Z", "2027-03-14")]
    [InlineData("02:00", "2027-03-14T12:00:01Z", null)]
    // On 7 November 2027 the hour from 01:00 to 02:00 comes twice. The run starts in the second one.
    [InlineData("01:30", "2027-11-07T06:30:00Z", null)]
    [InlineData("01:30", "2027-11-07T07:30:00Z", "2027-11-07")]
    [InlineData("01:30", "2027-11-07T11:30:01Z", null)]
    [InlineData("02:00", "2027-11-07T08:00:00Z", "2027-11-07")]
    public void TheStartIsLocalTimeAllYear(string start, string now, string? expected)
    {
        var night = RequestNightlyServerCollectionHandler.FindDueNight(
            TimeOnly.Parse(start, CultureInfo.InvariantCulture),
            TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time"),
            DateTimeOffset.Parse(now, CultureInfo.InvariantCulture));

        Assert.Equal(expected, night?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheRunOfANightHasTheSameIdentifierOnEveryWorker()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // Thailand counts years from another date, and a Worker host may use any culture.
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");

            Assert.Equal(
                Guid.Parse("20261224-0000-4000-8000-000000000000"),
                RequestNightlyServerCollectionHandler.RunIdFor(new DateOnly(2026, 12, 24)));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }
}
