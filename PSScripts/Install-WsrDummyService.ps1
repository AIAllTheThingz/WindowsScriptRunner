#Requires -Version 5.1
#Requires -PSEdition Desktop
#Requires -RunAsAdministrator

<#
.SYNOPSIS
    Installs or removes the dummy service that Windows Script Runner watches in a test domain.
.DESCRIPTION
    Run this script on the server itself. It builds a Windows service that does nothing, with the compiler that is
    part of Windows, so there is nothing to download. The service is called WsrDummy. It runs as LocalService in its
    own process, starts only by hand, depends on no other service and is not restarted by Windows after a crash.

    The script is safe to run again. It refuses domain controllers, and it never touches a service called WsrDummy
    that it did not create.
.PARAMETER Remove
    Stops and removes the service and its folder.
.EXAMPLE
    .\Install-WsrDummyService.ps1 -WhatIf

    Shows what would change.
.EXAMPLE
    .\Install-WsrDummyService.ps1

    Installs the service and leaves it stopped. Start it with: Start-Service WsrDummy
.EXAMPLE
    .\Install-WsrDummyService.ps1 -Remove
#>

[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [switch]$Remove
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# A 32-bit process has another Program Files folder and would not recognize its own service.
if (-not [Environment]::Is64BitProcess) {
    throw 'Run this script in 64-bit Windows PowerShell 5.1.'
}

# The name is also fixed in ServiceWatch.cs, in the WindowsScriptRunner.ServiceWatch module and in
# Register-WsrInventoryEndpoint.ps1. The program contains it too.
$name = 'WsrDummy'
$folder = Join-Path $env:ProgramFiles 'WindowsScriptRunner.DummyService'
$program = Join-Path $folder "$name.exe"
$source = @'
using System.ServiceProcess;

public class WsrDummyService : ServiceBase
{
    public WsrDummyService()
    {
        ServiceName = "WsrDummy";
        AutoLog = false;
    }

    public static void Main()
    {
        ServiceBase.Run(new WsrDummyService());
    }
}
'@

$service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'"
if ($service -and ($service.PathName -ne "`"$program`"" -or $service.StartName -ne 'NT AUTHORITY\LocalService' -or
        $service.ServiceType -ne 'Own Process')) {
    throw "This server has a service called $name that this script did not create. Nothing was changed."
}

$status = if ($WhatIfPreference) { 'WhatIf' } else { 'Declined' }
if ($Remove) {
    if (-not $service -and -not (Test-Path -LiteralPath $folder)) {
        $status = 'NotInstalled'
    }
    elseif ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Stop and remove the service $name")) {
        if ($service) {
            Stop-Service -Name $name
            & sc.exe delete $name | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "Windows did not remove the service $name (error $LASTEXITCODE)."
            }
        }
        # Windows can hold the program for a moment after the service has stopped.
        for ($try = 1; Test-Path -LiteralPath $folder; $try++) {
            try {
                Remove-Item -LiteralPath $folder -Recurse -Force
            }
            catch {
                if ($try -ge 10) { throw }
                Start-Sleep -Seconds 1
            }
        }
        $status = 'Removed'
    }
}
elseif ((Get-CimInstance -ClassName Win32_OperatingSystem).ProductType -eq 2) {
    throw 'The dummy service must not be installed on a domain controller.'
}
elseif ($service) {
    # Windows keeps a removed service until every program that shows it is closed.
    if (-not (Test-Path -LiteralPath $program)) {
        throw "The service $name exists, but its program is missing. Close the Services console and other tools that show services. If the service is still there, run this script with -Remove first."
    }
    $status = 'Unchanged'
}
elseif ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Build and install the service $name")) {
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    Add-Type -TypeDefinition $source -ReferencedAssemblies System.ServiceProcess -OutputType ConsoleApplication -OutputAssembly $program
    # LocalService has no password.
    $account = New-Object Management.Automation.PSCredential 'NT AUTHORITY\LocalService', (New-Object Security.SecureString)
    New-Service -Name $name -BinaryPathName "`"$program`"" -StartupType Manual -Credential $account `
        -DisplayName 'Windows Script Runner dummy service' `
        -Description 'Does nothing. Windows Script Runner watches it in a test domain.' | Out-Null
    $status = 'Installed'
}

[pscustomobject]@{
    Server  = $env:COMPUTERNAME
    Service = $name
    Status  = $status
}
