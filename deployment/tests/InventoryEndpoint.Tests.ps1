Describe 'Inventory endpoint' {
    BeforeDiscovery {
        $script:endpoints = @(
            @{ Endpoint = 'Inventory'; Function = 'Get-WsrServerInventory' }
            @{ Endpoint = 'ServiceWatch'; Function = 'Get-WsrWatchedService' }
        )
    }

    BeforeAll {
        $script:jeaRoot = Join-Path (Split-Path -Parent $PSScriptRoot) 'jea'
        foreach ($endpoint in 'Inventory', 'ServiceWatch') {
            Import-Module (Join-Path $jeaRoot "WindowsScriptRunner.$endpoint\WindowsScriptRunner.$endpoint.psd1") -Force
        }
    }

    AfterAll {
        Remove-Module WindowsScriptRunner.Inventory, WindowsScriptRunner.ServiceWatch -Force
    }

    It '<Endpoint> offers one function without parameters' -ForEach $endpoints {
        $commands = @((Get-Module "WindowsScriptRunner.$Endpoint").ExportedCommands.Values)

        $commands.Name | Should -Be $Function
        $commands[0].ParameterSets[0].Parameters.Name |
            Where-Object { $_ -notin [Management.Automation.PSCmdlet]::CommonParameters } | Should -BeNullOrEmpty
    }

    It 'returns the document the Worker accepts' {
        $answer = @(Get-WsrServerInventory)

        $answer.Count | Should -Be 1
        [Text.Encoding]::UTF8.GetByteCount($answer[0]) | Should -BeLessThan 8192
        $inventory = $answer[0] | ConvertFrom-Json
        # RemoteServerInventoryReportParser requires exactly these fields.
        $inventory.PSObject.Properties.Name | Should -Be @(
            'schemaVersion', 'computerName', 'osName', 'osEdition', 'build', 'revision', 'lastUpdateDate',
            'lastStartUtc', 'restartPending')
        $inventory.build | Should -BeGreaterThan 0
        $inventory.restartPending | Should -BeOfType [bool]
        $answer[0] | Should -Match '"lastStartUtc":"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ"'
        $answer[0] | Should -Match '"lastUpdateDate":(null|"\d{4}-\d\d-\d\d")'
    }

    It 'returns the state of the service only when it is certain' -ForEach @(
        @{ State = 'Running'; Expected = 'Running'; Created = '"2026-12-26T12:34:56.1234560Z"' }
        @{ State = 'Running'; Expected = 'Unknown'; Created = 'null'; ProcessHasEnded = $true }
        @{ State = 'Stopped'; Expected = 'Stopped'; Created = 'null' }
        @{ State = 'Start Pending'; Expected = 'Unknown'; Created = 'null' }
        @{ State = 'Stop Pending'; Expected = 'Unknown'; Created = 'null' }
        @{ State = $null; Expected = 'Unknown'; Created = 'null' }
    ) {
        $service = if ($State) { [pscustomobject]@{ State = $State; ProcessId = 42 } }
        $process = if (-not $ProcessHasEnded) {
            [pscustomobject]@{ CreationDate = ([datetime]'2026-12-26T12:34:56.123456Z').ToLocalTime() }
        }
        Mock Get-CimInstance { $service } -ModuleName WindowsScriptRunner.ServiceWatch -ParameterFilter {
            $ClassName -eq 'Win32_Service' -and $Filter -eq "Name='WsrDummy'"
        }
        Mock Get-CimInstance { $process } -ModuleName WindowsScriptRunner.ServiceWatch -ParameterFilter {
            $ClassName -eq 'Win32_Process' -and $Filter -eq 'ProcessId=42'
        }

        $answer = @(Get-WsrWatchedService)

        # ServiceWatchReportParser requires exactly these fields.
        $answer.Count | Should -Be 1
        ($answer[0] | ConvertFrom-Json).PSObject.Properties.Name | Should -Be @(
            'schemaVersion', 'computerName', 'serviceName', 'state', 'processCreatedUtc')
        $answer[0] | Should -BeLike "*`"serviceName`":`"WsrDummy`",`"state`":`"$Expected`",`"processCreatedUtc`":$Created}"
    }

    It '<Endpoint> answers from the registered session and offers nothing else' -ForEach $endpoints {
        $path = Join-Path $TestDrive "$Endpoint.pssc"
        & (Join-Path $jeaRoot 'New-WsrInventoryConfiguration.ps1') -Path $path -CollectorAccount 'CONTOSO\worker$' -Endpoint $Endpoint
        Test-PSSessionConfigurationFile -Path $path | Should -BeTrue
        $modulePath = $env:PSModulePath
        $env:PSModulePath = "$jeaRoot;$modulePath"
        try {
            $everyRole = [Func[string, bool]] { $true }
            $state = [Management.Automation.Runspaces.InitialSessionState]::CreateFromSessionConfigurationFile($path, $everyRole)
            # A remote session is as strict: an error while a module loads ends it.
            $state.ThrowOnRunspaceOpenError = $true
            $runspace = [RunspaceFactory]::CreateRunspace($state)
            $runspace.Open()
            $results = @{}
            foreach ($command in $Function, 'Get-CimInstance', 'ConvertTo-Json', 'Add-Type', 'Invoke-Expression',
                'Import-Module', 'Get-Command', 'Start-Service') {
                $shell = [powershell]::Create()
                $shell.Runspace = $runspace
                # Remote callers are limited to the visible commands in the same way.
                $results[$command] = try {
                    @($shell.AddCommand($command, $true).Invoke())
                }
                catch [Management.Automation.MethodInvocationException] {
                    $_.Exception.InnerException.GetType().Name
                }
                finally {
                    $shell.Dispose()
                }
            }
        }
        finally {
            $env:PSModulePath = $modulePath
            if ($runspace) { $runspace.Dispose() }
        }

        ($results[$Function] | ConvertFrom-Json).schemaVersion | Should -Be '1.0'
        $results.Remove($Function)
        $results.Values | Select-Object -Unique | Should -Be 'CommandNotFoundException'
    }

    It 'refuses to register outside the expected domain' {
        $register = Join-Path $jeaRoot 'Register-WsrInventoryEndpoint.ps1'

        { & $register -CollectorAccount 'CONTOSO\worker$' -ExpectedDomain 'other.invalid' -AllowUnsignedModule -WhatIf } |
            Should -Throw '*not in the domain other.invalid*'
    }

    It 'refuses to watch a service that <Reason>' -ForEach @(
        @{ Reason = 'is missing'; Message = '*Install-WsrDummyService.ps1 first*' }
        @{ Reason = 'shares its process'; Type = 'Share Process'; Message = '*shares its process or depends*' }
        @{ Reason = 'has an unsigned module'; Type = 'Own Process'; Message = '*is not signed by the certificate*' }
        @{ Reason = 'depends on others'; Type = 'Own Process'; DependsOn = 'RpcSs'; Message = '*shares its process or depends*' }
    ) {
        $watched = if ($Type) { [pscustomobject]@{ ServiceType = $Type } }
        $dependsOn = @($DependsOn | Where-Object { $_ })
        Mock Get-CimInstance { [pscustomobject]@{ PartOfDomain = $true; Domain = 'contoso.com' } } -ParameterFilter { $ClassName -eq 'Win32_ComputerSystem' }
        Mock Get-CimInstance { [pscustomobject]@{ ProductType = 3 } } -ParameterFilter { $ClassName -eq 'Win32_OperatingSystem' }
        Mock Get-CimInstance { $watched } -ParameterFilter { $ClassName -eq 'Win32_Service' }
        Mock Get-Service { [pscustomobject]@{ ServicesDependedOn = $dependsOn } }
        $register = Join-Path $jeaRoot 'Register-WsrInventoryEndpoint.ps1'

        { & $register -Endpoint ServiceWatch -CollectorAccount 'CONTOSO\worker$' -ExpectedDomain contoso.com -SignerThumbprint ('0' * 40) -WhatIf } |
            Should -Throw $Message
    }

    It 'has no way around the signature of the service watch module' {
        $register = Join-Path $jeaRoot 'Register-WsrInventoryEndpoint.ps1'

        { & $register -Endpoint ServiceWatch -CollectorAccount 'CONTOSO\worker$' -ExpectedDomain contoso.com -AllowUnsignedModule -WhatIf } |
            Should -Throw '*must be signed*'
    }

    It 'refuses to remove the endpoint from another server' {
        $unregister = Join-Path $jeaRoot 'Unregister-WsrInventoryEndpoint.ps1'

        { & $unregister -ExpectedMachineGuid ([Guid]::NewGuid()) -WhatIf } |
            Should -Throw '*does not match this computer*'
    }
}
