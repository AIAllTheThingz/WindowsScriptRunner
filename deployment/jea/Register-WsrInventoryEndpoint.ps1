<#
.SYNOPSIS
Registers a read-only Windows Script Runner endpoint on this server.
.DESCRIPTION
Installs one module and one Just Enough Administration (JEA) endpoint. Only CollectorAccount may connect, and it
can call only one function without parameters, as a temporary account in the local Users group. The endpoint is
Inventory, for a server that is collected from, or ServiceWatch, for the one server whose dummy service is watched.
Registering restarts the Windows Remote Management service and ends its open sessions. Running the script again
changes nothing when the same version is already registered.
.EXAMPLE
.\Register-WsrInventoryEndpoint.ps1 -CollectorAccount 'CONTOSO\wsr-worker$' -ExpectedDomain contoso.com -SignerThumbprint <thumbprint>
.EXAMPLE
.\Register-WsrInventoryEndpoint.ps1 -Endpoint ServiceWatch -CollectorAccount 'CONTOSO\wsr-worker$' -ExpectedDomain contoso.com -SignerThumbprint <thumbprint>
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High', DefaultParameterSetName = 'Signed')]
param(
    [Parameter(Mandatory)]
    [string]$CollectorAccount,

    [Parameter(Mandatory)]
    [string]$ExpectedDomain,

    [ValidateSet('Inventory', 'ServiceWatch')]
    [string]$Endpoint = 'Inventory',

    # The certificate that signed the module. Any other signer is refused, even if this server trusts it.
    [Parameter(Mandatory, ParameterSetName = 'Signed')]
    [ValidatePattern('\A[0-9A-Fa-f]{40}\z')]
    [string]$SignerThumbprint,

    # For a test lab only, and only for Inventory.
    [Parameter(Mandatory, ParameterSetName = 'Unsigned')]
    [switch]$AllowUnsignedModule
)

Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot '..\common\DeploymentAssertions.ps1')

if ($AllowUnsignedModule -and $Endpoint -ne 'Inventory') {
    throw "The module of the endpoint $Endpoint must be signed."
}
$endpointName = "WindowsScriptRunner.$Endpoint"
$source = Join-Path $PSScriptRoot $endpointName
$destination = Join-Path $env:ProgramFiles "WindowsPowerShell\Modules\$endpointName"
$configurationPath = Join-Path $destination "$endpointName.pssc"
$moduleFiles = @("$endpointName.psd1", "$endpointName.psm1")

Assert-WindowsDeploymentHost
Assert-NativeWindowsPowerShell51
$system = Get-CimInstance -ClassName Win32_ComputerSystem
if (-not $system.PartOfDomain -or $system.Domain -ne $ExpectedDomain) {
    throw "This server is not in the domain $ExpectedDomain."
}
# A misconfigured JEA virtual account is a Domain Admin on a domain controller.
if ((Get-CimInstance -ClassName Win32_OperatingSystem).ProductType -eq 2) {
    throw 'The endpoint must not be registered on a domain controller.'
}
if ($Endpoint -eq 'ServiceWatch') {
    $watched = Get-CimInstance -ClassName Win32_Service -Filter "Name='WsrDummy'"
    if (-not $watched) {
        throw 'The service WsrDummy is not installed. Run Install-WsrDummyService.ps1 first.'
    }
    # The creation time of a shared process says nothing about one service, and a start would also start the services
    # that this one depends on.
    if ($watched.ServiceType -ne 'Own Process' -or (Get-Service -Name WsrDummy).ServicesDependedOn) {
        throw 'The service WsrDummy shares its process or depends on other services.'
    }
}
# A group or a SID would let more than the one reviewed account connect, or hide who it is.
if ($CollectorAccount -notmatch '\A[^\\@\s"]+\\[^\\@\s"]+\$\z') {
    throw 'CollectorAccount must be a managed service account in the form DOMAIN\name$.'
}
foreach ($file in $moduleFiles) {
    $path = Join-Path $source $file
    Assert-DeploymentFile $path 'Endpoint module file'
    if (-not $AllowUnsignedModule) {
        $signature = Get-AuthenticodeSignature -LiteralPath $path
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $SignerThumbprint) {
            throw "$file is not signed by the certificate $SignerThumbprint."
        }
    }
}
$collectorSid = Resolve-DeploymentIdentitySid $CollectorAccount
if (-not $WhatIfPreference) {
    Assert-DeploymentAdministrator
}

function Test-OnlyCollectorMayConnect {
    $sddl = (Get-PSSessionConfiguration -Name $endpointName -ErrorAction Stop).SecurityDescriptorSddl
    $access = @((New-Object Security.AccessControl.RawSecurityDescriptor $sddl).DiscretionaryAcl)
    $access.Count -eq 1 -and $access[0].AceQualifier -eq 'AccessAllowed' -and
    $access[0].SecurityIdentifier -eq $collectorSid
}

$staging = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N') + '.pssc')
$status = 'WhatIf'
try {
    & (Join-Path $PSScriptRoot 'New-WsrInventoryConfiguration.ps1') -Path $staging -CollectorAccount $CollectorAccount -Endpoint $Endpoint
    if (-not (Test-PSSessionConfigurationFile -Path $staging)) {
        throw 'The generated session configuration file is not valid.'
    }

    $wanted = @{ $configurationPath = $staging }
    foreach ($file in $moduleFiles) {
        $wanted[(Join-Path $destination $file)] = Join-Path $source $file
    }
    $changed = @($wanted.GetEnumerator() | Where-Object {
            -not (Test-Path -LiteralPath $_.Key -PathType Leaf) -or
            (Get-FileHash -LiteralPath $_.Key).Hash -ne (Get-FileHash -LiteralPath $_.Value).Hash
        })
    $registered = Test-Path -LiteralPath "WSMan:\localhost\Plugin\$endpointName"
    if ($registered -and $changed.Count -eq 0 -and (Test-OnlyCollectorMayConnect)) {
        $status = 'Unchanged'
    }
    elseif ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Register the endpoint $endpointName and restart Windows Remote Management")) {
        # First, so that a run that stops halfway is not reported as Unchanged later. The earlier registration may
        # keep working until Windows Remote Management restarts at the end.
        if ($registered) {
            Unregister-PSSessionConfiguration -Name $endpointName -Force -NoServiceRestart -WarningAction SilentlyContinue
        }
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        foreach ($file in $wanted.GetEnumerator()) {
            Copy-Item -LiteralPath $file.Value -Destination $file.Key -Force
        }
        Register-PSSessionConfiguration -Name $endpointName -Path $configurationPath -Force -WarningAction SilentlyContinue | Out-Null
        if (-not (Test-OnlyCollectorMayConnect)) {
            throw 'Accounts other than CollectorAccount may connect. Run Unregister-WsrInventoryEndpoint.ps1.'
        }
        $status = 'Registered'
    }
    elseif (-not $WhatIfPreference) {
        $status = 'Declined'
    }
}
finally {
    Remove-Item -LiteralPath $staging -Force -ErrorAction SilentlyContinue -WhatIf:$false
}

[pscustomobject]@{
    Server = $env:COMPUTERNAME
    Endpoint = $endpointName
    CollectorAccount = $CollectorAccount
    CollectorSid = $collectorSid.Value
    Status = $status
}
