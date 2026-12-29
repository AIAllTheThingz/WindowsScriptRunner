[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)]
    [string]$PublishRoot,

    [Parameter(Mandatory)]
    [string]$InstallRoot,

    [Parameter(Mandatory)]
    [string]$ExpectedMachineGuid,

    [Parameter(Mandatory)]
    [string]$ServiceAccount,

    [ValidateSet('LocalHostInventory', 'RemoteServerInventory', 'ServiceWatch')]
    [string]$Package = 'LocalHostInventory',

    [switch]$Upgrade
)

Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot '..\common\DeploymentAssertions.ps1')

Assert-WindowsDeploymentHost
Assert-DeploymentTargetMachine $ExpectedMachineGuid
if (-not $WhatIfPreference) {
    Assert-DeploymentAdministrator
}

$resolvedPublishRoot = Resolve-DeploymentAbsolutePath $PublishRoot 'PublishRoot'
$resolvedInstallRoot = Resolve-DeploymentAbsolutePath $InstallRoot 'InstallRoot'
Assert-DeploymentDirectory $resolvedPublishRoot 'PublishRoot'

Assert-DeploymentPathsDoNotOverlap $resolvedPublishRoot 'PublishRoot' $resolvedInstallRoot 'InstallRoot'
if ([string]::IsNullOrWhiteSpace($ServiceAccount) -or $ServiceAccount -match '[\r\n"]') {
    throw 'ServiceAccount must be a non-empty account name without control characters.'
}

$reviewed = @{
    LocalHostInventory = @{
        Path = 'automation\windows.local-host-inventory\1.0.0\Collect-LocalHostInventory.ps1'
        Sha256 = 'b85b29bbfc04dfb9c85f3fcc391e58c1ea0ef8aeeddcb5b796d8968b3729c368'
    }
    RemoteServerInventory = @{
        Path = 'automation\windows.remote-server-inventory\1.0.0\Collect-RemoteServerInventory.ps1'
        Sha256 = '2960698bfba9535e896d91239c94a3872469640c93b8e4ef0212cbaef1686b6f'
    }
    ServiceWatch = @{
        Path = 'automation\windows.service-watch\1.0.0\Read-WatchedService.ps1'
        Sha256 = '282cf67e1cc401870d4be46bae4ba645e5f1e43421899ce5395189936325d9c8'
    }
}[$Package]
$relativeArtifactPath = $reviewed.Path
$sourceArtifact = Join-Path $resolvedPublishRoot $relativeArtifactPath
Assert-DeploymentFile $sourceArtifact 'Published reviewed PowerShell artifact'

$expectedSha256 = $reviewed.Sha256
$sourceSha256 = (Get-FileHash -LiteralPath $sourceArtifact -Algorithm SHA256).Hash.ToLowerInvariant()
if ($sourceSha256 -ne $expectedSha256) {
    throw "Published artifact hash mismatch. Expected $expectedSha256, found $sourceSha256."
}

$destinationArtifact = Resolve-DeploymentAbsolutePath (
    Join-Path $resolvedInstallRoot $relativeArtifactPath
) 'Installed artifact destination'
if ((Test-Path -LiteralPath $destinationArtifact) -and -not $Upgrade) {
    throw "Installed artifact already exists. Re-run with -Upgrade after reviewing the published hash."
}

# The whole InstallRoot is locked down, so it must not be a folder anything else uses.
if (Test-Path -LiteralPath $resolvedInstallRoot) {
    $foreignItem = Get-ChildItem -LiteralPath $resolvedInstallRoot -Force |
        Where-Object Name -ne 'automation' |
        Select-Object -First 1
    if ($null -ne $foreignItem) {
        throw "InstallRoot must be used only for reviewed artifacts; it also contains '$($foreignItem.Name)'."
    }
}
Assert-DeploymentTreeTrusted $resolvedInstallRoot 'InstallRoot'

$installed = $false
if ($PSCmdlet.ShouldProcess($destinationArtifact, 'Install reviewed PowerShell artifact')) {
    New-Item -ItemType Directory -Path $resolvedInstallRoot -Force | Out-Null
    $readerSid = Resolve-DeploymentIdentitySid $ServiceAccount
    Protect-DeploymentTree $resolvedInstallRoot 'InstallRoot' $readerSid
    $destinationDirectory = Split-Path -Parent $destinationArtifact
    New-Item -ItemType Directory -Path $destinationDirectory -Force | Out-Null
    $destinationArtifact = Resolve-DeploymentAbsolutePath $destinationArtifact 'Installed artifact destination'
    $stagingArtifact = Resolve-DeploymentAbsolutePath (
        '{0}.{1}.staging' -f $destinationArtifact, ([Guid]::NewGuid().ToString('N'))
    ) 'Staging artifact destination'
    try {
        Copy-Item -LiteralPath $sourceArtifact -Destination $stagingArtifact -Force
        $stagingSha256 = (Get-FileHash -LiteralPath $stagingArtifact -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($stagingSha256 -ne $expectedSha256) {
            throw 'Staged artifact hash changed during copy.'
        }
        $destinationArtifact = Resolve-DeploymentAbsolutePath $destinationArtifact 'Installed artifact destination'
        Move-Item -LiteralPath $stagingArtifact -Destination $destinationArtifact -Force
    }
    finally {
        if (Test-Path -LiteralPath $stagingArtifact) {
            Remove-Item -LiteralPath $stagingArtifact -Force
        }
    }

    # Give the new file to Administrators, so another administrator can upgrade it later.
    Protect-DeploymentTree $resolvedInstallRoot 'InstallRoot' $readerSid
    $destinationArtifact = Resolve-DeploymentAbsolutePath $destinationArtifact 'Installed artifact destination'
    $installedSha256 = (Get-FileHash -LiteralPath $destinationArtifact -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($installedSha256 -ne $expectedSha256) {
        throw 'Installed artifact hash changed after installation.'
    }
    $installed = $true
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

[pscustomobject]@{
    InstallRoot = $resolvedInstallRoot
    ArtifactPath = $destinationArtifact
    Sha256 = $expectedSha256
    ServiceAccount = $ServiceAccount
    Action = if ($Upgrade) { 'Upgrade' } else { 'Install' }
    Status = $status
    Installed = $installed
}
