#requires -Version 7.4

$RepositoryRoot = Split-Path -Parent $PSScriptRoot
$Applications = @(
    @{
        Name         = 'Web'
        AssemblyPath = Join-Path $RepositoryRoot 'src/WindowsScriptRunner.Web/bin/Release/net10.0/WindowsScriptRunner.Web.dll'
        EnvironmentOverride = @{
            WindowsAuthorization__AdministratorGroupSids__0 = 'S-1-1-0'
        }
        LowerPriorityEnvironmentOverride = @{
            WindowsAuthorization__AdministratorGroupSids__0 = 'not-a-sid'
        }
        CommandLineOverride = '--WindowsAuthorization:AdministratorGroupSids:0=S-1-1-0'
        ExpectedFailure = 'AdministratorGroupSids cannot contain'
    }
    @{
        Name         = 'Worker'
        AssemblyPath = Join-Path $RepositoryRoot 'src/WindowsScriptRunner.Worker/bin/Release/net10.0/WindowsScriptRunner.Worker.dll'
        EnvironmentOverride = @{
            Worker__NodeId = '00000000-0000-0000-0000-000000000000'
        }
        LowerPriorityEnvironmentOverride = @{
            Worker__NodeId = 'not-a-guid'
        }
        CommandLineOverride = '--Worker:NodeId=00000000-0000-0000-0000-000000000000'
        ExpectedFailure = 'NodeId must be a non-empty GUID'
    }
)

BeforeAll {
    $RepositoryRoot = Split-Path -Parent $PSScriptRoot
    $DotnetPath = Get-Command -Name dotnet -CommandType Application -ErrorAction Stop |
        Select-Object -First 1 -ExpandProperty Source
    . (Join-Path $RepositoryRoot 'Setup-TestEnvironment.ps1')

    function Invoke-ExternalConfigurationProcess {
        param(
            [Parameter(Mandatory)]
            [PSCustomObject] $Application,

            [Parameter(Mandatory)]
            [string] $ConfigurationPath,

            [string[]] $Arguments = @(),

            [hashtable] $Environment = @{}
        )

        $StartInfo = [System.Diagnostics.ProcessStartInfo]::new()
        $StartInfo.FileName = $DotnetPath
        $StartInfo.WorkingDirectory = Split-Path -Parent $Application.AssemblyPath
        $StartInfo.UseShellExecute = $false
        $StartInfo.RedirectStandardOutput = $true
        $StartInfo.RedirectStandardError = $true
        $StartInfo.ArgumentList.Add($Application.AssemblyPath)
        foreach ($Argument in $Arguments) {
            $StartInfo.ArgumentList.Add($Argument)
        }

        [void] $StartInfo.Environment.Remove('WindowsScriptRunnerConfig')
        foreach ($Name in @(
                'ASPNETCORE_ENVIRONMENT', 'DOTNET_ENVIRONMENT',
                'ConnectionStrings__WindowsScriptRunner', 'Persistence__ApplyMigrationsOnStartup',
                'WindowsAuthorization__AdministratorGroupSids__0', 'Worker__AllowEphemeralNodeId',
                'Worker__NodeId', 'Automation__LocalHostInventory__Enabled',
                'Automation__LocalHostInventory__RegisterOnStartup'
            )) {
            [void] $StartInfo.Environment.Remove($Name)
        }
        $StartInfo.Environment['WindowsScriptRunnerConfig'] = $ConfigurationPath
        foreach ($Entry in $Environment.GetEnumerator()) {
            $StartInfo.Environment[$Entry.Key] = $Entry.Value
        }

        $Process = [System.Diagnostics.Process]::new()
        $Process.StartInfo = $StartInfo
        try {
            [void] $Process.Start()
            $StandardOutput = $Process.StandardOutput.ReadToEndAsync()
            $StandardError = $Process.StandardError.ReadToEndAsync()
            $TimedOut = -not $Process.WaitForExit(10000)
            if ($TimedOut) {
                $Process.Kill($true)
                $Process.WaitForExit()
            }

            [PSCustomObject]@{
                TimedOut = $TimedOut
                ExitCode = $Process.ExitCode
                Output   = "{0}`n{1}" -f $StandardOutput.GetAwaiter().GetResult(), $StandardError.GetAwaiter().GetResult()
            }
        }
        finally {
            $Process.Dispose()
        }
    }

    function Get-ExternalConfigurationJson {
        param(
            [Parameter(Mandatory)]
            [PSCustomObject] $Application
        )

        $Configuration = @{
            ConnectionStrings = @{
                WindowsScriptRunner = 'Server=localhost;Database=WindowsScriptRunnerExternalConfigurationTests;Integrated Security=true;Encrypt=false;TrustServerCertificate=false'
            }
        }
        if ($Application.Name -eq 'Web') {
            $Configuration.WindowsAuthorization = @{
                AdministratorGroupSids = @('S-1-5-32-544')
            }
        }
        else {
            $Configuration.Worker = @{
                NodeId = 'a3a830f7-3e8d-4a1c-a7e5-b8998b413cfc'
            }
        }

        $Configuration | ConvertTo-Json -Depth 5
    }
}

Describe 'Setup-TestEnvironment safety' {
    It 'does not modify an existing configuration under WhatIf' {
        $ConfigurationPath = Join-Path $TestDrive 'existing.json'
        '{"Worker":{"NodeId":"preserved"}}' | Set-Content -LiteralPath $ConfigurationPath -Encoding utf8NoBOM
        $OriginalContent = Get-Content -Raw -LiteralPath $ConfigurationPath

        Write-AtomicJson -LiteralPath $ConfigurationPath -InputObject @{ Worker = @{ NodeId = 'replacement' } } -WhatIf

        (Get-Content -Raw -LiteralPath $ConfigurationPath) | Should -Be $OriginalContent
    }

    It 'reuses its restricted state directory and rejects one with inherited permissions' {
        $StateDirectory = Join-Path $TestDrive 'state'
        Initialize-StateDirectory $StateDirectory -Confirm:$false
        # Reapplying the ACL needs SeSecurityPrivilege, which a non-elevated rerun does not have.
        { Initialize-StateDirectory $StateDirectory -Confirm:$false } | Should -Not -Throw

        $Inherited = (New-Item -ItemType Directory -Path (Join-Path $TestDrive 'inherited')).FullName
        { Initialize-StateDirectory $Inherited -Confirm:$false } | Should -Throw '*inherits permissions*'
    }

    It 'discovers migrations while WhatIf is active' {
        $RepositoryRoot = Split-Path -Parent $PSScriptRoot
        $PreviousWhatIfPreference = $WhatIfPreference
        try {
            $WhatIfPreference = $true
            $Migrations = @(Get-ExpectedMigration -RepositoryRoot $RepositoryRoot)
        }
        finally {
            $WhatIfPreference = $PreviousWhatIfPreference
        }

        $Migrations | Should -Contain '20260729175606_InitialSqlServerPersistence'
    }

    It 'does not stop an unmanaged process record' {
        Mock Get-ManagedProcess { $null }
        Mock Stop-Process {}

        $Changed = Stop-ManagedApplication -Name 'Web' -Record ([PSCustomObject]@{ Id = 42 }) -Confirm:$false

        $Changed | Should -BeFalse
        Should -Invoke Stop-Process -Times 0 -Exactly
    }

    It 'treats a missing process-record field as absent' {
        $Value = Get-ObjectProperty -InputObject ([PSCustomObject]@{}) -Name 'StartedUtc'

        $Value | Should -BeNullOrEmpty
        { Get-ManagedProcess ([PSCustomObject]@{}) } | Should -Not -Throw
    }

    It 'recognizes a saved process after a JSON round trip and rejects a reused PID' {
        $path = Join-Path $TestDrive 'process.json'
        @{
            Id = 42
            StartedUtc = '2026-09-07T00:00:00.4567890Z'
            ExecutablePath = 'C:\tools\dotnet.exe'
            ApplicationPath = 'C:\apps\WindowsScriptRunner.Web.dll'
            ConfigurationPath = 'C:\state\app.json'
        } | ConvertTo-Json | Set-Content -LiteralPath $path
        $record = Read-JsonFile $path
        Mock Get-Process { [PSCustomObject]@{ Id = 42 } }
        Mock Get-CimInstance {
            [PSCustomObject]@{
                ExecutablePath = 'C:\tools\dotnet.exe'
                CreationDate = [datetime]'2026-09-07T00:00:00.4567890Z'
                CommandLine = 'dotnet.exe C:\apps\WindowsScriptRunner.Web.dll --TestEnvironment:ConfigurationPath=C:\state\app.json'
            }
        }
        (Get-ManagedProcess $record).Id | Should -Be 42
        $record.StartedUtc = '2026-09-07T00:00:00.4607890Z'
        Get-ManagedProcess $record | Should -BeNullOrEmpty
    }

    It 'does not match a live PID when its command names a different application' {
        $Record = [PSCustomObject]@{
            Id = 42
            StartedUtc = '2026-09-07T00:00:00.0000000Z'
            ExecutablePath = 'C:\tools\dotnet.exe'
            ApplicationPath = 'C:\apps\WindowsScriptRunner.Web.dll'
            ConfigurationPath = 'C:\state\appsettings.TestEnvironment.json'
        }
        Mock Get-Process { [PSCustomObject]@{ Id = 42 } }
        Mock Get-CimInstance {
            [PSCustomObject]@{
                ExecutablePath = 'C:\tools\dotnet.exe'
                CreationDate = [datetime]'2026-09-07T00:00:00Z'
                CommandLine = '"C:\tools\dotnet.exe" "C:\apps\unrelated.dll" "--TestEnvironment:ConfigurationPath=C:\state\appsettings.TestEnvironment.json"'
            }
        }

        (Get-ManagedProcess $Record) | Should -BeNullOrEmpty
    }

    It 'does not write configuration or start applications when SQL discovery fails' {
        Mock Resolve-DotNetExecutable { 'dotnet.exe' }
        Mock Get-Command { [PSCustomObject]@{ Source = 'sqlcmd.exe' } } -ParameterFilter { $Name -eq 'sqlcmd.exe' }
        Mock Invoke-SqlCommand { throw 'Controlled SQL connectivity failure.' }
        Mock Write-AtomicJson {}
        Mock Start-ManagedApplication {}

        {
            Invoke-TestEnvironmentSetup -InvocationParameters @{
                DatabaseName = 'WindowsScriptRunnerTest'
                AdministratorGroup = 'BUILTIN\Administrators'
                WebPort = 7127
            } -RequestedAction Start -RequestedSqlServer localhost `
                -RequestedDatabaseName WindowsScriptRunnerTest -RequestedAdministratorGroup 'BUILTIN\Administrators' `
                -RequestedWebPort 7127 -TimeoutSeconds 15 -Confirm:$false
        } | Should -Throw '*Controlled SQL connectivity failure.*'

        Should -Invoke Write-AtomicJson -Times 0 -Exactly
        Should -Invoke Start-ManagedApplication -Times 0 -Exactly
    }

    It 'reports a missing sqlcmd executable before SQL or application side effects' {
        Mock Resolve-DotNetExecutable { 'dotnet.exe' }
        Mock Get-Command { $null } -ParameterFilter { $Name -eq 'sqlcmd.exe' }
        Mock Invoke-SqlCommand {}
        Mock Write-AtomicJson {}
        Mock Start-ManagedApplication {}

        {
            Invoke-TestEnvironmentSetup -InvocationParameters @{
                DatabaseName = 'WindowsScriptRunnerTest'
                AdministratorGroup = 'BUILTIN\Administrators'
                WebPort = 7127
            } -RequestedAction Start -RequestedSqlServer localhost `
                -RequestedDatabaseName WindowsScriptRunnerTest -RequestedAdministratorGroup 'BUILTIN\Administrators' `
                -RequestedWebPort 7127 -TimeoutSeconds 15 -Confirm:$false
        } | Should -Throw '*sqlcmd.exe was not found.*'

        Should -Invoke Invoke-SqlCommand -Times 0 -Exactly
        Should -Invoke Write-AtomicJson -Times 0 -Exactly
        Should -Invoke Start-ManagedApplication -Times 0 -Exactly
    }
}

Describe 'Inventory opt-in configuration' {
    BeforeAll {
        $Settings = @{
            ConnectionString = 'Server=localhost;Database=Test;Integrated Security=true'
            AdministratorGroupSid = 'S-1-5-32-544'
            WorkerNodeId = 'a3a830f7-3e8d-4a1c-a7e5-b8998b413cfc'
            WorkerName = 'Test Worker'
            ScriptRoot = 'C:\worker\automation'
            WorkingRoot = 'C:\state\Work'
        }
    }

    It 'keeps the queue, package, and request binding off by default' {
        $Configuration = Get-TestEnvironmentConfiguration @Settings -InventoryEnabled $false

        $Configuration.Worker.QueueProcessingEnabled | Should -BeFalse
        $Configuration.Automation.LocalHostInventory.Enabled | Should -BeFalse
        $Configuration.Automation.LocalHostInventory.RegisterOnStartup | Should -BeFalse
        $Configuration.Automation.LocalHostInventory.Contains('ApprovedWorkerNodeId') | Should -BeFalse
        $Configuration.Contains('PowerShellExecution') | Should -BeFalse
    }

    It 'enables the job and binds portal requests to the same Worker when opted in' {
        $Configuration = Get-TestEnvironmentConfiguration @Settings -InventoryEnabled $true

        $Configuration.Worker.QueueProcessingEnabled | Should -BeTrue
        $Configuration.Automation.LocalHostInventory.Enabled | Should -BeTrue
        $Configuration.Automation.LocalHostInventory.RegisterOnStartup | Should -BeTrue
        $Configuration.Automation.LocalHostInventory.ApprovedWorkerNodeId | Should -Be $Configuration.Worker.NodeId
        $Configuration.PowerShellExecution.AllowedScriptRoot | Should -Be $Settings.ScriptRoot
        $Configuration.PowerShellExecution.WorkingRoot | Should -Be $Settings.WorkingRoot
    }
}

Describe 'Development certificate selection' {
    BeforeAll {
        # In-memory only; the Windows certificate stores are never changed.
        function Get-LocalhostCertificate([int]$ValidDays) {
            $Key = [Security.Cryptography.RSA]::Create(2048)
            [Security.Cryptography.X509Certificates.CertificateRequest]::new(
                'CN=localhost', $Key, [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pkcs1
            ).CreateSelfSigned([datetimeoffset]::Now.AddDays(-2), [datetimeoffset]::Now.AddDays($ValidDays))
        }
        $Usable = Get-LocalhostCertificate 30
        $Newer = Get-LocalhostCertificate 60
        $Expired = Get-LocalhostCertificate -1
        $MissingKey = [pscustomobject]@{
            Subject = 'CN=localhost'; HasPrivateKey = $true; Thumbprint = 'MISSINGKEY'
            NotBefore = [datetime]::Now.AddDays(-1); NotAfter = [datetime]::Now.AddDays(10)
        }
    }

    It 'accepts a trusted certificate beside untrusted and keyless ones' {
        Test-DevelopmentCertificate -Certificate @($MissingKey, $Newer, $Usable) `
            -TrustedThumbprint @($Usable.Thumbprint, 'MISSINGKEY') | Should -BeTrue
    }

    It 'rejects missing, untrusted, expired, and keyless certificates' {
        Test-DevelopmentCertificate -Certificate @() -TrustedThumbprint @() | Should -BeFalse
        Test-DevelopmentCertificate -Certificate @($Usable) -TrustedThumbprint @($Newer.Thumbprint) | Should -BeFalse
        Test-DevelopmentCertificate -Certificate @($Expired) -TrustedThumbprint @($Expired.Thumbprint) | Should -BeFalse
        Test-DevelopmentCertificate -Certificate @($MissingKey) -TrustedThumbprint @('MISSINGKEY') | Should -BeFalse
    }
}

Describe 'Setup-TestEnvironment SDK resolver' {
    It 'uses the repository global.json to accept a newer patch and restores the caller location' {
        $DotnetHost = Resolve-DotNetExecutable -RepositoryRoot $RepositoryRoot
        $InstalledVersion = (& $DotnetHost --version).Trim()
        $VersionMatch = [regex]::Match($InstalledVersion, '^(?<Major>\d+)\.(?<Minor>\d+)\.(?<FeatureBand>\d)(?<Patch>\d{2})$')
        $VersionMatch.Success | Should -BeTrue
        $PinnedVersion = '{0}.{1}.{2}00' -f $VersionMatch.Groups['Major'].Value, $VersionMatch.Groups['Minor'].Value,
            $VersionMatch.Groups['FeatureBand'].Value

        $FixtureRepository = Join-Path $TestDrive 'sdk-fixture'
        $CallerDirectory = Join-Path $TestDrive 'caller'
        New-Item -ItemType Directory -Path $FixtureRepository, $CallerDirectory -Force | Out-Null
        @{
            sdk = @{
                version = $PinnedVersion
                rollForward = 'latestPatch'
                allowPrerelease = $false
            }
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $FixtureRepository 'global.json') -Encoding utf8NoBOM

        Mock Get-Command { [pscustomobject]@{ Source = $DotnetHost } } -ParameterFilter { $Name -eq 'dotnet.exe' }
        Push-Location $CallerDirectory
        try {
            $ResolvedHost = Resolve-DotNetExecutable -RepositoryRoot $FixtureRepository
            (Get-Location).Path | Should -Be $CallerDirectory
        }
        finally {
            Pop-Location
        }

        $ResolvedHost | Should -Be ([IO.Path]::GetFullPath($DotnetHost))
    }

    It 'falls through when an earlier dotnet host cannot resolve the repository policy' {
        $PreviousUserProfile = $env:USERPROFILE
        $PreviousProgramFiles = $env:ProgramFiles
        $BadHost = Join-Path $TestDrive 'unusable-dotnet.exe'
        $UserProfile = Join-Path $TestDrive 'sdk-user'
        $FallbackHost = Join-Path $UserProfile '.dotnet\dotnet.exe'
        New-Item -ItemType File -Path $BadHost -Force | Out-Null
        New-Item -ItemType Directory -Path (Split-Path -Parent $FallbackHost) -Force | Out-Null
        New-Item -ItemType File -Path $FallbackHost -Force | Out-Null
        try {
            $env:USERPROFILE = $UserProfile
            $env:ProgramFiles = ''
            Mock Get-Command { [pscustomobject]@{ Source = $BadHost } } -ParameterFilter { $Name -eq 'dotnet.exe' }
            Mock Invoke-NativeCommand {
                param($FilePath)
                if ($FilePath -eq $BadHost) {
                    throw 'The repository-pinned SDK is unavailable.'
                }
                @('10.0.303')
            }

            $ResolvedHost = Resolve-DotNetExecutable -RepositoryRoot $TestDrive

            $ResolvedHost | Should -Be ([IO.Path]::GetFullPath($FallbackHost))
            Should -Invoke Invoke-NativeCommand -ParameterFilter { $FilePath -eq $BadHost } -Times 1 -Exactly
            Should -Invoke Invoke-NativeCommand -ParameterFilter { $FilePath -eq $FallbackHost } -Times 1 -Exactly
        }
        finally {
            $env:USERPROFILE = $PreviousUserProfile
            $env:ProgramFiles = $PreviousProgramFiles
        }
    }
}

Describe 'Managed application launch environment' {
    It 'removes inherited settings for <Name> and restores parent state' -ForEach @(
        @{ Name = 'Web'; ParentAllowEphemeralNodeId = 'true' }
        @{ Name = 'Worker'; ParentAllowEphemeralNodeId = '' }
    ) {
        param($Name, $ParentAllowEphemeralNodeId)

        $PowerShellPath = Get-Command -Name pwsh -CommandType Application -ErrorAction Stop |
            Select-Object -First 1 -ExpandProperty Source
        $CaptureScript = Join-Path $TestDrive "$Name-capture-environment.ps1"
        $CapturePath = Join-Path $TestDrive "$Name-environment.json"
        $ConfigurationPath = Join-Path $TestDrive "$Name-configuration.json"
        $LogDirectory = Join-Path $TestDrive "$Name-logs"
        @'
param(
    [string]$CapturePath,
    [Parameter(ValueFromRemainingArguments)]
    [string[]]$Remaining
)

$result = [ordered]@{}
foreach ($name in @(
        'Worker__AllowEphemeralNodeId', 'Worker__NodeId',
        'Automation__LocalHostInventory__Enabled', 'Automation__LocalHostInventory__RegisterOnStartup',
        'ASPNETCORE_ENVIRONMENT', 'WindowsScriptRunnerConfig'
    )) {
    $result[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$result | ConvertTo-Json | Set-Content -LiteralPath $CapturePath -Encoding utf8NoBOM
Start-Sleep -Seconds 10
'@ | Set-Content -LiteralPath $CaptureScript -Encoding utf8NoBOM
        '{}' | Set-Content -LiteralPath $ConfigurationPath -Encoding utf8NoBOM
        New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null

        $EnvironmentNames = @(
            'Worker__AllowEphemeralNodeId', 'Worker__NodeId',
            'Automation__LocalHostInventory__Enabled', 'Automation__LocalHostInventory__RegisterOnStartup',
            'ASPNETCORE_ENVIRONMENT', 'WindowsScriptRunnerConfig'
        )
        $OriginalEnvironment = @{}
        foreach ($EnvironmentName in $EnvironmentNames) {
            $OriginalEnvironment[$EnvironmentName] = [Environment]::GetEnvironmentVariable($EnvironmentName, 'Process')
        }
        $ProcessId = $null
        try {
            [Environment]::SetEnvironmentVariable('Worker__AllowEphemeralNodeId', $ParentAllowEphemeralNodeId, 'Process')
            [Environment]::SetEnvironmentVariable('Automation__LocalHostInventory__Enabled', 'true', 'Process')
            [Environment]::SetEnvironmentVariable('ASPNETCORE_ENVIRONMENT', '', 'Process')
            [Environment]::SetEnvironmentVariable('WindowsScriptRunnerConfig', 'C:\caller\conflicting.json', 'Process')
            foreach ($EnvironmentName in @('Worker__NodeId', 'Automation__LocalHostInventory__RegisterOnStartup')) {
                Remove-Item -LiteralPath "Env:$EnvironmentName" -ErrorAction SilentlyContinue
            }

            $Record = Start-ManagedApplication -Name $Name -DotNetPath $PowerShellPath -ApplicationPath $CaptureScript `
                -RepositoryRoot $TestDrive -ConfigurationPath $ConfigurationPath -ArgumentList @('-CapturePath', $CapturePath) `
                -LogDirectory $LogDirectory -Confirm:$false
            $ProcessId = $Record.Id
            $Deadline = [datetime]::UtcNow.AddSeconds(5)
            while (-not (Test-Path -LiteralPath $CapturePath -PathType Leaf) -and [datetime]::UtcNow -lt $Deadline) {
                Start-Sleep -Milliseconds 50
            }

            Test-Path -LiteralPath $CapturePath -PathType Leaf | Should -BeTrue
            $ChildEnvironment = Get-Content -Raw -LiteralPath $CapturePath | ConvertFrom-Json
            foreach ($EnvironmentName in $EnvironmentNames | Where-Object { $_ -ne 'WindowsScriptRunnerConfig' }) {
                ($null -eq $ChildEnvironment.$EnvironmentName) | Should -BeTrue
            }
            $ChildEnvironment.WindowsScriptRunnerConfig | Should -Be $ConfigurationPath

            [Environment]::GetEnvironmentVariable('Worker__AllowEphemeralNodeId', 'Process') | Should -Be $ParentAllowEphemeralNodeId
            [Environment]::GetEnvironmentVariable('Automation__LocalHostInventory__Enabled', 'Process') | Should -Be 'true'
            [Environment]::GetEnvironmentVariable('ASPNETCORE_ENVIRONMENT', 'Process') | Should -Be ''
            [Environment]::GetEnvironmentVariable('WindowsScriptRunnerConfig', 'Process') | Should -Be 'C:\caller\conflicting.json'
            foreach ($EnvironmentName in @('Worker__NodeId', 'Automation__LocalHostInventory__RegisterOnStartup')) {
                ($null -eq [Environment]::GetEnvironmentVariable($EnvironmentName, 'Process')) | Should -BeTrue
            }
        }
        finally {
            if ($null -ne $ProcessId) {
                Stop-Process -Id $ProcessId -Force -ErrorAction SilentlyContinue
            }
            foreach ($EnvironmentName in $EnvironmentNames) {
                if ($null -eq $OriginalEnvironment[$EnvironmentName]) {
                    Remove-Item -LiteralPath "Env:$EnvironmentName" -ErrorAction SilentlyContinue
                }
                else {
                    [Environment]::SetEnvironmentVariable($EnvironmentName, $OriginalEnvironment[$EnvironmentName], 'Process')
                }
            }
        }
    }
}

Describe 'Managed application startup diagnostics' {
    It 'reports application log paths when a child exits immediately' {
        $CommandPath = $env:ComSpec
        $ExitScript = Join-Path $TestDrive 'exit-immediately.cmd'
        $ConfigurationPath = Join-Path $TestDrive 'startup-configuration.json'
        $LogDirectory = Join-Path $TestDrive 'startup-logs'
        "@echo off`necho controlled child failure 1>&2`nexit /b 17" |
            Set-Content -LiteralPath $ExitScript -Encoding ascii
        '{}' | Set-Content -LiteralPath $ConfigurationPath -Encoding utf8NoBOM
        New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null

        $Failure = $null
        try {
            Start-ManagedApplication -Name 'Worker' -DotNetPath $CommandPath -ApplicationPath $ExitScript `
                -RepositoryRoot $TestDrive -ConfigurationPath $ConfigurationPath -ArgumentList @('/c') `
                -LogDirectory $LogDirectory -Confirm:$false
        }
        catch {
            $Failure = $_
        }

        $Failure | Should -Not -BeNullOrEmpty
        $Failure.Exception.Message | Should -Match 'exit'
        $Failure.Exception.Message | Should -Match ([regex]::Escape($LogDirectory))
    }
}

Describe 'Test environment readiness diagnostics' {
    It 'fails fast with the exited Web application log path' {
        $WebRecord = [pscustomobject]@{
            Id = 101
            StandardOutputLog = 'C:\logs\web.stdout.log'
            StandardErrorLog = 'C:\logs\web.stderr.log'
        }
        $WorkerRecord = [pscustomobject]@{
            Id = 102
            StandardOutputLog = 'C:\logs\worker.stdout.log'
            StandardErrorLog = 'C:\logs\worker.stderr.log'
        }
        Mock Get-ManagedProcess { $null } -ParameterFilter { $Record.Id -eq 101 }
        Mock Invoke-WebRequest {}
        Mock Invoke-SqlCommand {}

        $Failure = $null
        try {
            Wait-TestEnvironmentReadiness -PortalUrl 'https://localhost:7127' -SqlCmdPath 'sqlcmd.exe' `
                -ServerInstance localhost -Database WindowsScriptRunnerTest -WorkerNodeId ([guid]::NewGuid()) `
                -TimeoutSeconds 1 -PreviousHeartbeatUtc $null -WebRecord $WebRecord -WorkerRecord $WorkerRecord
        }
        catch {
            $Failure = $_
        }

        $Failure | Should -Not -BeNullOrEmpty
        $Failure.Exception.Message | Should -Match 'Web'
        $Failure.Exception.Message | Should -Match ([regex]::Escape($WebRecord.StandardErrorLog))
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
        Should -Invoke Invoke-SqlCommand -Times 0 -Exactly
    }

    It 'includes the last Web and SQL probe failures when readiness times out' {
        Mock Invoke-WebRequest { throw 'controlled Web readiness failure' }
        Mock Invoke-SqlCommand { throw 'controlled SQL readiness failure' }
        Mock Start-Sleep {}

        $Failure = $null
        try {
            Wait-TestEnvironmentReadiness -PortalUrl 'https://localhost:7127' -SqlCmdPath 'sqlcmd.exe' `
                -ServerInstance localhost -Database WindowsScriptRunnerTest -WorkerNodeId ([guid]::NewGuid()) `
                -TimeoutSeconds 0 -PreviousHeartbeatUtc $null
        }
        catch {
            $Failure = $_
        }

        $Failure | Should -Not -BeNullOrEmpty
        $Failure.Exception.Message | Should -Match 'controlled Web readiness failure'
        $Failure.Exception.Message | Should -Match 'controlled SQL readiness failure'
        $Failure.Exception.Message | Should -Match 'heartbeat'
    }

    It 'returns one structured result after a Worker heartbeat advances and probes the configured URL' {
        $WebRecord = [pscustomobject]@{ Id = 101 }
        $WorkerRecord = [pscustomobject]@{ Id = 102 }
        Mock Get-ManagedProcess { $Record }
        Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200 } }
        $Heartbeats = [System.Collections.Generic.Queue[string]]::new()
        $Heartbeats.Enqueue('2026-09-07T00:00:01.0000000Z')
        $Heartbeats.Enqueue('2026-09-07T00:00:02.0000000Z')
        Mock Invoke-SqlCommand {
            $Heartbeats.Dequeue()
        }
        Mock Start-Sleep {}

        $Result = @(Wait-TestEnvironmentReadiness -PortalUrl 'https://localhost:7127' -SqlCmdPath 'sqlcmd.exe' `
                -ServerInstance localhost -Database WindowsScriptRunnerTest -WorkerNodeId ([guid]::NewGuid()) `
                -TimeoutSeconds 5 -PreviousHeartbeatUtc '2026-09-07T00:00:00.0000000Z' `
                -WebRecord $WebRecord -WorkerRecord $WorkerRecord)

        $Result | Should -HaveCount 1
        $Result[0].WebReady | Should -BeTrue
        $Result[0].WorkerHeartbeatUtc | Should -Be '2026-09-07T00:00:02.0000000Z'
        Should -Invoke Invoke-WebRequest -ParameterFilter { $Uri -eq 'https://localhost:7127/health/ready' } -Times 2 -Exactly
    }
}

Describe 'WindowsScriptRunner external configuration' {
    It 'rejects a missing explicit configuration file for <Name>' -ForEach $Applications {
        param($Name, $AssemblyPath)

        $MissingPath = Join-Path $TestDrive "$Name-missing.json"
        $Application = [PSCustomObject]@{
            Name = $Name
            AssemblyPath = $AssemblyPath
        }

        $Result = Invoke-ExternalConfigurationProcess -Application $Application -ConfigurationPath $MissingPath

        $Result.TimedOut | Should -BeFalse
        $Result.ExitCode | Should -Not -Be 0
        $Result.Output | Should -Match ([regex]::Escape($MissingPath))
    }

    It 'rejects a relative explicit configuration path for <Name>' -ForEach $Applications {
        param($Name, $AssemblyPath)

        $Application = [PSCustomObject]@{
            Name = $Name
            AssemblyPath = $AssemblyPath
        }
        $Result = Invoke-ExternalConfigurationProcess -Application $Application -ConfigurationPath 'external.json'

        $Result.TimedOut | Should -BeFalse
        $Result.ExitCode | Should -Not -Be 0
        $Result.Output | Should -Match 'WindowsScriptRunnerConfig must be an absolute path to a JSON file.'
    }

    It 'gives environment configuration precedence over the explicit file for <Name>' -ForEach $Applications {
        param($Name, $AssemblyPath, $EnvironmentOverride, $ExpectedFailure)

        $ConfigurationPath = Join-Path $TestDrive "$Name-environment.json"
        $Application = [PSCustomObject]@{
            Name = $Name
            AssemblyPath = $AssemblyPath
        }
        Get-ExternalConfigurationJson -Application $Application |
            Set-Content -LiteralPath $ConfigurationPath -Encoding utf8NoBOM

        $Result = Invoke-ExternalConfigurationProcess -Application $Application -ConfigurationPath $ConfigurationPath -Environment $EnvironmentOverride

        $Result.TimedOut | Should -BeFalse
        $Result.ExitCode | Should -Not -Be 0
        $Result.Output | Should -Match $ExpectedFailure
    }

    It 'gives command-line configuration precedence over the explicit file for <Name>' -ForEach $Applications {
        param($Name, $AssemblyPath, $LowerPriorityEnvironmentOverride, $CommandLineOverride, $ExpectedFailure)

        $ConfigurationPath = Join-Path $TestDrive "$Name-command-line.json"
        $Application = [PSCustomObject]@{
            Name = $Name
            AssemblyPath = $AssemblyPath
        }
        Get-ExternalConfigurationJson -Application $Application |
            Set-Content -LiteralPath $ConfigurationPath -Encoding utf8NoBOM

        $Result = Invoke-ExternalConfigurationProcess -Application $Application -ConfigurationPath $ConfigurationPath -Environment $LowerPriorityEnvironmentOverride -Arguments $CommandLineOverride

        $Result.TimedOut | Should -BeFalse
        $Result.ExitCode | Should -Not -Be 0
        $Result.Output | Should -Match $ExpectedFailure
    }
}
