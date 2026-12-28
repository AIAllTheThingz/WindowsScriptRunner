using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.PowerShell;

namespace WindowsScriptRunner.PowerShellTests;

[Collection(PowerShellIntegrationCollection.Name)]
public sealed class ReviewedPackageIntegrationTests(
    PowerShellIntegrationFixture fixture)
{
    private const string ServiceWatchScript = "windows.service-watch/1.0.0/Read-WatchedService.ps1";

    [Fact]
    public async Task ReviewedLocalHostInventoryProducesOneBoundedVersionedJsonDocument()
    {
        var result = await ExecuteAsync(
            LocalHostInventoryPackageMetadata.RelativeScriptPath,
            factory =>
            {
                var definition = LocalHostInventoryPackageMetadata.CreateDefinition(DateTimeOffset.UtcNow);
                return new LocalHostInventoryArtifactCatalog(factory).Resolve(
                    definition,
                    Assert.Single(definition.Versions));
            });

        Assert.Equal(PowerShellTerminationReason.Exited, result.TerminationReason);
        Assert.Equal(0, result.ExitCode);
        Assert.InRange(result.StandardOutputBytes, 1, 4096);
        Assert.False(result.StandardOutputTruncated);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var rootElement = document.RootElement;
        Assert.Equal(JsonValueKind.Object, rootElement.ValueKind);
        Assert.Equal(
            ["schemaVersion", "computerName", "os", "powerShell", "collectedUtc"],
            rootElement.EnumerateObject()
                .Select(property => property.Name)
                .ToArray());
        Assert.Equal("1.0", rootElement.GetProperty("schemaVersion").GetString());
        Assert.False(
            string.IsNullOrWhiteSpace(
                rootElement.GetProperty("computerName").GetString()));
        Assert.Equal(
            ["description", "version", "architecture"],
            rootElement.GetProperty("os")
                .EnumerateObject()
                .Select(property => property.Name)
                .ToArray());
        Assert.Equal(
            ["version"],
            rootElement.GetProperty("powerShell")
                .EnumerateObject()
                .Select(property => property.Name)
                .ToArray());
        Assert.True(
            DateTimeOffset.TryParse(
                rootElement.GetProperty("collectedUtc").GetString(),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out _));
    }

    [Fact]
    public async Task RemotePackagesReportAServerThatCannotBeReached()
    {
        foreach (var artifact in new[] { RemoteServerInventoryJobWorkHandler.Artifact, WatchedServiceReader.Artifact })
        {
            var result = await ExecuteAsync(
                artifact.RelativePath,
                factory => factory.Resolve(artifact),
                new PowerShellArgument(
                    "ServerName",
                    "server01.windows-script-runner.invalid",
                    PowerShellArgumentSensitivity.NonSensitive));

            Assert.Equal(PowerShellTerminationReason.Exited, result.TerminationReason);
            Assert.Equal(10, result.ExitCode);
            Assert.Empty(result.StandardOutput);
        }
    }

    [Theory]
    [InlineData(RemoteServerInventoryPackage.RelativeScriptPath)]
    [InlineData(ServiceWatchScript)]
    public async Task RemotePackagesPrintTheAnswerWithoutLettingTheServerChooseItsFormat(string script)
    {
        // A string keeps the type names and properties that the server gives it, and PowerShell formats by type name.
        var (exitCode, output) = await RunRemotePackageAsync(script, """
            $answer = [psobject]::new('{"schemaVersion":"1.0"}')
            $answer.PSObject.TypeNames.Insert(0, 'System.Management.Automation.ErrorRecord')
            $answer | Add-Member FullyQualifiedErrorId 'chosen-by-server'
            $answer | Add-Member Exception ([pscustomobject]@{ Message = 'chosen-by-server' })
            $answer | Add-Member CategoryInfo ([pscustomobject]@{ Category = 'NotSpecified' })
            $answer
            """);

        Assert.Equal("""{"schemaVersion":"1.0"}""", output.TrimEnd());
        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData(5, "Access is denied.", 11)]
    [InlineData(1326, "The user name or password is incorrect.", 11)]
    [InlineData(-2144108387, "The error 0x80090322 occurred while using Kerberos authentication.", 11)]
    [InlineData(-2144108485, "Cannot find the session configuration.", 13)]
    [InlineData(0, "The received data exceeds the allowed maximum.", 12)]
    [InlineData(-2144108250, "Something else.", 1)]
    public async Task RemotePackagesTellConnectionErrorsApart(int errorCode, string message, int expectedExitCode)
    {
        foreach (var script in new[] { RemoteServerInventoryPackage.RelativeScriptPath, ServiceWatchScript })
        {
            var (exitCode, output) = await RunRemotePackageAsync(script, $"""
                $failure = [System.Management.Automation.Remoting.PSRemotingTransportException]::new('{message}')
                $failure.ErrorCode = {errorCode}
                throw $failure
                """);

            Assert.Equal(expectedExitCode, exitCode);
            Assert.Empty(output);
        }
    }

    /// <summary>Runs the real script with only <c>Invoke-Command</c> replaced.</summary>
    private async Task<(int ExitCode, string Output)> RunRemotePackageAsync(string script, string invokeCommandBody)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 5985);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            // WinRM already listens there, which is all the script checks before it connects.
        }

        var scriptPath = Path.Combine(AppContext.BaseDirectory, "automation", script);
        var start = new ProcessStartInfo(fixture.Runtime.ExecutablePath)
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
        {
            "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
            $"function Invoke-Command {{ {invokeCommandBody} }}\n& '{scriptPath}' -ServerName 127.0.0.1; exit $LASTEXITCODE",
        })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, output);
    }

    private async Task<PowerShellExecutionResult> ExecuteAsync(
        string relativeScriptPath,
        Func<IReviewedPowerShellArtifactFactory, TrustedPowerShellScript> resolve,
        params PowerShellArgument[] arguments)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "WindowsScriptRunner.PackageTests",
            Guid.NewGuid().ToString("N"));
        var allowedRoot = Path.Combine(root, "allowed");
        var workingRoot = Path.Combine(root, "working");
        var scriptPath = Path.Combine(allowedRoot, relativeScriptPath);
        Directory.CreateDirectory(Path.GetDirectoryName(scriptPath)!);
        Directory.CreateDirectory(workingRoot);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "automation", relativeScriptPath), scriptPath);

        try
        {
            var options = PowerShellIntegrationFixture.CreateOptions(
                allowedRoot,
                workingRoot);
            options.MaximumTimeoutSeconds = 60;
            var wrappedOptions = Options.Create(options);
            var trustValidator = new PowerShellScriptTrustValidator(wrappedOptions);
            var trusted = resolve(new ReviewedPowerShellArtifactFactory(
                wrappedOptions,
                trustValidator));
            var boundary = new PowerShellExecutionBoundary(
                wrappedOptions,
                new FixedRuntimeLocator(fixture.Runtime),
                trustValidator,
                new PowerShellArgumentValidator(),
                new ExecutionWorkingDirectory(
                    wrappedOptions,
                    NullLogger<ExecutionWorkingDirectory>.Instance),
                new ProcessTreeController(
                    NullLogger<ProcessTreeController>.Instance),
                NullLogger<PowerShellExecutionBoundary>.Instance);

            return await boundary.ExecuteAsync(
                new PowerShellExecutionRequest(
                    PowerShellExecutionId.New(),
                    trusted,
                    arguments,
                    TimeSpan.FromMinutes(1)),
                CancellationToken.None);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
