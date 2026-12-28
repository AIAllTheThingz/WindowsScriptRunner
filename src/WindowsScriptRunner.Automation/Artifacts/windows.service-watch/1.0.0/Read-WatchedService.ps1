[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ServerName
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# WatchedServiceReader gives these exit codes their meaning.
$unreachable = 10
$accessDenied = 11
$invalidAnswer = 12
$endpointMissing = 13

$client = [System.Net.Sockets.TcpClient]::new()
try {
    $reachable = $client.ConnectAsync($ServerName, 5985).Wait([timespan]::FromSeconds(5))
}
catch {
    $reachable = $false
}
finally {
    $client.Dispose()
}
if (-not $reachable) {
    exit $unreachable
}

# Kerberos only, no redirection, and small limits because the answering server is not trusted. The Worker ends a check
# after 30 seconds. IdleTimeout then lets the server close the session after a minute instead of two hours; checks
# that hang would otherwise use up the sessions that one account may have there.
$connection = @{
    ComputerName = $ServerName
    ConfigurationName = 'WindowsScriptRunner.ServiceWatch'
    Authentication = 'Kerberos'
    SessionOption = New-PSSessionOption -NoMachineProfile -MaximumRedirection 0 -OpenTimeout 10000 `
        -OperationTimeout 10000 -CancelTimeout 2000 -IdleTimeout 60000 -MaxConnectionRetryCount 1 `
        -MaximumReceivedObjectSize 65536 -MaximumReceivedDataSizePerCommand 262144
}
try {
    $answer = @(Invoke-Command @connection -ScriptBlock { Get-WsrWatchedService } 3>$null 4>$null 5>$null 6>$null)
}
catch [System.Management.Automation.Remoting.PSRemotingTransportException] {
    # Access denied, no logon server, logon failure, and Kerberos failure. WinRM names the Kerberos error, which is
    # 0x8009xxxx, only in the text.
    $code = $_.Exception.ErrorCode
    if ($code -in 5, 1311, 1326, -2144108387 -or $_.Exception.Message -match '0x8009') {
        exit $accessDenied
    }
    if ($code -eq -2144108485) {
        exit $endpointMissing
    }
    # PowerShell itself stopped an answer over the size limits, so there is no WinRM code.
    if ($code -eq 0) {
        exit $invalidAnswer
    }
    exit 1
}
catch {
    exit $invalidAnswer
}

if ($answer.Count -ne 1 -or $answer[0] -isnot [string]) {
    exit $invalidAnswer
}
# Not the pipeline: it formats by type name, and the server can give its string any type name and properties.
[Console]::Out.WriteLine([string]$answer[0])
