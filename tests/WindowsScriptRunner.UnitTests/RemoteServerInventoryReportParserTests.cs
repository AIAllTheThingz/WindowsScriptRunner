using WindowsScriptRunner.Reporting;

namespace WindowsScriptRunner.UnitTests;

public sealed class RemoteServerInventoryReportParserTests
{
    private const string Server = "web01.contoso.com";
    private const string Valid =
        """{"schemaVersion":"1.0","computerName":"web01.contoso.com","osName":"Windows Server 2022 Standard","osEdition":"ServerStandard","build":20348,"revision":5622,"lastUpdateDate":"2026-12-09","lastStartUtc":"2026-12-22T08:15:30Z","restartPending":true}""";

    private static readonly DateTimeOffset Started = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AValidAnswerIsRead()
    {
        var inventory = RemoteServerInventoryReportParser.Parse(Result(Valid + "\r\n"), "WEB01.contoso.com");

        Assert.Equal("Windows Server 2022 Standard", inventory.OsName);
        Assert.Equal("ServerStandard", inventory.OsEdition);
        Assert.Equal((20348, 5622), (inventory.Build, inventory.Revision));
        Assert.Equal(new DateOnly(2026, 12, 9), inventory.LastUpdateDate);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 8, 15, 30, TimeSpan.Zero), inventory.LastStartUtc);
        Assert.True(inventory.RestartPending);
        Assert.Null(Parse(Valid.Replace("\"2026-12-09\"", "null", StringComparison.Ordinal)).LastUpdateDate);
    }

    [Theory]
    [InlineData("web01.contoso.com", "web02.contoso.com")]
    [InlineData("\"1.0\"", "\"1.1\"")]
    [InlineData("\"schemaVersion\":\"1.0\",", "")]
    [InlineData("\"restartPending\":true", "\"restartPending\":true,\"extra\":1")]
    [InlineData("\"restartPending\":true", "\"restartPending\":true,\"restartPending\":true")]
    [InlineData("\"restartPending\":true", "\"restartPending\":\"true\"")]
    [InlineData("\"restartPending\":true", "\"restartPending\":null")]
    [InlineData("\"restartPending\":true", "\"restartPending\":{}")]
    [InlineData("20348", "0")]
    [InlineData("20348", "20348.5")]
    [InlineData("20348", "\"20348\"")]
    [InlineData("5622", "-1")]
    [InlineData("5622", "1000000")]
    [InlineData("ServerStandard", "")]
    [InlineData("ServerStandard", "Server\\u0007")]
    [InlineData("ServerStandard", "Server\\ud800")]
    [InlineData("2026-12-09", "09/12/2026")]
    [InlineData("2026-12-09", "1999-12-31")]
    [InlineData("2026-12-09", "2027-01-15")]
    [InlineData("2026-12-22T08:15:30Z", "2026-12-22T08:15:30")]
    [InlineData("2026-12-22T08:15:30Z", "2026-12-26T08:15:30Z")]
    [InlineData("\"2026-12-22T08:15:30Z\"", "null")]
    [InlineData("true}", "true}{}")]
    public void AnUnexpectedAnswerIsRejected(string original, string replacement)
    {
        Assert.Contains(original, Valid, StringComparison.Ordinal);

        Assert.Throws<LocalHostInventoryReportValidationException>(
            () => Parse(Valid.Replace(original, replacement, StringComparison.Ordinal)));
    }

    [Fact]
    public void LongTextAndErrorOutputAreRejected()
    {
        Assert.Throws<LocalHostInventoryReportValidationException>(
            () => Parse(Valid.Replace("ServerStandard", new string('x', 65), StringComparison.Ordinal)));
        Assert.Throws<LocalHostInventoryReportValidationException>(
            () => Parse(Valid + new string(' ', 9_000)));
        Assert.Throws<LocalHostInventoryReportValidationException>(
            () => RemoteServerInventoryReportParser.Parse(Result(Valid, "warning"), Server));
    }

    private static ValidatedServerInventory Parse(string output) =>
        RemoteServerInventoryReportParser.Parse(Result(output), Server);

    private static LocalHostInventoryProcessResult Result(string output, string error = "") =>
        new(Guid.NewGuid(), Started, Started.AddSeconds(2), 0, output, error, false, false, true);
}
