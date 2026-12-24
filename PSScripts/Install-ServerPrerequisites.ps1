#Requires -Version 5.1
#Requires -PSEdition Desktop
#Requires -RunAsAdministrator

<#
.SYNOPSIS
    Installs what a server needs for its role in the WindowsScriptRunner environment.
.DESCRIPTION
    Run this script on the server itself, once for its role. It installs only what is missing, so
    it is safe to run again. It never restarts the server: when Windows needs a restart, the script
    stops and says so. Restart, then run the same command again to continue.

    Every role gets PowerShell remoting (WinRM). In addition:

    DomainController   AD DS and DNS roles. On a server that is already a domain controller, also
                       the KDS root key that group managed service accounts need. For the first
                       domain controller, create the forest first and run this script afterwards.
    Portal             IIS with Windows Authentication, and the ASP.NET Core 10 Hosting Bundle.
    Iis                IIS only.
    Sql                SQL Server Database Engine with TCP enabled, and a firewall rule for port
                       1433 on the domain network.
    CommandControl     .NET 10 runtime, PowerShell 7, and the Active Directory PowerShell module.
    General            Nothing more.

    The Portal and CommandControl roles download installers from Microsoft and GitHub. An installer
    runs only if it has a valid Microsoft signature.

    The script does not deploy WindowsScriptRunner, join a domain, or create certificates, service
    accounts, or databases.
.PARAMETER Role
    The role of this server.
.PARAMETER SqlSetupPath
    Path of setup.exe on the SQL Server installation media. Needed only when SQL Server is missing.
    Developer edition is free for development and test:
    https://www.microsoft.com/sql-server/sql-server-downloads (choose "Download Media", then ISO).
.PARAMETER AcceptSqlServerLicense
    Confirms that you accept the SQL Server license terms and privacy statement. Needed only when
    SQL Server is missing. Terms: https://aka.ms/useterms
.EXAMPLE
    .\Install-ServerPrerequisites.ps1 -Role Portal -WhatIf

    Shows what is missing without changing anything.
.EXAMPLE
    .\Install-ServerPrerequisites.ps1 -Role CommandControl

    Asks before each installation. Add -Confirm:$false to run without questions.
.EXAMPLE
    .\Install-ServerPrerequisites.ps1 -Role Sql -SqlSetupPath D:\setup.exe -AcceptSqlServerLicense

    Installs SQL Server as the default instance. The account that runs the script becomes its
    administrator, so sign in with a domain account.
#>

[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet('DomainController', 'Portal', 'Iis', 'Sql', 'CommandControl', 'General')]
    [string]$Role,

    [string]$SqlSetupPath,

    [switch]$AcceptSqlServerLicense
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# The progress bar makes large downloads many times slower in Windows PowerShell 5.1.
$ProgressPreference = 'SilentlyContinue'
$restartNeeded = $false

function Start-AsSystem {
    param([string]$Path, [string]$Arguments)

    $task = "WSR-Setup-$([guid]::NewGuid())"
    $null = Register-ScheduledTask -TaskName $task -User 'SYSTEM' -RunLevel Highest -ErrorAction Stop `
        -Action (New-ScheduledTaskAction -Execute $Path -Argument $Arguments) `
        -Settings (New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Hours 2) `
            -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries)
    try {
        Start-ScheduledTask -TaskName $task -ErrorAction Stop
        do {
            Start-Sleep -Seconds 2
            $result = (Get-ScheduledTaskInfo -TaskName $task -ErrorAction Stop).LastTaskResult
            # 267009: still running. 267011: not started yet.
        } while ($result -in 267009, 267011)
        # Task Scheduler reports the exit code without its sign.
        [pscustomobject]@{ ExitCode = [BitConverter]::ToInt32([BitConverter]::GetBytes([uint32]$result), 0) }
    }
    finally {
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
    }
}

function Invoke-SignedInstaller {
    param([string]$Path, [string]$Arguments, [switch]$NeedsLocalLogon)

    # A scheduled task does not know this session's folder or drives.
    $Path = (Resolve-Path -LiteralPath $Path).ProviderPath
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or
        $signature.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') {
        throw "'$Path' does not have a valid Microsoft signature, so it was not run."
    }

    $process = if ($Path -like '*.msi') {
        Start-Process -FilePath msiexec.exe -ArgumentList "/i `"$Path`" $Arguments" -Wait -PassThru
    }
    elseif ($NeedsLocalLogon -and (Test-Path -Path Variable:\PSSenderInfo)) {
        Start-AsSystem $Path $Arguments
    }
    else {
        Start-Process -FilePath $Path -ArgumentList $Arguments -Wait -PassThru
    }
    # 3010: installed, but Windows must restart.
    if ($process.ExitCode -eq 3010) {
        $script:restartNeeded = $true
    }
    # SQL Server setup refuses to start while a restart is pending.
    elseif ($process.ExitCode -eq -2067919934) {
        throw 'A Windows restart is pending, so nothing was installed. Restart this server, then run the same command again.'
    }
    elseif ($process.ExitCode -ne 0) {
        throw "$(Split-Path -Leaf $Path) failed with exit code $($process.ExitCode)."
    }
}

function Install-Download {
    param([string]$Uri, [string]$FileName, [string]$Arguments)

    # Windows Server 2016 does not offer TLS 1.2 to .NET Framework programs by default.
    [Net.ServicePointManager]::SecurityProtocol =
        [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $folder = New-Item -ItemType Directory -Path (Join-Path $env:TEMP "WSR-$([guid]::NewGuid())")
    try {
        $file = Join-Path $folder.FullName $FileName
        Invoke-WebRequest -Uri $Uri -OutFile $file -UseBasicParsing
        Invoke-SignedInstaller $file $Arguments
    }
    finally {
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Test-HostingBundle {
    # IIS must know the module: a bundle installed before IIS leaves the runtime but no module.
    $config = "$env:SystemRoot\System32\inetsrv\config\applicationHost.config"
    (Test-Path "$env:ProgramFiles\dotnet\shared\Microsoft.AspNetCore.App\10.*") -and
    (Test-Path -LiteralPath $config) -and
    [bool](Select-String -LiteralPath $config -Pattern 'AspNetCoreModuleV2' -SimpleMatch -Quiet)
}

function Test-SqlServer {
    if (-not (Get-Service -Name MSSQLSERVER -ErrorAction SilentlyContinue)) {
        return $false
    }
    # A setup that failed halfway leaves the service behind, but does not set this value to 1.
    $root = 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server'
    $instance = Get-ItemProperty -Path "$root\Instance Names\SQL" -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty MSSQLSERVER -ErrorAction SilentlyContinue
    $state = Get-ItemProperty -Path "$root\$instance\ConfigurationState" -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty SQL_Engine_Core_Inst -ErrorAction SilentlyContinue
    if ($state -ne 1) {
        throw 'An earlier SQL Server setup did not finish. Uninstall SQL Server in Windows Settings, then run this script again.'
    }
    return $true
}

$operatingSystem = Get-CimInstance -ClassName Win32_OperatingSystem
# ProductType: 1 = workstation, 2 = domain controller, 3 = member or standalone server.
if ($operatingSystem.ProductType -eq 1 -or [int]$operatingSystem.BuildNumber -lt 14393) {
    throw "This script requires Windows Server 2016 or later. Found: $($operatingSystem.Caption)."
}
$isDomainController = $operatingSystem.ProductType -eq 2

$features = switch ($Role) {
    'DomainController' { 'AD-Domain-Services', 'DNS' }
    'Portal' { 'Web-Server', 'Web-Windows-Auth', 'Web-Scripting-Tools' }
    'Iis' { 'Web-Server' }
    'CommandControl' { 'RSAT-AD-PowerShell' }
}

if ($Role -eq 'Sql' -and -not (Test-SqlServer) -and -not $WhatIfPreference) {
    if (-not $SqlSetupPath -or -not (Test-Path -LiteralPath $SqlSetupPath -PathType Leaf)) {
        throw 'SQL Server is not installed. Pass -SqlSetupPath with the path of setup.exe on the installation media.'
    }
    if (-not $AcceptSqlServerLicense) {
        throw 'SQL Server is not installed. Read https://aka.ms/useterms and pass -AcceptSqlServerLicense to accept the terms.'
    }
}

$steps = @(
    @{
        Name    = 'PowerShell remoting (WinRM)'
        Test    = {
            # WinRM can answer while its PowerShell endpoint is missing, disabled, or closed to the network.
            (Test-WSMan -ComputerName localhost -ErrorAction SilentlyContinue) -and
            (Get-PSSessionConfiguration -Name Microsoft.PowerShell -ErrorAction SilentlyContinue |
                Where-Object { $_.Enabled -eq 'True' -and $_.Permission -notlike '*NETWORK AccessDenied*' })
        }
        Install = { Enable-PSRemoting -Force -Confirm:$false }
    }
    if ($features) {
        @{
            Name    = "Windows features: $($features -join ', ')"
            Test    = { -not (Get-WindowsFeature -Name $features | Where-Object InstallState -ne 'Installed') }
            Install = {
                $result = Install-WindowsFeature -Name $features -IncludeManagementTools -Confirm:$false
                if (-not $result.Success) {
                    throw "Windows feature installation failed: $($result.ExitCode)."
                }
                if ($result.RestartNeeded -ne 'No') {
                    $script:restartNeeded = $true
                }
            }
        }
    }
    if ($Role -eq 'DomainController' -and $isDomainController) {
        @{
            Name    = 'KDS root key for managed service accounts (one for the whole forest)'
            Test    = { Get-KdsRootKey }
            Install = {
                Add-KdsRootKey -EffectiveImmediately
                Write-Warning 'Managed service accounts can be created about 10 hours from now.'
            }
        }
    }
    if ($Role -eq 'Portal') {
        @{
            Name    = 'ASP.NET Core 10 Hosting Bundle'
            Test    = { Test-HostingBundle }
            Install = {
                $bundle = @{
                    Uri      = 'https://aka.ms/dotnet/10.0/dotnet-hosting-win.exe'
                    FileName = 'dotnet-hosting-win.exe'
                }
                Install-Download @bundle -Arguments '/install /quiet /norestart'
                if (-not (Test-HostingBundle)) {
                    Install-Download @bundle -Arguments '/repair /quiet /norestart'
                }
                # IIS sees the new runtime only after the activation service restarts.
                Restart-Service -Name WAS -Force
                Start-Service -Name W3SVC
            }
        }
    }
    if ($Role -eq 'CommandControl') {
        @{
            Name    = '.NET 10 runtime'
            Test    = { Test-Path "$env:ProgramFiles\dotnet\shared\Microsoft.NETCore.App\10.*" }
            Install = {
                Install-Download -Uri 'https://aka.ms/dotnet/10.0/dotnet-runtime-win-x64.exe' `
                    -FileName 'dotnet-runtime-win-x64.exe' -Arguments '/install /quiet /norestart'
            }
        }
        @{
            Name    = 'PowerShell 7.4 or later'
            Test    = {
                $pwsh = Get-Item "$env:ProgramFiles\PowerShell\7\pwsh.exe" -ErrorAction SilentlyContinue
                $pwsh -and [version]::new($pwsh.VersionInfo.FileMajorPart, $pwsh.VersionInfo.FileMinorPart) -ge [version]'7.4'
            }
            Install = {
                # shortcut: fixed long-term support release, change it when 7.6 support ends. Microsoft Update patches it.
                $version = '7.6.11'
                Install-Download -Uri "https://github.com/PowerShell/PowerShell/releases/download/v$version/PowerShell-$version-win-x64.msi" `
                    -FileName 'PowerShell.msi' -Arguments '/quiet /norestart'
            }
        }
    }
    if ($Role -eq 'Sql') {
        @{
            Name    = 'SQL Server Database Engine'
            Test    = { Test-SqlServer }
            Install = {
                $administrator = [Security.Principal.WindowsIdentity]::GetCurrent().Name
                # Setup encrypts its settings, which Windows refuses in a PowerShell remoting session.
                Invoke-SignedInstaller $SqlSetupPath -NeedsLocalLogon -Arguments (
                    '/Q /ACTION=Install /FEATURES=SQLENGINE /INSTANCENAME=MSSQLSERVER /TCPENABLED=1 ' +
                    "/SQLSYSADMINACCOUNTS=`"$administrator`" " +
                    '/IACCEPTSQLSERVERLICENSETERMS /SUPPRESSPRIVACYSTATEMENTNOTICE')
            }
        }
        @{
            Name    = 'Firewall rule: SQL Server, TCP 1433, domain network'
            Test    = { Get-NetFirewallRule -Name 'WindowsScriptRunner-Sql-1433' -ErrorAction SilentlyContinue }
            Install = {
                New-NetFirewallRule -Name 'WindowsScriptRunner-Sql-1433' -DisplayName 'SQL Server (TCP 1433)' `
                    -Direction Inbound -Protocol TCP -LocalPort 1433 -Profile Domain -Action Allow
            }
        }
    }
)

foreach ($step in $steps) {
    $status = 'Already installed'
    if (-not (& $step.Test)) {
        $status = 'Not installed'
        if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Install $($step.Name)")) {
            & $step.Install | Out-Null
            if (-not $restartNeeded -and -not (& $step.Test)) {
                throw "$($step.Name) was not found after its installation."
            }
            $status = 'Installed'
        }
    }
    [pscustomobject]@{ Prerequisite = $step.Name; Status = $status }

    if ($restartNeeded) {
        Write-Warning 'Windows must restart. Restart this server, then run the same command again.'
        return
    }
}

if ($Role -eq 'DomainController' -and -not $isDomainController) {
    Write-Warning 'This server is not a domain controller yet. Promote it, then run the same command again.'
}
if ($Role -eq 'Sql' -and (Test-SqlServer)) {
    if (-not (Get-NetTCPConnection -LocalPort 1433 -State Listen -ErrorAction SilentlyContinue)) {
        Write-Warning 'SQL Server is not listening on port 1433. Check that it is running and enable TCP/IP in SQL Server Configuration Manager.'
    }
    # A new installation is not on the PATH of this session yet.
    if (-not (Get-Command sqlcmd.exe -ErrorAction SilentlyContinue) -and
        -not (Test-Path "$env:ProgramFiles\Microsoft SQL Server\Client SDK\ODBC\*\Tools\Binn\sqlcmd.exe")) {
        Write-Warning 'sqlcmd.exe was not found. The database migration script needs it: https://learn.microsoft.com/sql/tools/sqlcmd/sqlcmd-download-install'
    }
}
