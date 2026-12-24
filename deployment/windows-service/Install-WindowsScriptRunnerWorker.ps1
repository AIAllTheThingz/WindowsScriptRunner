[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)]
    [string]$PublishRoot,

    [Parameter(Mandatory)]
    [string]$ExpectedMachineGuid,

    [Parameter(Mandatory)]
    [string]$ServiceAccount,

    [string]$ServiceName = 'WindowsScriptRunner.Worker',
    [string]$DisplayName = 'Windows Script Runner Worker',
    [string]$Description = 'Durable Windows Script Runner queue worker.',
    [switch]$Upgrade,
    [switch]$Start
)

Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot '..\common\DeploymentAssertions.ps1')

Assert-WindowsDeploymentHost
Assert-DeploymentTargetMachine $ExpectedMachineGuid
if (-not $WhatIfPreference) {
    Assert-DeploymentAdministrator
}

$resolvedPublishRoot = Resolve-DeploymentAbsolutePath $PublishRoot 'PublishRoot'
Assert-DeploymentDirectory $resolvedPublishRoot 'PublishRoot'
$workerExecutable = Join-Path $resolvedPublishRoot 'WindowsScriptRunner.Worker.exe'
Assert-DeploymentFile $workerExecutable 'Worker executable'

if ([string]::IsNullOrWhiteSpace($ServiceName) -or
    $ServiceName -notmatch '^[A-Za-z0-9_.-]{1,80}$') {
    throw 'ServiceName must contain only letters, digits, dot, underscore, or hyphen.'
}

if ([string]::IsNullOrWhiteSpace($ServiceAccount) -or
    $ServiceAccount -match '[\r\n"]') {
    throw 'ServiceAccount must be a non-empty account name without control characters.'
}
$virtualServiceAccount = "NT SERVICE\$ServiceName"
$isVirtualServiceAccount = $ServiceAccount.Equals($virtualServiceAccount, [StringComparison]::OrdinalIgnoreCase)
$isGmsa = $ServiceAccount -match '^[^\\\s/"]+\\[^\\\s/"]+\$$'
if ($ServiceAccount -in @(
        'LocalSystem',
        'LocalService',
        'NetworkService',
        'NT AUTHORITY\LocalService',
        'NT AUTHORITY\NetworkService'
    ) -or (-not $isVirtualServiceAccount -and -not $isGmsa)) {
    throw "ServiceAccount must be the matching virtual account ('$virtualServiceAccount') or a validated gMSA ('DOMAIN\name$')."
}

$existingService = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"
if ($null -ne $existingService -and -not $Upgrade) {
    throw "Service '$ServiceName' already exists. Re-run with -Upgrade after reviewing the target executable."
}

Assert-DeploymentTreeTrusted $resolvedPublishRoot 'PublishRoot'

$quotedExecutable = '"{0}"' -f $workerExecutable
$serviceAction = if ($null -eq $existingService) { 'Create' } else { 'Update' }
$installed = $false
$verified = $false
$verification = $null

if ($PSCmdlet.ShouldProcess($ServiceName, "$serviceAction Windows Service using $workerExecutable")) {
    # The Worker logs under its application name, whatever ServiceName is, and may not register it itself.
    $eventSource = 'WindowsScriptRunner.Worker'
    $eventLog = [Diagnostics.EventLog]::LogNameFromSourceName($eventSource, '.')
    if (-not $eventLog) {
        [Diagnostics.EventLog]::CreateEventSource($eventSource, 'Application')
    }
    elseif ($eventLog -ne 'Application') {
        throw "Event source '$eventSource' is registered in the '$eventLog' log, not in Application. Remove it there, restart the computer, and run this script again."
    }

    if ($null -ne $existingService -and $existingService.State -eq 'Running') {
        Stop-Service -Name $ServiceName -Force
    }

    Protect-DeploymentTree $resolvedPublishRoot 'PublishRoot' (Resolve-DeploymentIdentitySid $ServiceAccount)

    # CIM instead of sc.exe: Windows PowerShell 5.1 cannot pass the quotes the executable path needs.
    # No StartPassword: Windows requires a null password for virtual accounts and gMSAs.
    $serviceSettings = @{
        DisplayName = $DisplayName
        PathName = $quotedExecutable
        ServiceType = [byte]16
        ErrorControl = [byte]1
        StartMode = 'Automatic'
        DesktopInteract = $false
        StartName = $ServiceAccount
    }
    $serviceResult = if ($null -eq $existingService) {
        Invoke-CimMethod -ClassName Win32_Service -MethodName Create -Arguments ($serviceSettings + @{ Name = $ServiceName })
    }
    else {
        Invoke-CimMethod -InputObject $existingService -MethodName Change -Arguments $serviceSettings
    }
    if ($serviceResult.ReturnValue -ne 0) {
        throw "$serviceAction of service '$ServiceName' failed with Win32_Service code $($serviceResult.ReturnValue)."
    }

    Invoke-DeploymentNativeCommand 'sc.exe' @('description', $ServiceName, $Description)
    Invoke-DeploymentNativeCommand 'sc.exe' @(
        'failure', $ServiceName,
        'reset=', '86400',
        'actions=', 'restart/60000/restart/60000/restart/60000'
    )

    if ($Start) {
        Start-Service -Name $ServiceName
    }

    $verification = & (Join-Path $PSScriptRoot 'Verify-WindowsScriptRunnerWorker.ps1') -PublishRoot $resolvedPublishRoot -ServiceName $ServiceName -ExpectedServiceAccount $ServiceAccount -RequireRunning:$Start
    $installed = $true
    $verified = $true
}

$status = if ($installed) {
    'Applied'
}
elseif ($WhatIfPreference) {
    'WhatIf'
}
else {
    'Declined'
}
$started = $false
if ($null -ne $verification) {
    $started = $verification.State -eq 'Running'
}

[pscustomobject]@{
    ServiceName = $ServiceName
    ServiceAccount = $ServiceAccount
    PublishRoot = $resolvedPublishRoot
    Action = $serviceAction
    Status = $status
    Installed = $installed
    Verified = $verified
    Started = $started
}
