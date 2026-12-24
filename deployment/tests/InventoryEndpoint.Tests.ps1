Describe 'Inventory endpoint' {
    BeforeAll {
        $script:jeaRoot = Join-Path (Split-Path -Parent $PSScriptRoot) 'jea'
        Import-Module (Join-Path $jeaRoot 'WindowsScriptRunner.Inventory\WindowsScriptRunner.Inventory.psd1') -Force
    }

    AfterAll {
        Remove-Module WindowsScriptRunner.Inventory -Force
    }

    It 'offers one function without parameters' {
        $commands = @((Get-Module WindowsScriptRunner.Inventory).ExportedCommands.Values)

        $commands.Name | Should -Be 'Get-WsrServerInventory'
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

    It 'returns the inventory from the registered session and offers nothing else' {
        $path = Join-Path $TestDrive 'endpoint.pssc'
        & (Join-Path $jeaRoot 'New-WsrInventoryConfiguration.ps1') -Path $path -CollectorAccount 'CONTOSO\worker$'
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
            foreach ($command in 'Get-WsrServerInventory', 'Get-CimInstance', 'ConvertTo-Json', 'Add-Type',
                'Invoke-Expression', 'Import-Module', 'Get-Command') {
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

        ($results['Get-WsrServerInventory'] | ConvertFrom-Json).schemaVersion | Should -Be '1.0'
        $results.Remove('Get-WsrServerInventory')
        $results.Values | Select-Object -Unique | Should -Be 'CommandNotFoundException'
    }

    It 'refuses to register outside the expected domain' {
        $register = Join-Path $jeaRoot 'Register-WsrInventoryEndpoint.ps1'

        { & $register -CollectorAccount 'CONTOSO\worker$' -ExpectedDomain 'other.invalid' -AllowUnsignedModule -WhatIf } |
            Should -Throw '*not in the domain other.invalid*'
    }

    It 'refuses to remove the endpoint from another server' {
        $unregister = Join-Path $jeaRoot 'Unregister-WsrInventoryEndpoint.ps1'

        { & $unregister -ExpectedMachineGuid ([Guid]::NewGuid()) -WhatIf } |
            Should -Throw '*does not match this computer*'
    }
}
