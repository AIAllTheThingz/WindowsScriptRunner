# No Set-StrictMode or Export-ModuleMember: the endpoint session does not have them, and one error while loading
# stops the whole session. The manifest names the exported function.
function Get-WsrWatchedService {
    <#
    .SYNOPSIS
    Returns one JSON document with the state of the dummy service and the time when its process was created.
    .DESCRIPTION
    Takes no input and changes nothing. It must work for a member of the local Users group. The fields are the
    contract checked by ServiceWatchReportParser in the Worker; change both together.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()

    $ErrorActionPreference = 'Stop'
    $serviceName = 'WsrDummy'
    # Unknown means that the service is not installed, is just starting or stopping, or that its process has ended
    # between the two readings. The Worker never takes that for a start or a stop.
    $state = 'Unknown'
    $processCreatedUtc = $null
    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$serviceName'" -Property State, ProcessId
    if ($service.State -eq 'Stopped') {
        $state = 'Stopped'
    }
    elseif ($service.State -eq 'Running') {
        $process = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$($service.ProcessId)" -Property CreationDate
        if ($process.CreationDate) {
            $state = 'Running'
            # Not cut to seconds: two starts can be less than a second apart.
            $processCreatedUtc = $process.CreationDate.ToUniversalTime().ToString(
                'yyyy-MM-ddTHH:mm:ss.fffffffZ', [System.Globalization.CultureInfo]::InvariantCulture)
        }
    }

    $network = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties()
    [ordered]@{
        schemaVersion = '1.0'
        computerName = ('{0}.{1}' -f $network.HostName, $network.DomainName).ToLowerInvariant()
        serviceName = $serviceName
        state = $state
        processCreatedUtc = $processCreatedUtc
    } | ConvertTo-Json -Compress
}
