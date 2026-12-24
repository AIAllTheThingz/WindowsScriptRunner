<#
.SYNOPSIS
Removes the Windows Script Runner inventory endpoint and its module from this server.
.DESCRIPTION
Restarts the Windows Remote Management service and ends its open sessions. Running it again changes nothing.
.EXAMPLE
.\Unregister-WsrInventoryEndpoint.ps1 -ExpectedMachineGuid <guid>
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)]
    [string]$ExpectedMachineGuid
)

Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot '..\common\DeploymentAssertions.ps1')

$endpointName = 'WindowsScriptRunner.Inventory'
$destination = Join-Path $env:ProgramFiles "WindowsPowerShell\Modules\$endpointName"

Assert-WindowsDeploymentHost
Assert-NativeWindowsPowerShell51
Assert-DeploymentTargetMachine $ExpectedMachineGuid
Assert-DeploymentAdministrator

$registered = Test-Path -LiteralPath "WSMan:\localhost\Plugin\$endpointName"
$status = 'NotRegistered'
if ($registered -or (Test-Path -LiteralPath $destination)) {
    $status = 'WhatIf'
    if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, 'Remove the inventory endpoint and restart Windows Remote Management')) {
        if ($registered) {
            Unregister-PSSessionConfiguration -Name $endpointName -Force -WarningAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $destination) {
            Remove-Item -LiteralPath $destination -Recurse -Force
        }
        $status = 'Removed'
    }
    elseif (-not $WhatIfPreference) {
        $status = 'Declined'
    }
}

[pscustomobject]@{
    Server = $env:COMPUTERNAME
    Endpoint = $endpointName
    Status = $status
}
