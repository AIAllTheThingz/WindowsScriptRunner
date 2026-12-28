using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.UnitTests;

public sealed class ServiceWatchReportParserTests
{
    private const string Valid =
        """{"schemaVersion":"1.0","computerName":"web01.contoso.com","serviceName":"WsrDummy","state":"Running","processCreatedUtc":"2026-12-26T12:34:56.1234560Z"}""";

    [Fact]
    public void AValidAnswerIsRead()
    {
        var running = Parse(Valid + "\r\n");
        var stopped = Parse(Without("Stopped"));
        var unknown = Parse(Without("Unknown"));

        Assert.True(running.IsRunning);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 26, 12, 34, 56, TimeSpan.Zero).AddTicks(1_234_560),
            running.ProcessCreatedUtc);
        Assert.Equal((false, null), (stopped.IsRunning, stopped.ProcessCreatedUtc));
        Assert.Equal((null, null), (unknown.IsRunning, unknown.ProcessCreatedUtc));
    }

    [Theory]
    [InlineData("web01.contoso.com", "web02.contoso.com")]
    [InlineData("WsrDummy", "Spooler")]
    [InlineData("WsrDummy", "wsrdummy")]
    [InlineData("\"1.0\"", "\"1.1\"")]
    [InlineData("\"schemaVersion\":\"1.0\",", "")]
    [InlineData("\"state\":\"Running\"", "\"state\":\"Running\",\"state\":\"Running\"")]
    [InlineData("\"state\":\"Running\"", "\"state\":\"Running\",\"extra\":1")]
    [InlineData("\"Running\"", "\"running\"")]
    [InlineData("\"Running\"", "\"Paused\"")]
    [InlineData("\"Running\"", "true")]
    [InlineData("\"Running\"", "{}")]
    [InlineData("\"Running\"", "\"Stopped\"")]
    [InlineData("\"Running\"", "\"Unknown\"")]
    [InlineData("\"2026-12-26T12:34:56.1234560Z\"", "null")]
    [InlineData("56.1234560Z", "56Z")]
    [InlineData("56.1234560Z", "56.1234560")]
    [InlineData("56.1234560Z", "56.1234560+01:00")]
    [InlineData("2026-12-26", "2026-02-30")]
    [InlineData("0Z\"}", "0Z\"}{}")]
    public void AnUnexpectedAnswerIsRejected(string original, string replacement)
    {
        Assert.Contains(original, Valid, StringComparison.Ordinal);

        Assert.Throws<LocalHostInventoryReportValidationException>(
            () => Parse(Valid.Replace(original, replacement, StringComparison.Ordinal)));
    }

    [Fact]
    public void ErrorOutputIsRejected() =>
        Assert.Throws<LocalHostInventoryReportValidationException>(() => Parse(Valid, "warning"));

    private static string Without(string state) =>
        Valid
            .Replace("Running", state, StringComparison.Ordinal)
            .Replace("\"2026-12-26T12:34:56.1234560Z\"", "null", StringComparison.Ordinal);

    private static ValidatedServiceState Parse(string output, string error = "")
    {
        var started = new DateTimeOffset(2026, 12, 26, 13, 0, 0, TimeSpan.Zero);
        return ServiceWatchReportParser.Parse(
            new(Guid.NewGuid(), started, started.AddSeconds(2), 0, output, error, false, false, true),
            "WEB01.contoso.com",
            "WsrDummy");
    }
}
