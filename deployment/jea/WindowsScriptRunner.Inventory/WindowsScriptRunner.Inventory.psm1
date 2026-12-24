# No Set-StrictMode or Export-ModuleMember: the endpoint session does not have them, and one error while loading
# stops the whole session. The manifest names the exported function.
function Get-WsrServerInventory {
    <#
    .SYNOPSIS
    Returns one JSON document that describes this server's Windows version, last update and restart state.
    .DESCRIPTION
    Takes no input and changes nothing. It must work for a member of the local Users group. The fields are the
    contract checked by RemoteServerInventoryReportParser in the Worker; change both together.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()

    $ErrorActionPreference = 'Stop'
    $invariant = [System.Globalization.CultureInfo]::InvariantCulture
    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $windows = $machine.OpenSubKey('SOFTWARE\Microsoft\Windows NT\CurrentVersion')
        try {
            $osName = [string]$windows.GetValue('ProductName')
            $osEdition = [string]$windows.GetValue('EditionID')
            $build = [int]$windows.GetValue('CurrentBuildNumber')
            $revision = [int]$windows.GetValue('UBR')
        }
        finally {
            $windows.Dispose()
        }

        $restartPending = $false
        foreach ($path in @(
                'SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending',
                'SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')) {
            $key = $machine.OpenSubKey($path)
            if ($null -ne $key) {
                $key.Dispose()
                $restartPending = $true
            }
        }
    }
    finally {
        $machine.Dispose()
    }

    # The provider returns month/day/year text whatever the server's language is. Other forms are ignored.
    $lastUpdateDate = $null
    foreach ($update in Get-CimInstance -ClassName Win32_QuickFixEngineering -Property InstalledOn) {
        $installed = [datetime]::MinValue
        $text = [string]$update.CimInstanceProperties['InstalledOn'].Value
        if ([datetime]::TryParseExact($text, 'M/d/yyyy', $invariant, 'None', [ref]$installed)) {
            $date = $installed.ToString('yyyy-MM-dd', $invariant)
            if ([string]::CompareOrdinal($date, $lastUpdateDate) -gt 0) {
                $lastUpdateDate = $date
            }
        }
    }

    $lastStart = (Get-CimInstance -ClassName Win32_OperatingSystem -Property LastBootUpTime).LastBootUpTime
    $network = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties()
    [ordered]@{
        schemaVersion = '1.0'
        computerName = ('{0}.{1}' -f $network.HostName, $network.DomainName).ToLowerInvariant()
        osName = $osName
        osEdition = $osEdition
        build = $build
        revision = $revision
        lastUpdateDate = $lastUpdateDate
        lastStartUtc = $lastStart.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', $invariant)
        restartPending = $restartPending
    } | ConvertTo-Json -Compress
}
