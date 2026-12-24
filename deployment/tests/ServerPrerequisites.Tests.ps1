Describe 'Install-ServerPrerequisites' {
    BeforeAll {
        # Every system command is mocked, so the tests need neither elevation nor Windows Server.
        $source = Join-Path $PSScriptRoot '..\..\PSScripts\Install-ServerPrerequisites.ps1'
        $installer = Join-Path $TestDrive 'Install-ServerPrerequisites.ps1'
        Get-Content -LiteralPath $source | Where-Object { $_ -notmatch '^#Requires' } |
            Set-Content -LiteralPath $installer

        function Get-WindowsFeature { [CmdletBinding()] param([string[]]$Name) }
        function Install-WindowsFeature {
            [CmdletBinding(SupportsShouldProcess)]
            param([string[]]$Name, [switch]$IncludeManagementTools)
        }
        function Get-KdsRootKey { [CmdletBinding()] param() }
        function Add-KdsRootKey { [CmdletBinding()] param([switch]$EffectiveImmediately) }
        function New-ScheduledTaskAction { param($Execute, $Argument) "$Execute $Argument" }
        function New-ScheduledTaskSettingsSet { param($ExecutionTimeLimit, [switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries) }
        function Register-ScheduledTask { [CmdletBinding()] param($TaskName, $User, $RunLevel, $Action, $Settings) }
        function Start-ScheduledTask { [CmdletBinding()] param($TaskName) }
        function Get-ScheduledTaskInfo { [CmdletBinding()] param($TaskName) }
        function Unregister-ScheduledTask { [CmdletBinding(SupportsShouldProcess)] param($TaskName) }

        $programFiles = $env:ProgramFiles
        $systemRoot = $env:SystemRoot
    }

    BeforeEach {
        # Empty folders, so the script's own file checks run against what the fake installers create.
        $env:ProgramFiles = Join-Path $TestDrive ([guid]::NewGuid())
        function Add-IisConfiguration([string]$Text) {
            $folder = New-Item -ItemType Directory -Force "$env:SystemRoot\System32\inetsrv\config"
            Add-Content -LiteralPath "$($folder.FullName)\applicationHost.config" -Value $Text
        }
        # Not named $state, because Get-NetTCPConnection has a State parameter. $script: inside a mock would mean the installer's scope, not this file's.
        $server = @{
            OS         = [pscustomobject]@{ ProductType = 3; BuildNumber = '20348'; Caption = 'Test OS' }
            Web        = 'Running'
            Remoting   = $true
            Endpoint   = [pscustomobject]@{ Enabled = 'True'; Permission = 'BUILTIN\Administrators AccessAllowed' }
            Features   = @()
            Restart    = 'No'
            RootKey    = $false
            SqlService = $false
            SqlState   = 1
            Firewall   = $false
            Listening  = $true
            Signer     = 'CN=.NET, O=Microsoft Corporation, L=Redmond, S=Washington, C=US'
            Signature  = 'Valid'
            ExitCode   = 0
            # What a real installer leaves behind, by file name.
            Installs   = @{
                'dotnet-hosting-win.exe'     = { Add-IisConfiguration 'AspNetCoreModuleV2'; New-Item -ItemType Directory -Force "$env:ProgramFiles\dotnet\shared\Microsoft.AspNetCore.App\10.0.16" }
                'dotnet-runtime-win-x64.exe' = { New-Item -ItemType Directory -Force "$env:ProgramFiles\dotnet\shared\Microsoft.NETCore.App\10.0.16" }
                'PowerShell.msi'             = {
                    $folder = New-Item -ItemType Directory -Force "$env:ProgramFiles\PowerShell\7"
                    # Any program with a version of 7.4 or later will do.
                    Copy-Item "$systemRoot\System32\cmd.exe" "$($folder.FullName)\pwsh.exe"
                }
                'setup.exe'                  = { $server.SqlService = $true }
            }
            Started    = [Collections.Generic.List[string]]::new()
        }
        Mock Get-CimInstance { $server.OS }
        Mock Test-WSMan { if ($server.Remoting) { 'ok' } }
        Mock Get-PSSessionConfiguration { if ($server.Endpoint) { $server.Endpoint } }
        Mock Enable-PSRemoting {
            $server.Remoting = $true
            $server.Endpoint = [pscustomobject]@{ Enabled = 'True'; Permission = 'BUILTIN\Administrators AccessAllowed' }
        }
        Mock Get-WindowsFeature {
            $Name | ForEach-Object { [pscustomobject]@{ Name = $_; InstallState = $(if ($_ -in $server.Features) { 'Installed' } else { 'Available' }) } }
        }
        Mock Install-WindowsFeature {
            if ($server.Restart -eq 'No') { $server.Features += $Name }
            if ('Web-Server' -in $Name) { Add-IisConfiguration '<configuration />' }
            [pscustomobject]@{ Success = $true; RestartNeeded = $server.Restart; ExitCode = 'Success' }
        }
        Mock Get-KdsRootKey { if ($server.RootKey) { 'key' } }
        Mock Add-KdsRootKey { $server.RootKey = $true }
        Mock Restart-Service { $server.Web = 'Stopped' }
        Mock Start-Service { $server.Web = 'Running' } -ParameterFilter { $Name -eq 'W3SVC' }
        Mock Get-Service { if ($server.SqlService) { 'service' } }
        Mock Get-ItemProperty { [pscustomobject]@{ MSSQLSERVER = 'MSSQL16.MSSQLSERVER' } } -ParameterFilter { "$Path" -like '*\Instance Names\SQL' }
        Mock Get-ItemProperty { [pscustomobject]@{ SQL_Engine_Core_Inst = $server.SqlState } } -ParameterFilter { "$Path" -like '*\MSSQL16.MSSQLSERVER\ConfigurationState' }
        Mock Get-NetFirewallRule { if ($server.Firewall) { 'rule' } }
        Mock New-NetFirewallRule { $server.Firewall = $true }
        Mock Get-NetTCPConnection { if ($server.Listening) { 'connection' } }
        Mock Invoke-WebRequest { Set-Content -LiteralPath $OutFile -Value 'installer' }
        Mock Get-AuthenticodeSignature {
            [pscustomobject]@{ Status = $server.Signature; SignerCertificate = [pscustomobject]@{ Subject = $server.Signer } }
        }
        Mock Start-Process {
            $server.Started.Add("$FilePath $ArgumentList")
            foreach ($file in $server.Installs.Keys) {
                if ("$FilePath $ArgumentList" -like "*$file*" -and $server.ExitCode -in 0, 3010) { $null = & $server.Installs[$file] }
            }
            [pscustomobject]@{ ExitCode = $server.ExitCode }
        }
        $quiet = @{ Confirm = $false; WarningVariable = 'warnings'; WarningAction = 'SilentlyContinue' }
        $sqlSetup = Join-Path $TestDrive 'setup.exe'
        Set-Content -LiteralPath $sqlSetup -Value 'setup'
        # Last, because Windows modules cannot load without the real folder.
        $env:SystemRoot = Join-Path $TestDrive ([guid]::NewGuid())
    }

    AfterEach {
        $env:ProgramFiles = $programFiles
        $env:SystemRoot = $systemRoot
    }

    It 'installs <Role> and finds nothing to do the second time' -ForEach @(
        @{ Role = 'General'; Features = @(); Installers = 0 }
        @{ Role = 'Iis'; Features = @('Web-Server'); Installers = 0 }
        @{ Role = 'Portal'; Features = @('Web-Server', 'Web-Windows-Auth', 'Web-Scripting-Tools'); Installers = 1 }
        @{ Role = 'CommandControl'; Features = @('RSAT-AD-PowerShell'); Installers = 2 }
        @{ Role = 'Sql'; Features = @(); Installers = 1 }
        @{ Role = 'DomainController'; Features = @('AD-Domain-Services', 'DNS'); Installers = 0 }
    ) {
        $server.Remoting = $false
        $first = & $installer $Role -SqlSetupPath $sqlSetup -AcceptSqlServerLicense @quiet
        $first.Status | Select-Object -Unique | Should -Be 'Installed'
        $server.Features | Should -Be $Features
        $server.Started.Count | Should -Be $Installers

        $second = & $installer $Role @quiet
        $second.Status | Select-Object -Unique | Should -Be 'Already installed'
        $server.Started.Count | Should -Be $Installers
    }

    It 'changes nothing for <_> with -WhatIf' -ForEach 'DomainController', 'Portal', 'Iis', 'Sql', 'CommandControl', 'General' {
        $server.Remoting = $false
        $server.OS.ProductType = 2
        # The runtime without IIS must not break the preview.
        $null = New-Item -ItemType Directory -Force "$env:ProgramFiles\dotnet\shared\Microsoft.AspNetCore.App\10.0.16"
        $result = & $installer $_ -WhatIf
        $result.Status | Select-Object -Unique | Should -Be 'Not installed'
        foreach ($command in 'Enable-PSRemoting', 'Install-WindowsFeature', 'Add-KdsRootKey', 'Invoke-WebRequest', 'Start-Process', 'Restart-Service', 'Start-Service', 'New-NetFirewallRule') {
            Should -Invoke $command -Times 0 -Exactly
        }
    }

    It 'enables remoting when WinRM answers but the PowerShell endpoint is <Reason>' -ForEach @(
        @{ Reason = 'missing'; Endpoint = $null }
        @{ Reason = 'disabled'; Endpoint = [pscustomobject]@{ Enabled = 'False'; Permission = '' } }
        @{ Reason = 'closed to the network'; Endpoint = [pscustomobject]@{ Enabled = 'True'; Permission = 'NT AUTHORITY\NETWORK AccessDenied, BUILTIN\Administrators AccessAllowed' } }
    ) {
        $server.Endpoint = $Endpoint
        (& $installer General @quiet).Status | Should -Be 'Installed'
        Should -Invoke Enable-PSRemoting -Times 1 -Exactly
    }

    It 'installs SQL Server silently with TCP and the current user as administrator' {
        $null = & $installer Sql -SqlSetupPath $sqlSetup -AcceptSqlServerLicense @quiet
        $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
        $server.Started[0] | Should -BeLike "$sqlSetup /Q *"
        $server.Started[0] | Should -BeLike "*/TCPENABLED=1 /SQLSYSADMINACCOUNTS=`"$user`" *"
        Should -Invoke New-NetFirewallRule -Times 1 -Exactly -ParameterFilter { $Profile -eq 'Domain' -and $LocalPort -eq '1433' }
    }

    It 'runs SQL Server setup as SYSTEM in a remote session and removes the task (result <Result>)' -ForEach @(
        @{ Result = 0; Message = $null }
        # What Task Scheduler reports for exit code -2068774911.
        @{ Result = 2226192385; Message = '*failed with exit code -2068774911*' }
    ) {
        $PSSenderInfo = 'remote'
        $polls = [Collections.Generic.Queue[object]]::new([object[]](267011, 267009, $Result))
        Mock Start-Sleep { }
        Mock Register-ScheduledTask { }
        Mock Start-ScheduledTask { $server.SqlService = $Result -eq 0 }
        Mock Get-ScheduledTaskInfo { [pscustomobject]@{ LastTaskResult = $polls.Dequeue() } }
        Mock Unregister-ScheduledTask { }

        Push-Location $TestDrive
        try {
            $run = { $null = & $installer Sql -SqlSetupPath .\setup.exe -AcceptSqlServerLicense @quiet }
            if ($Message) { $run | Should -Throw $Message } else { & $run }
        }
        finally { Pop-Location }

        $server.Started | Should -BeNullOrEmpty
        Should -Invoke Register-ScheduledTask -Times 1 -Exactly -ParameterFilter { $User -eq 'SYSTEM' -and $Action -like "$sqlSetup /Q *" }
        Should -Invoke Unregister-ScheduledTask -Times 1 -Exactly
    }

    It 'warns when SQL Server cannot be reached over the network' {
        $server.SqlService = $true
        $server.Listening = $false
        $null = & $installer Sql @quiet
        "$warnings" | Should -BeLike '*not listening on port 1433*'
    }

    It 'needs the SQL Server media and the accepted license before it changes anything' {
        $server.Remoting = $false
        { & $installer Sql @quiet } | Should -Throw '*-SqlSetupPath*'
        { & $installer Sql -SqlSetupPath "$TestDrive\missing.exe" @quiet } | Should -Throw '*-SqlSetupPath*'
        { & $installer Sql -SqlSetupPath $sqlSetup @quiet } | Should -Throw '*-AcceptSqlServerLicense*'
        Should -Invoke Enable-PSRemoting -Times 0 -Exactly
    }

    It 'does not mistake a failed SQL Server setup for an installed one' {
        $server.SqlService = $true
        $server.SqlState = 2
        { & $installer Sql @quiet } | Should -Throw '*did not finish*'
        Should -Invoke New-NetFirewallRule -Times 0 -Exactly
    }

    It 'explains that SQL Server setup is blocked by a pending restart' {
        $server.ExitCode = -2067919934
        { & $installer Sql -SqlSetupPath $sqlSetup -AcceptSqlServerLicense @quiet } | Should -Throw '*restart is pending*'
    }

    It 'repairs a Hosting Bundle that was installed before IIS' {
        $server.Installs['dotnet-hosting-win.exe'] = {
            $null = New-Item -ItemType Directory -Force "$env:ProgramFiles\dotnet\shared\Microsoft.AspNetCore.App\10.0.16"
            if ($server.Started[-1] -like '*/repair*') { Add-IisConfiguration 'AspNetCoreModuleV2' }
        }
        $null = & $installer Portal @quiet
        $server.Started.Count | Should -Be 2
        Should -Invoke Restart-Service -Times 1 -Exactly
        $server.Web | Should -Be 'Running'
    }

    It 'does not run an installer with <Reason>' -ForEach @(
        @{ Reason = 'a broken signature'; Signature = 'HashMismatch'; Signer = 'CN=Microsoft Corporation, O=Microsoft Corporation, C=US' }
        @{ Reason = 'another publisher'; Signature = 'Valid'; Signer = 'CN=Microsoft Corporation, O=Someone Else, C=US' }
        @{ Reason = 'a similar publisher'; Signature = 'Valid'; Signer = 'CN=x, O=Microsoft Corporation Fake, C=US' }
    ) {
        $server.Signature = $Signature
        $server.Signer = $Signer
        { & $installer CommandControl @quiet } | Should -Throw '*valid Microsoft signature*'
        Should -Invoke Start-Process -Times 0 -Exactly
    }

    It 'reports a failed installer' {
        $server.ExitCode = 1603
        { & $installer CommandControl @quiet } | Should -Throw '*exit code 1603*'
    }

    It 'reports an installer that succeeds without installing anything' {
        $server.Installs.Clear()
        { & $installer CommandControl @quiet } | Should -Throw '*was not found after its installation*'
    }

    It 'stops and asks for a restart after a feature that needs one' {
        $server.Restart = 'Yes'
        $null = & $installer Portal @quiet
        "$warnings" | Should -BeLike '*must restart*'
        Should -Invoke Start-Process -Times 0 -Exactly
    }

    It 'stops and asks for a restart after an installer that needs one' {
        $server.ExitCode = 3010
        $null = & $installer CommandControl @quiet
        "$warnings" | Should -BeLike '*must restart*'
        $server.Started.Count | Should -Be 1
    }

    It 'creates the KDS root key only on a domain controller that has none' {
        $null = & $installer DomainController @quiet
        "$warnings" | Should -BeLike '*Promote it*'
        Should -Invoke Add-KdsRootKey -Times 0 -Exactly

        $server.OS.ProductType = 2
        $null = & $installer DomainController @quiet
        $null = & $installer DomainController @quiet
        Should -Invoke Add-KdsRootKey -Times 1 -Exactly
    }

    It 'rejects <Reason>' -ForEach @(
        @{ Reason = 'a workstation'; ProductType = 1; Build = '26200' }
        @{ Reason = 'an old server'; ProductType = 3; Build = '9600' }
    ) {
        $server.OS.ProductType = $ProductType
        $server.OS.BuildNumber = $Build
        { & $installer General @quiet } | Should -Throw '*requires Windows Server 2016 or later*'
    }
}

# The only check against a real Windows Server. -WhatIf changes nothing there.
Describe 'Install-ServerPrerequisites on a real Windows Server' -Skip:($env:GITHUB_ACTIONS -ne 'true') {
    It 'previews <Role>' -ForEach @(
        @{ Role = 'DomainController'; Features = @('AD-Domain-Services', 'DNS'); Steps = 2 }
        @{ Role = 'Portal'; Features = @('Web-Server', 'Web-Windows-Auth', 'Web-Scripting-Tools'); Steps = 3 }
        @{ Role = 'Iis'; Features = @('Web-Server'); Steps = 2 }
        @{ Role = 'Sql'; Features = @(); Steps = 3 }
        @{ Role = 'CommandControl'; Features = @('RSAT-AD-PowerShell'); Steps = 4 }
        @{ Role = 'General'; Features = @(); Steps = 1 }
    ) {
        $script = Join-Path $PSScriptRoot '..\..\PSScripts\Install-ServerPrerequisites.ps1'
        $result = @(& $script $Role -WhatIf -WarningAction SilentlyContinue)
        $result | Format-Table -AutoSize | Out-String | Write-Host
        $result.Count | Should -Be $Steps
        # GitHub's runner has remoting enabled, so this proves the endpoint check on a real server.
        $result[0].Status | Should -Be 'Already installed'
        if ($Features) {
            # Windows ignores an unknown feature name without an error.
            @(Get-WindowsFeature -Name $Features).Count | Should -Be $Features.Count
            $result.Prerequisite | Should -Contain "Windows features: $($Features -join ', ')"
        }
    }
}
