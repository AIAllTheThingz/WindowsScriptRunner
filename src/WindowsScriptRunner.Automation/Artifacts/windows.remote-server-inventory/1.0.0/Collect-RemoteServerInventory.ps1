[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ServerName
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# RemoteServerInventoryJobWorkHandler gives these exit codes their meaning.
$unreachable = 10
$accessDenied = 11
$invalidAnswer = 12
$endpointMissing = 13

$client = [System.Net.Sockets.TcpClient]::new()
try {
    $reachable = $client.ConnectAsync($ServerName, 5985).Wait([timespan]::FromSeconds(10))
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

# Kerberos only, no redirection, and small limits because the answering server is not trusted. The timeouts stay
# below the 60 seconds of one job, so that a slow server still gets a reason.
$connection = @{
    ComputerName = $ServerName
    ConfigurationName = 'WindowsScriptRunner.Inventory'
    Authentication = 'Kerberos'
    SessionOption = New-PSSessionOption -NoMachineProfile -MaximumRedirection 0 -OpenTimeout 20000 `
        -OperationTimeout 20000 -CancelTimeout 5000 -MaxConnectionRetryCount 1 `
        -MaximumReceivedObjectSize 65536 -MaximumReceivedDataSizePerCommand 262144
}
try {
    $answer = @(Invoke-Command @connection -ScriptBlock { Get-WsrServerInventory } 3>$null 4>$null 5>$null 6>$null)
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
