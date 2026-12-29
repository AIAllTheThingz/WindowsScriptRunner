BeforeDiscovery {
    # Installs a real Windows Service, so it runs only on GitHub's disposable machines.
    $script:disposableRunner = $env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted'
}

BeforeAll {
    $script:repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $script:source = Join-Path $repositoryRoot 'PSScripts\Install-WsrDummyService.ps1'
}

Describe 'Install-WsrDummyService' {
    BeforeAll {
        # Windows is mocked, so the tests need no elevation and install nothing. The program is really built.
        $installer = Join-Path $TestDrive 'Install-WsrDummyService.ps1'
        Get-Content -LiteralPath $source | Where-Object { $_ -notmatch '^#Requires' } |
            Set-Content -LiteralPath $installer
        function sc.exe { $global:LASTEXITCODE = $server.DeleteExitCode; if (-not $server.DeleteExitCode) { $server.Service = $null } }
        $programFiles = $env:ProgramFiles
    }

    BeforeEach {
        $env:ProgramFiles = Join-Path $TestDrive ([guid]::NewGuid())
        $folder = Join-Path $env:ProgramFiles 'WindowsScriptRunner.DummyService'
        $program = Join-Path $folder 'WsrDummy.exe'
        $server = @{ ProductType = 3; Service = $null; DeleteExitCode = 0 }
        Mock Get-CimInstance { [pscustomobject]@{ ProductType = $server.ProductType } } -ParameterFilter { $ClassName -eq 'Win32_OperatingSystem' }
        Mock Get-CimInstance { $server.Service } -ParameterFilter { $ClassName -eq 'Win32_Service' -and $Filter -eq "Name='WsrDummy'" }
        Mock New-Service {
            $server.Service = [pscustomobject]@{ PathName = $BinaryPathName; StartName = $Credential.UserName; ServiceType = 'Own Process' }
        }
        Mock Stop-Service {}
        Mock Start-Sleep {}
    }

    AfterEach {
        $env:ProgramFiles = $programFiles
    }

    It 'builds a service program and installs it once' {
        (& $installer -Confirm:$false).Status | Should -Be 'Installed'
        (& $installer -Confirm:$false).Status | Should -Be 'Unchanged'

        Should -Invoke New-Service -Times 1 -Exactly -ParameterFilter {
            $Name -eq 'WsrDummy' -and $StartupType -eq 'Manual' -and $BinaryPathName -eq "`"$program`"" -and
            $Credential.UserName -eq 'NT AUTHORITY\LocalService' -and $Credential.Password.Length -eq 0 -and
            -not $DependsOn
        }
        # From bytes, because a loaded file stays locked.
        $entry = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($program)).EntryPoint
        $entry.DeclaringType.BaseType.FullName | Should -Be 'System.ServiceProcess.ServiceBase'
        [Activator]::CreateInstance($entry.DeclaringType).ServiceName | Should -Be 'WsrDummy'
    }

    It 'does not call a service without its program unchanged' {
        & $installer -Confirm:$false | Out-Null
        Remove-Item -LiteralPath $folder -Recurse

        { & $installer -Confirm:$false } | Should -Throw '*its program is missing*'
        (& $installer -Remove -Confirm:$false).Status | Should -Be 'Removed'
        (& $installer -Confirm:$false).Status | Should -Be 'Installed'
    }

    It 'removes its own service and folder, and nothing when they are gone' {
        & $installer -Confirm:$false | Out-Null

        (& $installer -Remove -Confirm:$false).Status | Should -Be 'Removed'
        (& $installer -Remove -Confirm:$false).Status | Should -Be 'NotInstalled'

        Should -Invoke Stop-Service -Times 1 -Exactly
        Test-Path -LiteralPath $folder | Should -BeFalse
    }

    It 'keeps the folder when Windows does not remove the service' {
        & $installer -Confirm:$false | Out-Null
        $server.DeleteExitCode = 5

        { & $installer -Remove -Confirm:$false } | Should -Throw '*error 5*'

        Test-Path -LiteralPath $program | Should -BeTrue
    }

    It 'changes nothing with -WhatIf' {
        # A variable of the caller must not end up in the answer.
        $status = 'Installed'
        (& $installer -WhatIf).Status | Should -Be 'WhatIf'
        Test-Path -LiteralPath $folder | Should -BeFalse
        & $installer -Confirm:$false | Out-Null

        (& $installer -Remove -WhatIf).Status | Should -Be 'WhatIf'

        Should -Invoke Stop-Service -Times 0 -Exactly
        Test-Path -LiteralPath $program | Should -BeTrue
    }

    It 'never touches a service that it did not create: <Property>' -ForEach @(
        @{ Property = 'PathName'; Value = 'C:\Other\WsrDummy.exe' }
        @{ Property = 'StartName'; Value = 'LocalSystem' }
        @{ Property = 'ServiceType'; Value = 'Share Process' }
    ) {
        & $installer -Confirm:$false | Out-Null
        $server.Service.$Property = $Value

        { & $installer -Confirm:$false } | Should -Throw '*did not create*'
        { & $installer -Remove -Confirm:$false } | Should -Throw '*did not create*'

        Should -Invoke Stop-Service -Times 0 -Exactly
        $server.Service | Should -Not -BeNullOrEmpty
    }

    It 'refuses a domain controller, but still removes the service there' {
        & $installer -Confirm:$false | Out-Null
        $server.ProductType = 2

        { & $installer -Confirm:$false } | Should -Throw '*domain controller*'
        (& $installer -Remove -Confirm:$false).Status | Should -Be 'Removed'
    }
}

Describe 'Dummy service on a real Windows Server' -Skip:(-not $disposableRunner) {
    BeforeAll {
        Import-Module (Join-Path $repositoryRoot 'deployment\jea\WindowsScriptRunner.ServiceWatch\WindowsScriptRunner.ServiceWatch.psd1') -Force
    }

    AfterAll {
        & $source -Remove -Confirm:$false | Out-Null
        Remove-Module WindowsScriptRunner.ServiceWatch -Force
    }

    It 'is watched through a start, a quick restart and a stop' {
        (& $source -Confirm:$false).Status | Should -Be 'Installed'
        $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='WsrDummy'"
        $service.State, $service.StartMode, $service.StartName, $service.ServiceType |
            Should -Be 'Stopped', 'Manual', 'NT AUTHORITY\LocalService', 'Own Process'
        (Get-Service -Name WsrDummy).ServicesDependedOn | Should -BeNullOrEmpty
        (Get-WsrWatchedService | ConvertFrom-Json).state | Should -Be 'Stopped'

        Start-Service -Name WsrDummy
        $first = Get-WsrWatchedService
        $again = Get-WsrWatchedService
        Restart-Service -Name WsrDummy
        $second = Get-WsrWatchedService

        ($first | ConvertFrom-Json).state | Should -Be 'Running'
        $again | Should -Be $first
        ($second | ConvertFrom-Json).state | Should -Be 'Running'
        $second | Should -Not -Be $first

        (& $source -Confirm:$false).Status | Should -Be 'Unchanged'
        (& $source -Remove -Confirm:$false).Status | Should -Be 'Removed'
        (Get-WsrWatchedService | ConvertFrom-Json).state | Should -Be 'Unknown'
    }
}
