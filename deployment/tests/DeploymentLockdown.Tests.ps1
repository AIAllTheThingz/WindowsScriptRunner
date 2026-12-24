BeforeDiscovery {
    $script:elevated = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
    # Installs a real Windows Service, so it runs only on GitHub's disposable machines.
    $script:disposableRunner = $elevated -and $env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted'
}

BeforeAll {
    $script:repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    . (Join-Path $repositoryRoot 'deployment\common\DeploymentAssertions.ps1')
    $script:machineGuid = (Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Cryptography' -Name MachineGuid).ToString()
    $script:usersSid = 'S-1-5-32-545'

    function script:Get-AllowedSid {
        param([string]$Path)

        (Get-Acl -LiteralPath $Path).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
            ForEach-Object { $_.IdentityReference.Value } |
            Sort-Object -Unique
    }
}

Describe 'Deployment folder trust' {
    BeforeEach {
        $script:root = Join-Path $TestDrive ([Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path (Join-Path $root 'release\sub') -Force | Out-Null
        $script:release = Join-Path $root 'release'
        $script:file = Join-Path $release 'sub\app.dll'
        New-Item -ItemType File -Path $file | Out-Null

        # The temp folder's own permissions differ between computers, so only $root is real here.
        $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        Invoke-DeploymentNativeCommand 'icacls.exe' @($root, '/inheritance:r', '/grant:r', "*${me}:(OI)(CI)F")
        Mock Get-Acl { [Security.AccessControl.DirectorySecurity]::new($env:SystemRoot, 'Access, Owner') } -ParameterFilter {
            -not ([string]$LiteralPath).StartsWith($root, [StringComparison]::OrdinalIgnoreCase)
        }
    }

    It 'derives the SID Windows uses for services and application pools' {
        (Resolve-DeploymentIdentitySid 'NT SERVICE\TrustedInstaller').Value |
            Should -Be 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
        (Resolve-DeploymentIdentitySid 'IIS AppPool\DefaultAppPool').Value |
            Should -Be 'S-1-5-82-3006700770-424185619-1745488364-794895919-4004696415'
    }

    It 'accepts a folder ordinary users cannot change' {
        { Assert-DeploymentTreeTrusted $release 'PublishRoot' } | Should -Not -Throw
    }

    It 'rejects a published file ordinary users can change' {
        Invoke-DeploymentNativeCommand 'icacls.exe' @($file, '/grant', "*${usersSid}:(M)")
        { Assert-DeploymentTreeTrusted $release 'PublishRoot' } | Should -Throw "*app.dll' can be changed by $usersSid*"
    }

    It 'rejects a parent folder ordinary users can replace' {
        Invoke-DeploymentNativeCommand 'icacls.exe' @($root, '/grant', "*${usersSid}:(M)")
        { Assert-DeploymentTreeTrusted $release 'PublishRoot' } | Should -Throw "*can be changed by $usersSid*"
    }

    It 'reports a locked folder that lets ordinary users add files again' {
        Invoke-DeploymentNativeCommand 'icacls.exe' @($release, '/grant', "*${usersSid}:(CI)(WD,AD)")
        { Assert-DeploymentTreeTrusted $release 'PublishRoot' } | Should -Not -Throw
        { Assert-DeploymentTreeTrusted $release 'PublishRoot' -Locked } | Should -Throw "*can be changed by $usersSid*"
    }

    It 'refuses an artifact root that holds anything else' {
        $publishRoot = Join-Path $root 'publish'
        $relativePath = 'automation\windows.local-host-inventory\1.0.0'
        New-Item -ItemType Directory -Path (Join-Path $publishRoot $relativePath) -Force | Out-Null
        Copy-Item -Destination (Join-Path $publishRoot $relativePath) -LiteralPath (
            Join-Path $repositoryRoot 'src\WindowsScriptRunner.Automation\Artifacts\windows.local-host-inventory\1.0.0\Collect-LocalHostInventory.ps1')
        $parameters = @{
            PublishRoot = $publishRoot
            InstallRoot = $release
            ExpectedMachineGuid = $machineGuid
            ServiceAccount = 'NT SERVICE\WindowsScriptRunner.Worker'
            WhatIf = $true
        }
        { & (Join-Path $repositoryRoot 'deployment\powershell\Install-ReviewedAutomationArtifact.ps1') @parameters } |
            Should -Throw "*also contains 'sub'*"
    }

    It 'rejects a file planted by an ordinary user' -Skip:(-not $elevated) {
        Invoke-DeploymentNativeCommand 'icacls.exe' @($file, '/setowner', "*$usersSid")
        { Assert-DeploymentTreeTrusted $release 'PublishRoot' } | Should -Throw "*app.dll' is owned by $usersSid*"
    }

    It 'installs the reviewed artifact into a folder only administrators can change' -Skip:(-not $elevated) {
        $publishRoot = Join-Path $root 'publish'
        $installRoot = Join-Path $root 'artifact'
        $relativePath = 'automation\windows.local-host-inventory\1.0.0'
        New-Item -ItemType Directory -Path (Join-Path $publishRoot $relativePath) -Force | Out-Null
        Copy-Item -Destination (Join-Path $publishRoot $relativePath) -LiteralPath (
            Join-Path $repositoryRoot 'src\WindowsScriptRunner.Automation\Artifacts\windows.local-host-inventory\1.0.0\Collect-LocalHostInventory.ps1')
        $parameters = @{
            PublishRoot = $publishRoot
            InstallRoot = $installRoot
            ExpectedMachineGuid = $machineGuid
            ServiceAccount = 'NT SERVICE\WindowsScriptRunner.NotInstalledYet'
            Confirm = $false
        }
        $installer = Join-Path $repositoryRoot 'deployment\powershell\Install-ReviewedAutomationArtifact.ps1'

        (& $installer @parameters).Status | Should -Be 'Applied'
        (& $installer @parameters -Upgrade).Status | Should -Be 'Applied'

        $expected = @('S-1-5-18', 'S-1-5-32-544', (Resolve-DeploymentIdentitySid $parameters.ServiceAccount).Value) | Sort-Object
        Get-AllowedSid (Join-Path $installRoot "$relativePath\Collect-LocalHostInventory.ps1") | Should -Be $expected
    }
}

Describe 'Worker service installation' -Skip:(-not $disposableRunner) {
    BeforeAll {
        $script:serviceName = 'WindowsScriptRunner.Worker'
        $script:testRoot = Join-Path $env:ProgramData ('WindowsScriptRunner Test {0}' -f [Guid]::NewGuid().ToString('N'))
        $script:publishRoot = Join-Path $testRoot 'worker'
        New-Item -ItemType Directory -Path $testRoot | Out-Null
        Copy-Item -Recurse -Destination $publishRoot -LiteralPath (
            Join-Path $repositoryRoot 'src\WindowsScriptRunner.Worker\bin\Release\net10.0')
        $script:parameters = @{
            PublishRoot = $publishRoot
            ExpectedMachineGuid = $machineGuid
            ServiceAccount = "NT SERVICE\$serviceName"
            Confirm = $false
        }
        $script:installer = Join-Path $repositoryRoot 'deployment\windows-service\Install-WindowsScriptRunnerWorker.ps1'
    }

    AfterAll {
        if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
            Stop-Service -Name $serviceName -Force
            & sc.exe delete $serviceName | Out-Null
        }
        # The folder goes with the disposable runner: Windows can still hold its files just after the stop.
    }

    It 'changes nothing with -WhatIf' {
        (& $installer @parameters -WhatIf).Status | Should -Be 'WhatIf'

        Get-Service -Name $serviceName -ErrorAction SilentlyContinue | Should -BeNullOrEmpty
        [Diagnostics.EventLog]::SourceExists($serviceName) | Should -BeFalse
    }

    It 'installs a stopped automatic service with restart actions from a locked folder' {
        # Proves the starting point: ordinary users can add files to a new ProgramData folder.
        { Assert-DeploymentTreeTrusted $publishRoot 'PublishRoot' -Locked } | Should -Throw "*can be changed by $usersSid*"

        $result = & $installer @parameters

        $result.Action | Should -Be 'Create'
        $result.Verified | Should -BeTrue
        $result.Started | Should -BeFalse
        [Diagnostics.EventLog]::LogNameFromSourceName($serviceName, '.') | Should -Be 'Application'
        (& sc.exe qfailure $serviceName | Select-String 'RESTART -- Delay = 60000').Count | Should -Be 3
        $expected = @('S-1-5-18', 'S-1-5-32-544', (Resolve-DeploymentIdentitySid $parameters.ServiceAccount).Value) | Sort-Object
        Get-AllowedSid $publishRoot | Should -Be $expected
        Get-AllowedSid (Join-Path $publishRoot 'WindowsScriptRunner.Worker.dll') | Should -Be $expected
    }

    It 'refuses to replace the service without -Upgrade' {
        { & $installer @parameters } | Should -Throw '*already exists*'
    }

    It 'upgrades and starts the service as its own account' {
        New-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName" -Name Environment -PropertyType MultiString -Value @(
            "Worker__NodeId=$([Guid]::NewGuid())"
            'Worker__QueueProcessingEnabled=false'
            'ConnectionStrings__WindowsScriptRunner=Server=127.0.0.1,1;Database=None;Integrated Security=true;Connect Timeout=1'
        ) | Out-Null

        $result = & $installer @parameters -Upgrade -Start

        $result.Action | Should -Be 'Update'
        $result.Started | Should -BeTrue
        $processId = (Get-CimInstance Win32_Service -Filter "Name='$serviceName'").ProcessId
        $owner = Get-CimInstance Win32_Process -Filter "ProcessId=$processId" | Invoke-CimMethod -MethodName GetOwnerSid
        $owner.Sid | Should -Be (Resolve-DeploymentIdentitySid $parameters.ServiceAccount).Value
    }

    It 'writes the Worker''s own warnings to the Application log' {
        # The category separates the Worker's messages from the start and stop entries that Windows services write themselves.
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        do {
            Start-Sleep -Seconds 1
            $entries = @(Get-EventLog -LogName Application -Source $serviceName -EntryType Warning, Error -ErrorAction SilentlyContinue |
                    Where-Object Message -like 'Category: WindowsScriptRunner.*')
        } until ($entries.Count -gt 0 -or [DateTime]::UtcNow -gt $deadline)

        $entries | Should -Not -BeNullOrEmpty
    }

    # Last, because Windows needs a restart before a moved source works again.
    It 'refuses an event source that belongs to another log' {
        [Diagnostics.EventLog]::DeleteEventSource($serviceName)
        [Diagnostics.EventLog]::CreateEventSource($serviceName, 'WsrTest')

        { & $installer @parameters -Upgrade } | Should -Throw "*registered in the 'WsrTest' log*"
    }
}
