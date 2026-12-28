#requires -Version 7.4

<#
.SYNOPSIS
    Configures and runs WindowsScriptRunner in a local Windows test environment.
.DESCRIPTION
    Validates PowerShell, the repository-pinned .NET SDK and tools, a local SQL Server,
    an existing Windows administrator group, and the HTTPS port before changing state.
    Configuration, process records, and logs are kept under the current user's local
    application-data directory. Existing databases require explicit adoption and are
    never dropped, reset, or seeded. Start is idempotent; Stop and Restart affect only
    processes whose executable, application, and start time match the saved record.
.PARAMETER Action
    Start, Stop, or Restart the managed Web and Worker processes. The default is Start.
.PARAMETER SqlServer
    Local SQL Server host with an optional instance or port. Defaults to localhost,
    which selects the default MSSQLSERVER instance. LocalDB is rejected.
.PARAMETER DatabaseName
    Test database name. When omitted, the saved value is reused or the user is prompted.
.PARAMETER AdministratorGroup
    Existing local or domain Windows group whose SID authorizes portal administration.
    When omitted, the saved value is reused or the user is prompted.
.PARAMETER WebPort
    Local HTTPS port for the portal. Defaults to 7127 or the saved value.
.PARAMETER ReadinessTimeoutSeconds
    Maximum time to wait for Web database readiness and a progressing Worker heartbeat.
.PARAMETER EnableInventory
    Opts in to the reviewed Local Host Inventory job: registers the package, enables Worker
    queue processing, and binds portal requests to this Worker. The choice is saved; use
    -EnableInventory:$false to turn it off again.
.PARAMETER AdoptExistingDatabase
    Explicitly adopts an existing, compatible database that this setup does not manage.
.EXAMPLE
    .\Setup-TestEnvironment.ps1

    Prompts for first-run values, migrates the selected test database, and starts both apps.
.EXAMPLE
    .\Setup-TestEnvironment.ps1 -Action Stop

    Stops only Web and Worker processes that match this setup's saved identity records.
.EXAMPLE
    .\Setup-TestEnvironment.ps1 -EnableInventory

    Also enables the inventory job, which can then be requested from the portal's Jobs page.
.EXAMPLE
    .\Setup-TestEnvironment.ps1 -WhatIf

    Performs discovery and validation, then reports the proposed state-changing operation.
.NOTES
    Requires Windows, PowerShell 7.4+, the SDK from global.json, sqlcmd, and local SQL
    access through Windows integrated authentication. The reviewed automation package and
    Worker queue processing stay disabled unless -EnableInventory is used. This script does
    not configure production.
#>

[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param(
    [ValidateSet('Start', 'Stop', 'Restart')]
    [string]$Action = 'Start',

    [ValidateNotNullOrEmpty()]
    [string]$SqlServer = 'localhost',

    [ValidatePattern('^[A-Za-z0-9_][A-Za-z0-9_$-]{0,127}$')]
    [string]$DatabaseName,

    [ValidateNotNullOrEmpty()]
    [string]$AdministratorGroup,

    [ValidateRange(1, 65535)]
    [int]$WebPort = 7127,

    [ValidateRange(15, 600)]
    [int]$ReadinessTimeoutSeconds = 90,

    [switch]$EnableInventory,

    [switch]$AdoptExistingDatabase
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-NativeCommand {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$FilePath,

        [Parameter(Mandatory)]
        [string[]]$ArgumentList,

        [string]$FailureDescription = $FilePath,

        [string]$WorkingDirectory
    )

    if ($WorkingDirectory) {
        Push-Location -LiteralPath $WorkingDirectory
    }
    try {
        $output = @(& $FilePath @ArgumentList 2>&1)
        $exitCode = $LASTEXITCODE
    }
    finally {
        if ($WorkingDirectory) {
            Pop-Location
        }
    }

    if ($exitCode -ne 0) {
        $detail = ($output | ForEach-Object { $_.ToString() }) -join [Environment]::NewLine
        throw "$FailureDescription failed with exit code $exitCode.$([Environment]::NewLine)$detail"
    }

    return $output
}

function Resolve-DotNetExecutable {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$RepositoryRoot
    )

    $pathCommand = Get-Command 'dotnet.exe' -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    $candidates = @(
        if ($null -ne $pathCommand) { $pathCommand.Source }
        if ($env:USERPROFILE) { Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
        if ($env:ProgramFiles) { Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
    ) | Where-Object { $_ } | Select-Object -Unique

    foreach ($candidate in $candidates) {
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            continue
        }

        try {
            [void](Invoke-NativeCommand -FilePath $candidate -ArgumentList @('--version') `
                    -FailureDescription "Resolving the repository-pinned .NET SDK with '$candidate'" `
                    -WorkingDirectory $RepositoryRoot)
            return [IO.Path]::GetFullPath($candidate)
        }
        catch {
            Write-Verbose "The dotnet host candidate '$candidate' could not satisfy global.json: $($_.Exception.Message)"
        }
    }

    throw 'No installed dotnet host could resolve an SDK compatible with the repository global.json policy. Install a compatible SDK, then rerun setup.'
}

function Assert-LocalSqlServer {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$ServerInstance
    )

    if ($ServerInstance -match '(?i)localdb' -or $ServerInstance -match '[\x00-\x1f\x7f]') {
        throw 'SqlServer must identify a local SQL Server instance; LocalDB and control characters are not supported.'
    }

    $hostName = $ServerInstance -replace '(\\[^,]+|,[0-9]{1,5})$', ''
    $localNames = @('.', '(local)', 'localhost', '127.0.0.1', '::1', [Environment]::MachineName)
    if ($hostName -notin $localNames -or
        $ServerInstance -notmatch '^(?:\.|\(local\)|localhost|127\.0\.0\.1|::1|[^\\,\s]+)(?:\\[A-Za-z0-9_.$-]{1,128}|,[0-9]{1,5})?$') {
        throw "SqlServer '$ServerInstance' is not a supported local SQL Server host, instance, or port."
    }

    if ($ServerInstance -match ',(?<Port>[0-9]{1,5})$' -and
        ([int]$Matches.Port -lt 1 -or [int]$Matches.Port -gt 65535)) {
        throw 'The SQL Server port must be between 1 and 65535.'
    }
}

function Initialize-WindowsAccountLookup {
    if ('WindowsScriptRunner.NativeAccounts' -as [type]) {
        return
    }

    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace WindowsScriptRunner
{
    public enum SidNameUse { User = 1, Group = 2, Domain = 3, Alias = 4, WellKnownGroup = 5,
        DeletedAccount = 6, Invalid = 7, Unknown = 8, Computer = 9, Label = 10, LogonSession = 11 }

    public static class NativeAccounts
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool LookupAccountName(string systemName, string accountName,
            byte[] sid, ref uint sidSize, StringBuilder domain, ref uint domainSize,
            out SidNameUse accountType);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        public static string[] SplitCommandLine(string commandLine)
        {
            int count;
            IntPtr arguments = CommandLineToArgvW(commandLine, out count);
            if (arguments == IntPtr.Zero)
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                var result = new string[count];
                for (int index = 0; index < count; index++)
                {
                    result[index] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(arguments, index * IntPtr.Size));
                }
                return result;
            }
            finally
            {
                LocalFree(arguments);
            }
        }
    }
}
'@
}

function Resolve-WindowsGroup {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$Name
    )

    if ([string]::IsNullOrWhiteSpace($Name) -or $Name -match '[\x00-\x1f\x7f]') {
        throw 'AdministratorGroup must be a non-empty local or domain group name without control characters.'
    }

    Initialize-WindowsAccountLookup
    [uint32]$sidSize = 0
    [uint32]$domainSize = 0
    $accountType = [WindowsScriptRunner.SidNameUse]::Unknown
    [void][WindowsScriptRunner.NativeAccounts]::LookupAccountName(
        $null, $Name.Trim(), $null, [ref]$sidSize, $null, [ref]$domainSize, [ref]$accountType)
    if ([Runtime.InteropServices.Marshal]::GetLastWin32Error() -ne 122) {
        throw "Windows could not resolve administrator group '$Name'. Supply an existing local or domain group."
    }

    $sidBytes = [byte[]]::new($sidSize)
    $domain = [Text.StringBuilder]::new([int]$domainSize)
    if (-not [WindowsScriptRunner.NativeAccounts]::LookupAccountName(
            $null, $Name.Trim(), $sidBytes, [ref]$sidSize, $domain, [ref]$domainSize,
            [ref]$accountType)) {
        throw "Windows could not resolve administrator group '$Name': $([ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error()).Message)"
    }

    if ($accountType -notin @(
            [WindowsScriptRunner.SidNameUse]::Group,
            [WindowsScriptRunner.SidNameUse]::Alias,
            [WindowsScriptRunner.SidNameUse]::WellKnownGroup)) {
        throw "'$Name' resolves to $accountType, not a Windows group."
    }

    $sid = [Security.Principal.SecurityIdentifier]::new($sidBytes, 0)
    if ($sid.IsWellKnown([Security.Principal.WellKnownSidType]::WorldSid) -or
        $sid.IsWellKnown([Security.Principal.WellKnownSidType]::AnonymousSid) -or
        $sid.IsWellKnown([Security.Principal.WellKnownSidType]::LocalSystemSid) -or
        $sid.IsWellKnown([Security.Principal.WellKnownSidType]::LocalServiceSid) -or
        $sid.IsWellKnown([Security.Principal.WellKnownSidType]::NetworkServiceSid)) {
        throw "'$Name' is not permitted by the application's Windows authorization rules."
    }

    [pscustomobject]@{
        Name = $sid.Translate([Security.Principal.NTAccount]).Value
        Sid = $sid.Value
        Type = $accountType.ToString()
    }
}

function Invoke-SqlCommand {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$SqlCmdPath,

        [Parameter(Mandatory)]
        [string]$ServerInstance,

        [Parameter(Mandatory)]
        [string]$Database,

        [Parameter(Mandatory)]
        [string]$Query
    )

    $output = Invoke-NativeCommand -FilePath $SqlCmdPath -ArgumentList @(
        '-S', $ServerInstance,
        '-d', $Database,
        '-E', '-b', '-l', '5', '-t', '10', '-W', '-h', '-1', '-w', '65535', '-r', '1',
        '-Q', $Query
    ) -FailureDescription "SQL operation on $ServerInstance/$Database"
    return (($output | ForEach-Object { $_.ToString() }) -join [Environment]::NewLine).Trim()
}

function Get-ExpectedMigration {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$RepositoryRoot)

    return @(
        Get-ChildItem -LiteralPath (Join-Path $RepositoryRoot 'src\WindowsScriptRunner.Infrastructure\Persistence\Migrations') -File -Filter '*.cs' |
            Where-Object { $_.Name -match '^\d{14}_.+\.cs$' -and $_.Name -notlike '*.Designer.cs' } |
            Sort-Object Name |
            ForEach-Object { $_.BaseName }
    )
}

function Get-DatabaseInspection {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$SqlCmdPath,
        [Parameter(Mandatory)][string]$ServerInstance,
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][string[]]$ExpectedMigrations
    )

    $databaseLiteral = $Database.Replace("'", "''")
    $exists = Invoke-SqlCommand $SqlCmdPath $ServerInstance 'master' "SET NOCOUNT ON; SELECT CASE WHEN DB_ID(N'$databaseLiteral') IS NULL THEN 0 ELSE 1 END;"
    if ($exists -ne '1') {
        $canCreate = Invoke-SqlCommand $SqlCmdPath $ServerInstance 'master' "SET NOCOUNT ON; SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin') = 1 OR HAS_PERMS_BY_NAME(NULL, NULL, 'CREATE ANY DATABASE') = 1 THEN 1 ELSE 0 END;"
        return [pscustomobject]@{
            Exists = $false
            CanModify = $canCreate -eq '1'
            HasHistory = $false
            HasForeignTables = $false
            AppliedMigrations = @()
            DatabaseId = $null
        }
    }

    $canModify = Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin') = 1 OR IS_ROLEMEMBER('db_owner') = 1 OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CONTROL') = 1 THEN 1 ELSE 0 END;"
    $databaseId = Invoke-SqlCommand $SqlCmdPath $ServerInstance 'master' "SET NOCOUNT ON; SELECT CONVERT(nvarchar(36), database_guid) FROM sys.database_recovery_status WHERE database_id=DB_ID(N'$databaseLiteral');"
    $parsedDatabaseId = [guid]::Empty
    if (-not [guid]::TryParse($databaseId, [ref]$parsedDatabaseId) -or $parsedDatabaseId -eq [guid]::Empty) {
        throw "SQL Server did not return a stable database identifier for '$Database'. Verify VIEW DATABASE STATE access before adoption."
    }
    $databaseId = $parsedDatabaseId.ToString('D')
    $historyExists = Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT CASE WHEN OBJECT_ID(N'[wsr].[__EFMigrationsHistory]', N'U') IS NULL THEN 0 ELSE 1 END;"
    $tables = Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT CONCAT(QUOTENAME(s.name), '.', QUOTENAME(t.name)) FROM sys.tables t INNER JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0 AND NOT (s.name=N'wsr' AND t.name=N'__EFMigrationsHistory') ORDER BY s.name,t.name;"
    $applied = @(if ($historyExists -eq '1') {
            (Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database 'SET NOCOUNT ON; SELECT [MigrationId] FROM [wsr].[__EFMigrationsHistory] ORDER BY [MigrationId];') -split '\r?\n' |
                Where-Object { $_ }
        })

    $unknown = @($applied | Where-Object { $_ -notin $ExpectedMigrations })
    $expectedPrefix = @($ExpectedMigrations | Select-Object -First $applied.Count)
    if ($unknown.Count -gt 0 -or [string]::Join('|', $applied) -ne [string]::Join('|', $expectedPrefix)) {
        throw "Database '$Database' contains unknown or non-contiguous WindowsScriptRunner migration history. No changes were made."
    }

    $actualTables = @($tables -split '\r?\n' | Where-Object { $_ })
    $foreignTables = @($actualTables | Where-Object { $_ -notlike '[[]wsr[]].*' })
    if ($foreignTables.Count -gt 0) {
        throw "Database '$Database' contains tables outside the wsr schema and cannot be adopted by test setup: $($foreignTables -join ', ')"
    }
    if ($historyExists -ne '1' -and $actualTables.Count -gt 0) {
        throw "Database '$Database' contains user tables without WindowsScriptRunner migration history and cannot be adopted."
    }

    $initialTables = @(
        'AuditEvents', 'CredentialReferences', 'ScriptDefinitions', 'WorkerNodes',
        'AuditEventProperties', 'ScriptVersions', 'WorkerCapabilities', 'Jobs',
        'ScriptParameterDefinitions', 'ScriptVersionPhases', 'ScriptVersionReportFormats',
        'JobApprovals', 'JobExecutions', 'JobParameters', 'JobTargets',
        'ScriptParameterAllowedValues'
    )
    $expectedTables = if ($applied.Count -ge 1) { @($initialTables) } else { @() }
    if ($applied.Count -ge 2) { $expectedTables += 'JobLeases' }
    if ($applied.Count -ge 3) { $expectedTables += @('JobReports', 'LocalHostInventoryReports') }
    if ($applied.Count -ge 5) { $expectedTables += 'Servers' }
    if ($applied.Count -ge 6) { $expectedTables += 'ServerCollections' }
    if ($applied.Count -ge 7) { $expectedTables += 'PatchBaselines' }
    if ($applied.Count -ge 8) { $expectedTables += 'ServiceWatch' }
    $expectedQualifiedTables = @($expectedTables | Sort-Object | ForEach-Object { "[wsr].[$_]" })
    $sortedActualTables = @($actualTables | Sort-Object)
    if ([string]::Join('|', $sortedActualTables) -ne [string]::Join('|', $expectedQualifiedTables)) {
        throw "Database '$Database' tables do not match its WindowsScriptRunner migration history and cannot be adopted."
    }

    $foreignProgrammableObjects = Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database @"
SET NOCOUNT ON;
SELECT CONCAT(QUOTENAME(s.name), '.', QUOTENAME(o.name))
FROM sys.objects o
INNER JOIN sys.schemas s ON s.schema_id=o.schema_id
WHERE o.is_ms_shipped=0 AND o.type IN ('V','P','FN','IF','TF')
ORDER BY s.name,o.name;
"@
    if ($foreignProgrammableObjects) {
        throw "Database '$Database' contains views, procedures, or functions and cannot be adopted: $foreignProgrammableObjects"
    }

    $sequences = Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT CONCAT(QUOTENAME(s.name), '.', QUOTENAME(q.name)) FROM sys.sequences q INNER JOIN sys.schemas s ON s.schema_id=q.schema_id ORDER BY s.name,q.name;"
    $expectedSequences = if ($applied.Count -ge 2) { '[wsr].[JobLeaseFencingSequence]' } else { '' }
    if ($sequences -ne $expectedSequences) {
        throw "Database '$Database' sequences do not match its WindowsScriptRunner migration history."
    }

    $triggers = @((Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT CONCAT(QUOTENAME(OBJECT_SCHEMA_NAME(parent_id)), '.', QUOTENAME(name)) FROM sys.triggers WHERE parent_class=1 ORDER BY name;") -split '\r?\n' | Where-Object { $_ })
    $expectedTriggers = @(if ($applied.Count -ge 1) {
        (
            '[wsr].[TR_ScriptParameterAllowedValues_RequireEnum]',
            '[wsr].[TR_ScriptParameterDefinitions_ProtectAllowedValues]',
            '[wsr].[TR_ScriptVersionPhases_RequireDryRunForPublishedExecute]',
            '[wsr].[TR_ScriptVersions_RequireDryRunForPublishedExecute]'
        ) | Sort-Object
    })
    if ([string]::Join('|', @($triggers | Sort-Object)) -ne [string]::Join('|', $expectedTriggers)) {
        throw "Database '$Database' triggers do not match its WindowsScriptRunner migration history."
    }

    if ($applied.Count -gt 0) {
        $schemaEvidence = Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database @"
SET NOCOUNT ON;
SELECT CASE WHEN
    COL_LENGTH(N'wsr.WorkerNodes', N'Id') IS NOT NULL AND
    COL_LENGTH(N'wsr.WorkerNodes', N'LastHeartbeatUtc') IS NOT NULL AND
    COL_LENGTH(N'wsr.Jobs', N'Id') IS NOT NULL AND
    COL_LENGTH(N'wsr.Jobs', N'Status') IS NOT NULL
THEN 1 ELSE 0 END;
"@
        if ($schemaEvidence -ne '1') {
            throw "Database '$Database' is missing essential columns required by its WindowsScriptRunner migration history."
        }
    }
    if ($applied.Count -ge 2 -and
        (Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT CASE WHEN COL_LENGTH(N'wsr.JobLeases', N'LeaseId') IS NOT NULL AND COL_LENGTH(N'wsr.JobLeases', N'FencingToken') IS NOT NULL THEN 1 ELSE 0 END;") -ne '1') {
        throw "Database '$Database' is missing JobLeases columns required by its migration history."
    }
    if ($applied.Count -ge 3 -and
        (Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT CASE WHEN COL_LENGTH(N'wsr.JobReports', N'ReportType') IS NOT NULL AND COL_LENGTH(N'wsr.LocalHostInventoryReports', N'ReportId') IS NOT NULL THEN 1 ELSE 0 END;") -ne '1') {
        throw "Database '$Database' is missing reporting columns required by its migration history."
    }
    if ($applied.Count -ge 4 -and
        (Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT CASE WHEN COL_LENGTH(N'wsr.Jobs', N'AcceptedDryRunEvidenceSource') IS NOT NULL THEN 1 ELSE 0 END;") -ne '1') {
        throw "Database '$Database' is missing trusted dry-run evidence columns required by its migration history."
    }

    [pscustomobject]@{
        Exists = $true
        CanModify = $canModify -eq '1'
        HasHistory = $historyExists -eq '1'
        HasForeignTables = $false
        AppliedMigrations = $applied
        DatabaseId = $databaseId
    }
}

function Write-AtomicJson {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][string]$LiteralPath,
        [Parameter(Mandatory)][object]$InputObject
    )

    $temporaryPath = "$LiteralPath.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        if ($PSCmdlet.ShouldProcess($LiteralPath, 'Atomically write JSON configuration')) {
            $json = $InputObject | ConvertTo-Json -Depth 12
            [IO.File]::WriteAllText($temporaryPath, $json, [Text.UTF8Encoding]::new($false))
            [void](Get-Content -Raw -LiteralPath $temporaryPath | ConvertFrom-Json)
            [IO.File]::Move($temporaryPath, $LiteralPath, $true)
        }
    }
    finally {
        if (Test-Path -LiteralPath $temporaryPath) {
            Remove-Item -LiteralPath $temporaryPath -Force
        }
    }
}

function Read-JsonFile {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$LiteralPath)

    try {
        return Get-Content -Raw -LiteralPath $LiteralPath | ConvertFrom-Json
    }
    catch {
        throw "JSON state file '$LiteralPath' is invalid: $($_.Exception.Message)"
    }
}

function Get-ObjectProperty {
    [CmdletBinding()]
    param(
        [AllowNull()][object]$InputObject,
        [Parameter(Mandatory)][string]$Name
    )

    if ($null -eq $InputObject) {
        return $null
    }

    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) {
        return $null
    }
    return $property.Value
}

function Test-PathWithinRoot {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$LiteralPath,
        [Parameter(Mandatory)][string]$Root
    )

    $relative = [IO.Path]::GetRelativePath([IO.Path]::GetFullPath($Root), [IO.Path]::GetFullPath($LiteralPath))
    return -not [IO.Path]::IsPathRooted($relative) -and $relative -ne '..' -and
        -not $relative.StartsWith("..$([IO.Path]::DirectorySeparatorChar)", [StringComparison]::Ordinal)
}

function Assert-StateDirectorySecurity {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$LiteralPath)

    if (-not (Test-Path -LiteralPath $LiteralPath -PathType Container)) {
        return
    }

    $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $systemSid = [Security.Principal.SecurityIdentifier]::new(
        [Security.Principal.WellKnownSidType]::LocalSystemSid, $null)
    $allowedSids = @($currentSid.Value, $systemSid.Value)
    $acl = Get-Acl -LiteralPath $LiteralPath
    if (-not $acl.AreAccessRulesProtected) {
        throw "State directory '$LiteralPath' inherits permissions and is not safe to trust. Remove it or restrict it to the current user and SYSTEM."
    }

    $unexpectedAllows = foreach ($rule in $acl.Access) {
        if ($rule.AccessControlType -ne [Security.AccessControl.AccessControlType]::Allow) {
            continue
        }
        try {
            $ruleSid = $rule.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value
        }
        catch {
            $rule
            continue
        }
        if ($ruleSid -notin $allowedSids) {
            $rule
        }
    }
    if (@($unexpectedAllows).Count -gt 0) {
        throw "State directory '$LiteralPath' grants access to an identity other than the current user or SYSTEM. Its contents were not trusted."
    }

    $currentUserRule = @($acl.Access | Where-Object {
            $_.AccessControlType -eq [Security.AccessControl.AccessControlType]::Allow -and
            $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -eq $currentSid.Value -and
            ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::FullControl) -eq
                [Security.AccessControl.FileSystemRights]::FullControl
        })
    if ($currentUserRule.Count -eq 0) {
        throw "State directory '$LiteralPath' does not grant the current user full control."
    }
}

function ConvertTo-ProcessStartUtc {
    param([AllowNull()][object]$Value)

    # ConvertFrom-Json can already have parsed the round-trip timestamp.
    if ($Value -is [datetime]) {
        return $Value.ToUniversalTime()
    }
    $parsed = [datetime]::MinValue
    if ([datetime]::TryParse([string]$Value, [cultureinfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind, [ref]$parsed)) {
        return $parsed.ToUniversalTime()
    }
}

function Assert-ManagedProcessRecord {
    [CmdletBinding()]
    param(
        [AllowNull()][object]$Record,
        [Parameter(Mandatory)][ValidateSet('Web', 'Worker')][string]$Name,
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string]$StateRoot
    )

    if ($null -eq $Record) {
        return
    }

    $expectedApplication = Join-Path $RepositoryRoot "src\WindowsScriptRunner.$Name\bin\Release\net10.0\WindowsScriptRunner.$Name.dll"
    $id = Get-ObjectProperty $Record 'Id'
    $startedUtc = Get-ObjectProperty $Record 'StartedUtc'
    $executablePath = Get-ObjectProperty $Record 'ExecutablePath'
    $applicationPath = Get-ObjectProperty $Record 'ApplicationPath'
    $configurationPath = Get-ObjectProperty $Record 'ConfigurationPath'
    if ($null -eq $id -or [int64]$id -lt 1 -or
        $null -eq (ConvertTo-ProcessStartUtc $startedUtc) -or
        [IO.Path]::GetFileName([string]$executablePath) -ne 'dotnet.exe' -or
        -not ([IO.Path]::GetFullPath([string]$applicationPath)).Equals(
            [IO.Path]::GetFullPath($expectedApplication), [StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-PathWithinRoot ([string]$configurationPath) $StateRoot)) {
        throw "Saved $Name process identity is invalid and was not used."
    }
}

function Assert-StateRecord {
    [CmdletBinding()]
    param(
        [AllowNull()][object]$State,
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string]$StateRoot
    )

    if ($null -eq $State) {
        return
    }
    if ((Get-ObjectProperty $State 'Version') -ne 1 -or
        $null -eq (Get-ObjectProperty $State 'Processes') -or
        -not (Test-PathWithinRoot ([string](Get-ObjectProperty $State 'ConfigurationPath')) $StateRoot)) {
        throw 'Saved test-environment state has an unsupported or invalid structure.'
    }

    $processes = Get-ObjectProperty $State 'Processes'
    Assert-ManagedProcessRecord (Get-ObjectProperty $processes 'Web') 'Web' $RepositoryRoot $StateRoot
    Assert-ManagedProcessRecord (Get-ObjectProperty $processes 'Worker') 'Worker' $RepositoryRoot $StateRoot
}

function Get-ManagedProcess {
    [CmdletBinding()]
    param([Parameter(Mandatory)][AllowNull()][object]$Record)

    $id = Get-ObjectProperty $Record 'Id'
    $startedUtc = Get-ObjectProperty $Record 'StartedUtc'
    $executablePath = Get-ObjectProperty $Record 'ExecutablePath'
    $applicationPath = Get-ObjectProperty $Record 'ApplicationPath'
    $configurationPath = Get-ObjectProperty $Record 'ConfigurationPath'
    $recordedStartedUtc = ConvertTo-ProcessStartUtc $startedUtc
    if ($null -eq $Record -or $null -eq $id -or $null -eq $startedUtc -or
        -not $executablePath -or -not $applicationPath -or -not $configurationPath -or
        $null -eq $recordedStartedUtc) {
        return $null
    }

    $process = Get-Process -Id ([int]$id) -ErrorAction SilentlyContinue
    if ($null -eq $process) {
        return $null
    }

    Initialize-WindowsAccountLookup
    $actual = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$($process.Id)" -ErrorAction SilentlyContinue
    $arguments = @(if ($null -ne $actual -and $actual.CommandLine) {
            [WindowsScriptRunner.NativeAccounts]::SplitCommandLine([string]$actual.CommandLine)
        })
    $actualStartedUtc = if ($null -ne $actual) { ([datetime]$actual.CreationDate).ToUniversalTime() } else { [datetime]::MinValue }
    if ($null -eq $actual -or
        -not ([IO.Path]::GetFullPath([string]$actual.ExecutablePath)).Equals([IO.Path]::GetFullPath([string]$executablePath), [StringComparison]::OrdinalIgnoreCase) -or
        [Math]::Abs(($actualStartedUtc - $recordedStartedUtc).TotalMilliseconds) -gt 1 -or
        $arguments.Count -lt 2 -or
        -not ([IO.Path]::GetFullPath([string]$arguments[1])).Equals([IO.Path]::GetFullPath([string]$applicationPath), [StringComparison]::OrdinalIgnoreCase) -or
        "--TestEnvironment:ConfigurationPath=$configurationPath" -notin $arguments) {
        return $null
    }

    return $process
}

function ConvertTo-WindowsCommandLineArgument {
    [CmdletBinding()]
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Value)

    if ($Value.Length -gt 0 -and $Value -notmatch '[\s"]') {
        return $Value
    }

    $builder = [Text.StringBuilder]::new()
    [void]$builder.Append('"')
    $backslashes = 0
    foreach ($character in $Value.ToCharArray()) {
        if ($character -eq '\') {
            $backslashes++
            continue
        }
        if ($character -eq '"') {
            [void]$builder.Append(('\' * (($backslashes * 2) + 1)) -join '')
            [void]$builder.Append('"')
            $backslashes = 0
            continue
        }
        [void]$builder.Append(('\' * $backslashes) -join '')
        [void]$builder.Append($character)
        $backslashes = 0
    }
    [void]$builder.Append(('\' * ($backslashes * 2)) -join '')
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Stop-ManagedApplication {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][string]$Name,
        [AllowNull()][object]$Record
    )

    $process = if ($null -ne $Record) { Get-ManagedProcess $Record } else { $null }
    if ($null -eq $process) {
        return $false
    }

    if ($PSCmdlet.ShouldProcess("$Name process $($process.Id)", 'Stop managed test application')) {
        Stop-Process -Id $process.Id
        if (-not $process.WaitForExit(10000)) {
            throw "$Name process $($process.Id) did not stop within 10 seconds."
        }
        return $true
    }

    return $false
}

function Get-UsefulLogTail {
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string]$LiteralPath,
        [ValidateRange(1, 50)][int]$LineCount = 12,
        [ValidateRange(256, 8000)][int]$MaximumCharacters = 2000
    )

    if (-not (Test-Path -LiteralPath $LiteralPath -PathType Leaf)) {
        return ''
    }

    try {
        $firstLines = @(Get-Content -LiteralPath $LiteralPath -TotalCount 8 -ErrorAction Stop)
        $lastLines = @(Get-Content -LiteralPath $LiteralPath -Tail $LineCount -ErrorAction Stop)
        $text = (@($firstLines; if ($lastLines.Count -gt 0) { '[... last lines ...]' }; $lastLines) -join [Environment]::NewLine)
        $text = $text -replace '(?i)\b(Server|Data Source|Database|Initial Catalog|User ID|Password|Integrated Security|Encrypt|TrustServerCertificate)\s*=\s*[^;\r\n]*', '$1=<redacted>'
        if ($text.Length -gt $MaximumCharacters) {
            $separator = "$([Environment]::NewLine)[... truncated ...]$([Environment]::NewLine)"
            $sideLength = [Math]::Floor(($MaximumCharacters - $separator.Length) / 2)
            $text = $text.Substring(0, $sideLength) + $separator + $text.Substring($text.Length - $sideLength)
        }
        return $text
    }
    catch {
        return "<unable to read log: $($_.Exception.Message)>"
    }
}

function Start-ManagedApplication {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$DotNetPath,
        [Parameter(Mandatory)][string]$ApplicationPath,
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string]$ConfigurationPath,
        [Parameter(Mandatory)][string[]]$ArgumentList,
        [Parameter(Mandatory)][string]$LogDirectory
    )

    if (-not $PSCmdlet.ShouldProcess($Name, "Start managed test application $ApplicationPath")) {
        return $null
    }

    $stamp = [datetime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
    $stdout = Join-Path $LogDirectory "$($Name.ToLowerInvariant()).$stamp.stdout.log"
    $stderr = Join-Path $LogDirectory "$($Name.ToLowerInvariant()).$stamp.stderr.log"

    # Remove inherited application configuration before process creation; the saved JSON
    # and explicit command-line values remain the only authoritative test settings.
    $savedEnvironment = @{}
    $names = @(
        Get-ChildItem Env: |
            Where-Object { $_.Name -match '^(ConnectionStrings__WindowsScriptRunner|Persistence__|WindowsAuthorization__|Worker__|Automation__|WindowsScriptRunnerConfig$|ASPNETCORE_URLS$|ASPNETCORE_ENVIRONMENT$|DOTNET_ENVIRONMENT$)' } |
            ForEach-Object { $_.Name }
    )
    foreach ($environmentName in $names) {
        $savedEnvironment[$environmentName] = [Environment]::GetEnvironmentVariable($environmentName, 'Process')
    }

    try {
        foreach ($environmentName in $names) {
            Remove-Item -LiteralPath "Env:$environmentName" -Confirm:$false -WhatIf:$false
        }
        [Environment]::SetEnvironmentVariable('WindowsScriptRunnerConfig', $ConfigurationPath, 'Process')
        $processArguments = @($ApplicationPath) + $ArgumentList + "--TestEnvironment:ConfigurationPath=$ConfigurationPath"
        $encodedArguments = ($processArguments | ForEach-Object { ConvertTo-WindowsCommandLineArgument $_ }) -join ' '
        $process = Start-Process -FilePath $DotNetPath -ArgumentList $encodedArguments `
            -WorkingDirectory $RepositoryRoot -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    }
    finally {
        try {
            if (Test-Path -LiteralPath 'Env:WindowsScriptRunnerConfig') {
                Remove-Item -LiteralPath 'Env:WindowsScriptRunnerConfig' -Confirm:$false -WhatIf:$false
            }
        }
        finally {
            foreach ($entry in $savedEnvironment.GetEnumerator()) {
                [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
            }
        }
    }

    if ($process.WaitForExit(250)) {
        $tails = foreach ($path in @($stderr, $stdout)) {
            $tail = Get-UsefulLogTail $path
            if ($tail) { "$path`:$([Environment]::NewLine)$tail" }
        }
        $detail = if ($tails) { [Environment]::NewLine + ($tails -join [Environment]::NewLine) } else { '' }
        throw "$Name process exited immediately with code $($process.ExitCode). Logs: '$stdout', '$stderr'.$detail"
    }

    $process.Refresh()
    $actual = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$($process.Id)" -ErrorAction SilentlyContinue
    if ($null -eq $actual) {
        $process.Refresh()
        if (-not $process.HasExited) {
            try {
                $process.Kill()
                [void]$process.WaitForExit(5000)
            }
            catch {
                Write-Warning "The unverified $Name process could not be stopped: $($_.Exception.Message)"
            }
        }
        $tails = foreach ($path in @($stderr, $stdout)) {
            $tail = Get-UsefulLogTail $path
            if ($tail) { "$path`:$([Environment]::NewLine)$tail" }
        }
        $detail = if ($tails) { [Environment]::NewLine + ($tails -join [Environment]::NewLine) } else { '' }
        throw "$Name process identity could not be verified after launch. Logs: '$stdout', '$stderr'.$detail"
    }

    [pscustomobject]@{
        Id = $process.Id
        StartedUtc = ([datetime]$actual.CreationDate).ToUniversalTime().ToString('o')
        ExecutablePath = [IO.Path]::GetFullPath($DotNetPath)
        ApplicationPath = [IO.Path]::GetFullPath($ApplicationPath)
        ConfigurationPath = [IO.Path]::GetFullPath($ConfigurationPath)
        StandardOutputLog = $stdout
        StandardErrorLog = $stderr
    }
}

function Wait-TestEnvironmentReadiness {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$PortalUrl,
        [Parameter(Mandatory)][string]$SqlCmdPath,
        [Parameter(Mandatory)][string]$ServerInstance,
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][guid]$WorkerNodeId,
        [Parameter(Mandatory)][int]$TimeoutSeconds,
        [AllowNull()][string]$PreviousHeartbeatUtc,
        [AllowNull()][object]$WebRecord,
        [AllowNull()][object]$WorkerRecord
    )

    $deadline = [datetime]::UtcNow.AddSeconds($TimeoutSeconds)
    $webReady = $false
    $lastWebStatus = 'not yet probed'
    $lastSqlStatus = 'not yet probed'
    $heartbeatStatus = 'no heartbeat observed'
    $baselineHeartbeat = if ($PreviousHeartbeatUtc) { [datetimeoffset]$PreviousHeartbeatUtc } else { $null }
    $firstPostStartHeartbeat = $null
    do {
        if ($null -ne $WebRecord -and $null -eq (Get-ManagedProcess $WebRecord)) {
            $logs = @((Get-ObjectProperty $WebRecord 'StandardErrorLog'), (Get-ObjectProperty $WebRecord 'StandardOutputLog')) |
                Where-Object { $_ }
            throw "Owned Web process $(Get-ObjectProperty $WebRecord 'Id') exited before readiness. Logs: $($logs -join ', ')."
        }
        if ($null -ne $WorkerRecord -and $null -eq (Get-ManagedProcess $WorkerRecord)) {
            $logs = @((Get-ObjectProperty $WorkerRecord 'StandardErrorLog'), (Get-ObjectProperty $WorkerRecord 'StandardOutputLog')) |
                Where-Object { $_ }
            throw "Owned Worker process $(Get-ObjectProperty $WorkerRecord 'Id') exited before readiness. Logs: $($logs -join ', ')."
        }

        try {
            $response = Invoke-WebRequest -Uri "$PortalUrl/health/ready" -TimeoutSec 5
            $webReady = $response.StatusCode -eq 200
            $lastWebStatus = "HTTP $($response.StatusCode)"
        }
        catch {
            $webReady = $false
            $lastWebStatus = $_.Exception.Message -replace '[\r\n]+', ' '
            if ($lastWebStatus.Length -gt 500) { $lastWebStatus = $lastWebStatus.Substring(0, 500) }
        }

        $nodeLiteral = $WorkerNodeId.ToString('D')
        try {
            $heartbeat = Invoke-SqlCommand $SqlCmdPath $ServerInstance $Database "SET NOCOUNT ON; SELECT COALESCE(CONVERT(nvarchar(40), [LastHeartbeatUtc], 127), '') FROM [wsr].[WorkerNodes] WHERE [Id]='$nodeLiteral';"
            $lastSqlStatus = 'heartbeat query succeeded'
        }
        catch {
            $heartbeat = $null
            $lastSqlStatus = $_.Exception.Message -replace '[\r\n]+', ' '
            if ($lastSqlStatus.Length -gt 500) { $lastSqlStatus = $lastSqlStatus.Substring(0, 500) }
        }
        if ($heartbeat) {
            try {
                $heartbeatValue = [datetimeoffset]$heartbeat
                $heartbeatStatus = "last value $($heartbeatValue.ToString('o'))"
                if ($null -eq $firstPostStartHeartbeat -and
                    ($null -eq $baselineHeartbeat -or $heartbeatValue -gt $baselineHeartbeat)) {
                    $firstPostStartHeartbeat = $heartbeatValue
                    $heartbeatStatus = "first post-start value $($heartbeatValue.ToString('o')); waiting for advancement"
                }
                elseif ($webReady -and $null -ne $firstPostStartHeartbeat -and
                    $heartbeatValue -gt $firstPostStartHeartbeat) {
                    return [pscustomobject]@{ WebReady = $true; WorkerHeartbeatUtc = $heartbeat }
                }
            }
            catch {
                $heartbeatStatus = "invalid value '$heartbeat'"
            }
        }

        Start-Sleep -Milliseconds 500
    } while ([datetime]::UtcNow -lt $deadline)

    throw "Readiness timed out after $TimeoutSeconds seconds. Web: $lastWebStatus. SQL: $lastSqlStatus. Worker heartbeat: $heartbeatStatus."
}

function Initialize-StateDirectory {
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)][string]$LiteralPath)

    if (Test-Path -LiteralPath $LiteralPath -PathType Container) {
        Assert-StateDirectorySecurity $LiteralPath
        return
    }

    if ($PSCmdlet.ShouldProcess($LiteralPath, 'Create state directory restricted to the current user and SYSTEM')) {
        [void](New-Item -ItemType Directory -Path $LiteralPath)
        $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $systemSid = [Security.Principal.SecurityIdentifier]::new(
            [Security.Principal.WellKnownSidType]::LocalSystemSid, $null)
        $security = [Security.AccessControl.DirectorySecurity]::new()
        $security.SetAccessRuleProtection($true, $false)
        $security.SetOwner($currentSid)
        foreach ($sid in @($currentSid, $systemSid)) {
            $rule = [Security.AccessControl.FileSystemAccessRule]::new(
                $sid,
                [Security.AccessControl.FileSystemRights]::FullControl,
                [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
                [Security.AccessControl.PropagationFlags]::None,
                [Security.AccessControl.AccessControlType]::Allow)
            [void]$security.AddAccessRule($rule)
        }
        Set-Acl -LiteralPath $LiteralPath -AclObject $security
        Assert-StateDirectorySecurity $LiteralPath
    }
}

function Test-DevelopmentCertificate {
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Certificate,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$TrustedThumbprint
    )

    # Mirrors Kestrel's store lookup. 'dev-certs --check' fails outright when any old certificate lost its key.
    $now = [datetime]::Now
    $selected = $Certificate |
        Where-Object {
            $_.Subject -eq 'CN=localhost' -and $_.HasPrivateKey -and $_.NotBefore -le $now -and
            $_.NotAfter -gt $now -and $_.Thumbprint -in $TrustedThumbprint
        } |
        Sort-Object NotAfter -Descending |
        Select-Object -First 1
    if ($null -eq $selected) {
        return $false
    }
    try {
        return $null -ne [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($selected)
    }
    catch {
        return $false
    }
}

function Test-TrustedDevelopmentCertificate {
    return Test-DevelopmentCertificate -Certificate @(Get-ChildItem Cert:\CurrentUser\My) `
        -TrustedThumbprint @(Get-ChildItem Cert:\CurrentUser\Root | ForEach-Object Thumbprint)
}

function Get-TestEnvironmentConfiguration {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$ConnectionString,
        [Parameter(Mandatory)][string]$AdministratorGroupSid,
        [Parameter(Mandatory)][guid]$WorkerNodeId,
        [Parameter(Mandatory)][string]$WorkerName,
        [Parameter(Mandatory)][string]$ScriptRoot,
        [Parameter(Mandatory)][string]$WorkingRoot,
        [Parameter(Mandatory)][bool]$InventoryEnabled
    )

    $configuration = [ordered]@{
        ConnectionStrings = [ordered]@{ WindowsScriptRunner = $ConnectionString }
        # A store lookup loads only trusted certificates; Kestrel's default can pick an untrusted one.
        Kestrel = [ordered]@{
            Certificates = [ordered]@{ Default = [ordered]@{ Subject = 'localhost'; Store = 'My'; Location = 'CurrentUser' } }
        }
        WindowsAuthorization = [ordered]@{
            OperatorGroupSids = @(); ReportReaderGroupSids = @(); ApproverGroupSids = @()
            AdministratorGroupSids = @($AdministratorGroupSid)
        }
        Automation = [ordered]@{
            LocalHostInventory = [ordered]@{ Enabled = $InventoryEnabled; RegisterOnStartup = $InventoryEnabled }
        }
        Worker = [ordered]@{
            NodeId = $WorkerNodeId.ToString('D'); Name = $WorkerName
            HeartbeatIntervalSeconds = 5; WorkerStaleAfterSeconds = 20
            QueueProcessingEnabled = $InventoryEnabled; AllowEphemeralNodeId = $false
        }
    }
    if ($InventoryEnabled) {
        $configuration.Automation.LocalHostInventory.ApprovedWorkerNodeId = $WorkerNodeId.ToString('D')
        $configuration.PowerShellExecution = [ordered]@{ AllowedScriptRoot = $ScriptRoot; WorkingRoot = $WorkingRoot }
    }
    return $configuration
}

function Invoke-TestEnvironmentSetup {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][hashtable]$InvocationParameters,
        [ValidateSet('Start', 'Stop', 'Restart')][string]$RequestedAction = 'Start',
        [string]$RequestedSqlServer = 'localhost',
        [string]$RequestedDatabaseName,
        [string]$RequestedAdministratorGroup,
        [int]$RequestedWebPort = 7127,
        [int]$TimeoutSeconds = 90,
        [switch]$RequestedInventory,
        [switch]$AllowDatabaseAdoption
    )

    if (-not [OperatingSystem]::IsWindows()) {
        throw 'Setup-TestEnvironment.ps1 supports Windows only.'
    }

    $repositoryRoot = [IO.Path]::GetFullPath($PSScriptRoot)
    $localApplicationData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    if ([string]::IsNullOrWhiteSpace($localApplicationData)) {
        throw 'Windows did not provide a LocalApplicationData directory for the current user.'
    }

    $stateRoot = Join-Path $localApplicationData 'WindowsScriptRunner\TestEnvironment'
    $statePath = Join-Path $stateRoot 'state.json'
    $runtimeStatePath = Join-Path $stateRoot 'runtime.json'
    $ownershipRoot = Join-Path $stateRoot 'DatabaseOwnership'
    $logDirectory = Join-Path $stateRoot 'Logs'
    $stage = 'initialization'
    $setupStartedUtc = [datetime]::UtcNow
    $portalUrl = $null
    $webRecord = $null
    $workerRecord = $null

    $mutexName = 'Local\WindowsScriptRunner.TestEnvironment.' + [Convert]::ToHexString(
        [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($stateRoot))).Substring(0, 16)
    $mutex = [Threading.Mutex]::new($false, $mutexName)
    $lockTaken = $false

    try {
        try {
            $lockTaken = $mutex.WaitOne(0)
        }
        catch [Threading.AbandonedMutexException] {
            $lockTaken = $true
        }
        if (-not $lockTaken) {
            throw 'Another WindowsScriptRunner test-environment setup is already running for this user.'
        }

        Assert-StateDirectorySecurity $stateRoot
        $state = if (Test-Path -LiteralPath $statePath -PathType Leaf) { Read-JsonFile $statePath } else { $null }
        $runtimeState = if (Test-Path -LiteralPath $runtimeStatePath -PathType Leaf) { Read-JsonFile $runtimeStatePath } else { $null }
        Assert-StateRecord $state $repositoryRoot $stateRoot
        if ($null -ne $runtimeState) {
            if ((Get-ObjectProperty $runtimeState 'Version') -ne 1 -or
                $null -eq (Get-ObjectProperty $runtimeState 'Processes')) {
                throw 'Saved test-environment runtime state has an unsupported or invalid structure.'
            }
            $runtimeProcesses = Get-ObjectProperty $runtimeState 'Processes'
            Assert-ManagedProcessRecord (Get-ObjectProperty $runtimeProcesses 'Web') 'Web' $repositoryRoot $stateRoot
            Assert-ManagedProcessRecord (Get-ObjectProperty $runtimeProcesses 'Worker') 'Worker' $repositoryRoot $stateRoot
        }

        if ($RequestedAction -eq 'Stop') {
            if ($null -eq $state -and $null -eq $runtimeState) {
                return [pscustomobject]@{ Action = 'Stop'; Changed = $false; StateDirectory = $stateRoot }
            }

            if ($PSCmdlet.ShouldProcess($stateRoot, 'Stop managed Web and Worker applications')) {
                $changed = $false
                foreach ($processState in @($runtimeState, $state)) {
                    $processes = Get-ObjectProperty $processState 'Processes'
                    if ($null -eq $processes) { continue }
                    $changed = (Stop-ManagedApplication 'Worker' (Get-ObjectProperty $processes 'Worker') -Confirm:$false) -or $changed
                    $changed = (Stop-ManagedApplication 'Web' (Get-ObjectProperty $processes 'Web') -Confirm:$false) -or $changed
                }
                if ($null -ne $state) {
                    $state.Processes = [pscustomobject]@{ Web = $null; Worker = $null }
                    $state.UpdatedUtc = [datetime]::UtcNow.ToString('o')
                    Write-AtomicJson $statePath $state -Confirm:$false
                }
                if (Test-Path -LiteralPath $runtimeStatePath) {
                    Remove-Item -LiteralPath $runtimeStatePath -Force
                }
                return [pscustomobject]@{ Action = 'Stop'; Changed = $changed; StateDirectory = $stateRoot }
            }
            return [pscustomobject]@{ Action = 'Stop'; Changed = $false; StateDirectory = $stateRoot }
        }

        $stage = 'preflight'
        Write-Information '[1/5] Preflight: checking SDK, SQL Server, identity, database, port, and HTTPS certificate.' -InformationAction Continue
        $sqlServerName = if ($InvocationParameters.ContainsKey('SqlServer')) { $RequestedSqlServer }
        elseif ($null -ne $state -and (Get-ObjectProperty $state 'SqlServer')) { [string](Get-ObjectProperty $state 'SqlServer') }
        else { $RequestedSqlServer }
        Assert-LocalSqlServer $sqlServerName
        $dotnet = Resolve-DotNetExecutable $repositoryRoot
        $sqlcmdCommand = Get-Command 'sqlcmd.exe' -CommandType Application -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if ($null -eq $sqlcmdCommand) {
            throw 'sqlcmd.exe was not found. Install Microsoft SQL Server command-line utilities and rerun setup.'
        }
        $sqlcmd = $sqlcmdCommand.Source

        [void](Invoke-SqlCommand $sqlcmd $sqlServerName 'master' 'SET NOCOUNT ON; SELECT 1;')
        $tools = Get-Content -Raw -LiteralPath (Join-Path $repositoryRoot '.config\dotnet-tools.json') | ConvertFrom-Json
        if ($null -eq $tools.tools.'dotnet-ef') {
            throw 'The repository-local dotnet-ef tool is missing from .config/dotnet-tools.json.'
        }

        $database = if ($InvocationParameters.ContainsKey('DatabaseName')) { $RequestedDatabaseName }
        elseif ($null -ne $state -and (Get-ObjectProperty $state 'DatabaseName')) { [string](Get-ObjectProperty $state 'DatabaseName') }
        else {
            $answer = Read-Host 'Test database name [WindowsScriptRunner_Test]'
            if ($answer) { $answer } else { 'WindowsScriptRunner_Test' }
        }
        if ($database -notmatch '^[A-Za-z0-9_][A-Za-z0-9_$-]{0,127}$') {
            throw 'DatabaseName must be a simple SQL identifier of 1-128 letters, digits, underscore, dollar sign, or hyphen.'
        }

        $groupName = if ($InvocationParameters.ContainsKey('AdministratorGroup')) { $RequestedAdministratorGroup }
        elseif ($null -ne $state -and (Get-ObjectProperty $state 'AdministratorGroup')) { [string](Get-ObjectProperty $state 'AdministratorGroup') }
        else {
            $answer = Read-Host 'Existing Windows administrator group [BUILTIN\Administrators]'
            if ($answer) { $answer } else { 'BUILTIN\Administrators' }
        }
        $group = Resolve-WindowsGroup $groupName
        if ($group.Sid -notin [Security.Principal.WindowsIdentity]::GetCurrent().Groups.Value) {
            Write-Warning "The portal will deny this Windows session because '$($group.Name)' is not active in it. Windows removes Administrators from non-elevated sessions; use an elevated browser or -AdministratorGroup with another group you belong to."
        }
        $port = if ($InvocationParameters.ContainsKey('WebPort')) { $RequestedWebPort }
        elseif ($null -ne $state -and (Get-ObjectProperty $state 'WebPort')) { [int](Get-ObjectProperty $state 'WebPort') }
        else { $RequestedWebPort }
        $portalUrl = "https://localhost:$port"
        Write-Information "Portal: $portalUrl" -InformationAction Continue
        Write-Information "Logs: $logDirectory" -InformationAction Continue

        $expectedMigrations = Get-ExpectedMigration $repositoryRoot
        $databaseInspection = Get-DatabaseInspection $sqlcmd $sqlServerName $database $expectedMigrations
        if (-not $databaseInspection.CanModify) {
            $permission = if ($databaseInspection.Exists) { 'db_owner or CONTROL on the database' } else { 'CREATE ANY DATABASE' }
            throw "The current integrated SQL login lacks $permission for '$sqlServerName/$database'. No changes were made."
        }

        $ownershipKeyInput = "$($sqlServerName.ToLowerInvariant())`n$($database.ToLowerInvariant())"
        $ownershipKey = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
                [Text.Encoding]::UTF8.GetBytes($ownershipKeyInput))).Substring(0, 24)
        $ownershipPath = Join-Path $ownershipRoot "$ownershipKey.json"
        $ownership = if (Test-Path -LiteralPath $ownershipPath -PathType Leaf) { Read-JsonFile $ownershipPath } else { $null }
        if ($null -ne $ownership -and (
                (Get-ObjectProperty $ownership 'Version') -ne 1 -or
                -not ([string](Get-ObjectProperty $ownership 'SqlServer')).Equals($sqlServerName, [StringComparison]::OrdinalIgnoreCase) -or
                -not ([string](Get-ObjectProperty $ownership 'DatabaseName')).Equals($database, [StringComparison]::OrdinalIgnoreCase))) {
            throw "Database ownership record '$ownershipPath' is invalid."
        }
        $ownershipMatches = $null -ne $ownership -and $databaseInspection.Exists -and
            ([string](Get-ObjectProperty $ownership 'DatabaseId')).Equals([string]$databaseInspection.DatabaseId, [StringComparison]::OrdinalIgnoreCase)
        $stateMatchesDatabase = $null -ne $state -and (Get-ObjectProperty $state 'ManagedDatabase') -and
            ([string](Get-ObjectProperty $state 'SqlServer')).Equals($sqlServerName, [StringComparison]::OrdinalIgnoreCase) -and
            ([string](Get-ObjectProperty $state 'DatabaseName')).Equals($database, [StringComparison]::OrdinalIgnoreCase) -and
            ([string](Get-ObjectProperty $state 'DatabaseId')).Equals([string]$databaseInspection.DatabaseId, [StringComparison]::OrdinalIgnoreCase)
        $managedDatabase = $ownershipMatches -or $stateMatchesDatabase
        if ($databaseInspection.Exists -and -not $managedDatabase -and -not $AllowDatabaseAdoption) {
            $confirmation = Read-Host "Existing database '$database' is compatible but unmanaged. Type its exact name to adopt it"
            if ($confirmation -cne $database) {
                throw "Database '$database' was not adopted. No changes were made."
            }
        }

        $stateProcesses = Get-ObjectProperty $state 'Processes'
        $runtimeProcesses = Get-ObjectProperty $runtimeState 'Processes'
        $existingWeb = if ($null -ne $stateProcesses) { Get-ManagedProcess (Get-ObjectProperty $stateProcesses 'Web') } else { $null }
        $listener = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
        $runtimeWeb = if ($null -ne $runtimeProcesses) { Get-ManagedProcess (Get-ObjectProperty $runtimeProcesses 'Web') } else { $null }
        $ownedWebIds = @()
        if ($null -ne $existingWeb) { $ownedWebIds += $existingWeb.Id }
        if ($null -ne $runtimeWeb) { $ownedWebIds += $runtimeWeb.Id }
        if ($null -ne $listener -and $listener.OwningProcess -notin $ownedWebIds) {
            throw "HTTPS port $port is already used by process $($listener.OwningProcess). Choose -WebPort with a free port."
        }

        $connectionString = "Server=$sqlServerName;Database=$database;Integrated Security=true;Encrypt=false;TrustServerCertificate=false;Application Name=WindowsScriptRunnerTestSetup"
        $workerName = "$([Environment]::MachineName) Test Worker"
        $savedNodeId = if ($stateMatchesDatabase) { Get-ObjectProperty $state 'WorkerNodeId' }
        elseif ($ownershipMatches) { Get-ObjectProperty $ownership 'WorkerNodeId' }
        elseif ($databaseInspection.AppliedMigrations.Count -gt 0) {
            # Worker names are unique, so an adopted database keeps the ID this computer already registered.
            Invoke-SqlCommand $sqlcmd $sqlServerName $database "SET NOCOUNT ON; SELECT [Id] FROM [wsr].[WorkerNodes] WHERE [Name]=N'$($workerName.Replace("'", "''"))';"
        }
        else { $null }
        $nodeId = if ($savedNodeId) { [guid]$savedNodeId } else { [guid]::NewGuid() }
        $inventoryEnabled = if ($InvocationParameters.ContainsKey('EnableInventory')) { [bool]$RequestedInventory }
        else { [bool](Get-ObjectProperty $state 'InventoryEnabled') }
        $configuration = Get-TestEnvironmentConfiguration -ConnectionString $connectionString `
            -AdministratorGroupSid $group.Sid -WorkerNodeId $nodeId -WorkerName $workerName -InventoryEnabled $inventoryEnabled `
            -ScriptRoot (Join-Path $repositoryRoot 'src\WindowsScriptRunner.Worker\bin\Release\net10.0\automation') `
            -WorkingRoot (Join-Path $stateRoot 'Work')
        Write-Information "Inventory job: $(if ($inventoryEnabled) { "enabled; request it at $portalUrl/Jobs" } else { 'disabled; use -EnableInventory to turn it on' })" -InformationAction Continue
        $newConfigurationJson = $configuration | ConvertTo-Json -Depth 12
        $configurationKey = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
                [Text.Encoding]::UTF8.GetBytes($newConfigurationJson))).Substring(0, 24)
        $configurationPath = Join-Path $stateRoot "appsettings.TestEnvironment.$configurationKey.json"
        $currentConfigurationPath = Get-ObjectProperty $state 'ConfigurationPath'
        $currentConfigurationJson = if ($currentConfigurationPath -and (Test-Path -LiteralPath $currentConfigurationPath -PathType Leaf)) {
            Get-Content -Raw -LiteralPath $currentConfigurationPath
        }
        else { $null }
        $sameConfiguration = $currentConfigurationJson -and
            (($currentConfigurationJson | ConvertFrom-Json | ConvertTo-Json -Depth 12 -Compress) -eq
                ($newConfigurationJson | ConvertFrom-Json | ConvertTo-Json -Depth 12 -Compress))

        $existingWorker = if ($null -ne $stateProcesses) { Get-ManagedProcess (Get-ObjectProperty $stateProcesses 'Worker') } else { $null }
        if ($RequestedAction -eq 'Start' -and $null -eq $runtimeState -and $sameConfiguration -and
            [int](Get-ObjectProperty $state 'WebPort') -eq $port -and
            $null -ne $existingWeb -and $null -ne $existingWorker -and
            $databaseInspection.AppliedMigrations.Count -eq $expectedMigrations.Count) {
            $stage = 'readiness'
            Write-Information '[5/5] Readiness: verifying the already-running Web and Worker processes.' -InformationAction Continue
            $webRecord = Get-ObjectProperty $stateProcesses 'Web'
            $workerRecord = Get-ObjectProperty $stateProcesses 'Worker'
            $ready = Wait-TestEnvironmentReadiness $portalUrl $sqlcmd $sqlServerName $database $nodeId $TimeoutSeconds $null $webRecord $workerRecord
            $webOutputLog = Get-ObjectProperty $webRecord 'StandardOutputLog'
            $webErrorLog = Get-ObjectProperty $webRecord 'StandardErrorLog'
            $workerOutputLog = Get-ObjectProperty $workerRecord 'StandardOutputLog'
            $workerErrorLog = Get-ObjectProperty $workerRecord 'StandardErrorLog'
            Write-Information "ALREADY RUNNING: $portalUrl`nWeb PID $($existingWeb.Id); logs: $webOutputLog, $webErrorLog`nWorker PID $($existingWorker.Id); logs: $workerOutputLog, $workerErrorLog" -InformationAction Continue
            return [pscustomobject]@{
                Action = 'Start'; Changed = $false; PortalUrl = $portalUrl
                ConfigurationPath = $configurationPath; LogDirectory = $logDirectory
                WorkerNodeId = $nodeId; WorkerHeartbeatUtc = $ready.WorkerHeartbeatUtc
                WebProcessId = $existingWeb.Id; WorkerProcessId = $existingWorker.Id
                WebOutputLog = $webOutputLog; WebErrorLog = $webErrorLog
                WorkerOutputLog = $workerOutputLog; WorkerErrorLog = $workerErrorLog
            }
        }

        $pendingMigrations = @($expectedMigrations | Select-Object -Skip $databaseInspection.AppliedMigrations.Count)
        if ($pendingMigrations.Count -gt 0) {
            Write-Information "Pending migrations: $($pendingMigrations -join ', '). Review migration effects before approving setup." -InformationAction Continue
        }
        if ('20260731165153_AddTrustedDryRunApprovalEvidence' -in $pendingMigrations) {
            Write-Warning 'The pending trusted dry-run evidence migration cancels legacy Execute jobs and deletes their active leases as part of the application migration.'
        }
        $certificateTrusted = Test-TrustedDevelopmentCertificate
        $target = "$sqlServerName/$database; HTTPS localhost:$port"
        $operation = 'create and trust a development HTTPS certificate as needed, build applications, create or explicitly adopt and migrate the test database, save per-user configuration, and start Web and Worker'
        if (-not $PSCmdlet.ShouldProcess($target, $operation)) {
            return [pscustomobject]@{ Action = $RequestedAction; Changed = $false; WhatIf = $true; StateDirectory = $stateRoot }
        }

        Initialize-StateDirectory $stateRoot -Confirm:$false
        if (-not (Test-Path -LiteralPath $logDirectory -PathType Container)) {
            [void](New-Item -ItemType Directory -Path $logDirectory)
        }
        if (-not (Test-Path -LiteralPath $ownershipRoot -PathType Container)) {
            [void](New-Item -ItemType Directory -Path $ownershipRoot)
        }
        if (-not $certificateTrusted) {
            & $dotnet dev-certs https --trust
            if ($LASTEXITCODE -ne 0) {
                throw "Creating and trusting the ASP.NET Core development HTTPS certificate failed with exit code $LASTEXITCODE."
            }
            if (-not (Test-TrustedDevelopmentCertificate)) {
                throw 'No usable trusted localhost certificate is available. Accept the Windows certificate prompt when rerunning setup.'
            }
        }

        foreach ($processState in @($runtimeState, $state)) {
            $processes = Get-ObjectProperty $processState 'Processes'
            if ($null -eq $processes) { continue }
            Stop-ManagedApplication 'Worker' (Get-ObjectProperty $processes 'Worker') -Confirm:$false | Out-Null
            Stop-ManagedApplication 'Web' (Get-ObjectProperty $processes 'Web') -Confirm:$false | Out-Null
        }
        if (Test-Path -LiteralPath $runtimeStatePath) {
            Remove-Item -LiteralPath $runtimeStatePath -Force
        }

        $stage = 'build'
        Write-Information '[2/5] Build: restoring repository tools and building Web and Worker.' -InformationAction Continue
        [void](Invoke-NativeCommand $dotnet @('tool', 'restore') 'Restoring repository-local .NET tools' $repositoryRoot)
        [void](Invoke-NativeCommand $dotnet @('build', 'src\WindowsScriptRunner.Web\WindowsScriptRunner.Web.csproj', '--configuration', 'Release') 'Building Web' $repositoryRoot)
        [void](Invoke-NativeCommand $dotnet @('build', 'src\WindowsScriptRunner.Worker\WindowsScriptRunner.Worker.csproj', '--configuration', 'Release') 'Building Worker' $repositoryRoot)

        $stage = 'migration'
        Write-Information '[3/5] Migration: creating or adopting the database and applying verified migrations.' -InformationAction Continue
        $databaseCreated = $false
        if (-not $databaseInspection.Exists) {
            $quotedDatabase = $database.Replace(']', ']]')
            [void](Invoke-SqlCommand $sqlcmd $sqlServerName 'master' "CREATE DATABASE [$quotedDatabase];")
            $databaseCreated = $true
            $databaseInspection = Get-DatabaseInspection $sqlcmd $sqlServerName $database $expectedMigrations
        }
        if (-not $managedDatabase) {
            $ownership = [ordered]@{
                Version = 1; SqlServer = $sqlServerName; DatabaseName = $database
                DatabaseId = $databaseInspection.DatabaseId; WorkerNodeId = $nodeId.ToString('D')
                CreatedBySetup = $databaseCreated
                AdoptedExplicitly = -not $databaseCreated
                ClaimedUtc = [datetime]::UtcNow.ToString('o')
            }
            Write-AtomicJson $ownershipPath $ownership -Confirm:$false
        }

        $connectionEnvironmentPath = 'Env:ConnectionStrings__WindowsScriptRunner'
        $hadConnectionEnvironment = Test-Path -LiteralPath $connectionEnvironmentPath
        $oldConnectionEnvironment = if ($hadConnectionEnvironment) {
            [Environment]::GetEnvironmentVariable('ConnectionStrings__WindowsScriptRunner', 'Process')
        }
        else { $null }
        try {
            [Environment]::SetEnvironmentVariable('ConnectionStrings__WindowsScriptRunner', $connectionString, 'Process')
            [void](Invoke-NativeCommand $dotnet @(
                    'tool', 'run', 'dotnet-ef', 'database', 'update',
                    '--project', 'src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj',
                    '--startup-project', 'src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj',
                    '--configuration', 'Release', '--no-build'
                ) "Applying WindowsScriptRunner migrations to $sqlServerName/$database" $repositoryRoot)
        }
        finally {
            if ($hadConnectionEnvironment) {
                [Environment]::SetEnvironmentVariable('ConnectionStrings__WindowsScriptRunner', $oldConnectionEnvironment, 'Process')
            }
            elseif (Test-Path -LiteralPath $connectionEnvironmentPath) {
                Remove-Item -LiteralPath $connectionEnvironmentPath -Confirm:$false -WhatIf:$false
            }
        }

        $afterMigration = Get-DatabaseInspection $sqlcmd $sqlServerName $database $expectedMigrations
        if ($afterMigration.AppliedMigrations.Count -ne $expectedMigrations.Count) {
            throw "Migration verification failed for '$sqlServerName/$database'. Existing data was preserved; review the preceding error and SQL state."
        }

        $configurationWasCurrent = $currentConfigurationPath -and
            ([IO.Path]::GetFullPath($currentConfigurationPath)).Equals([IO.Path]::GetFullPath($configurationPath), [StringComparison]::OrdinalIgnoreCase)
        try {
            $stage = 'start'
            Write-Information "[4/5] Start: launching Web and Worker for $portalUrl. Logs: $logDirectory" -InformationAction Continue
            Write-AtomicJson -LiteralPath $configurationPath -InputObject $configuration -Confirm:$false
            $webRoot = Join-Path $repositoryRoot 'src\WindowsScriptRunner.Web'
            $workerRoot = Join-Path $repositoryRoot 'src\WindowsScriptRunner.Worker'
            $webDll = Join-Path $webRoot 'bin\Release\net10.0\WindowsScriptRunner.Web.dll'
            $workerDll = Join-Path $workerRoot 'bin\Release\net10.0\WindowsScriptRunner.Worker.dll'
            $commonArguments = @(
                "--ConnectionStrings:WindowsScriptRunner=$connectionString",
                '--Persistence:ApplyMigrationsOnStartup=false'
            )
            $webRecord = Start-ManagedApplication 'Web' $dotnet $webDll $webRoot $configurationPath @(
                $commonArguments + "--contentRoot=$webRoot" + "--urls=https://localhost:$port" + '--environment=Development' +
                "--WindowsAuthorization:AdministratorGroupSids:0=$($group.Sid)"
            ) $logDirectory -Confirm:$false
            $pendingRuntime = [ordered]@{ Version = 1; ConfigurationPath = $configurationPath; Processes = @{ Web = $webRecord; Worker = $null } }
            Write-AtomicJson $runtimeStatePath $pendingRuntime -Confirm:$false
            $previousHeartbeat = Invoke-SqlCommand $sqlcmd $sqlServerName $database "SET NOCOUNT ON; SELECT COALESCE(CONVERT(nvarchar(40), [LastHeartbeatUtc], 127), '') FROM [wsr].[WorkerNodes] WHERE [Id]='$($nodeId.ToString('D'))';"
            $workerRecord = Start-ManagedApplication 'Worker' $dotnet $workerDll $workerRoot $configurationPath @(
                $commonArguments + "--contentRoot=$workerRoot" + '--environment=Development' + "--Worker:NodeId=$($nodeId.ToString('D'))"
            ) $logDirectory -Confirm:$false
            $pendingRuntime.Processes.Worker = $workerRecord
            Write-AtomicJson $runtimeStatePath $pendingRuntime -Confirm:$false

            $stage = 'readiness'
            Write-Information '[5/5] Readiness: waiting for Web database readiness and two Worker heartbeat observations.' -InformationAction Continue
            $ready = Wait-TestEnvironmentReadiness $portalUrl $sqlcmd $sqlServerName $database $nodeId $TimeoutSeconds $previousHeartbeat $webRecord $workerRecord
            $newState = [ordered]@{
                Version = 1; ManagedDatabase = $true; SqlServer = $sqlServerName
                DatabaseName = $database; DatabaseId = $afterMigration.DatabaseId; AdministratorGroup = $group.Name
                AdministratorGroupSid = $group.Sid; WorkerNodeId = $nodeId.ToString('D')
                WebPort = $port; ConfigurationPath = $configurationPath; Logs = $logDirectory
                InventoryEnabled = $inventoryEnabled
                Processes = @{ Web = $webRecord; Worker = $workerRecord }
                UpdatedUtc = [datetime]::UtcNow.ToString('o')
            }
            Write-AtomicJson -LiteralPath $statePath -InputObject $newState -Confirm:$false
        }
        catch {
            $failure = $_
            $cleanupComplete = $true
            try { Stop-ManagedApplication 'Worker' $workerRecord -Confirm:$false | Out-Null }
            catch {
                $cleanupComplete = $false
                Write-Warning "Worker cleanup failed after setup error: $($_.Exception.Message)"
            }
            try { Stop-ManagedApplication 'Web' $webRecord -Confirm:$false | Out-Null }
            catch {
                $cleanupComplete = $false
                Write-Warning "Web cleanup failed after setup error: $($_.Exception.Message)"
            }
            if ($cleanupComplete -and (Test-Path -LiteralPath $runtimeStatePath)) {
                try { Remove-Item -LiteralPath $runtimeStatePath -Force }
                catch { Write-Warning "Runtime state was retained because cleanup could not remove it: $($_.Exception.Message)" }
            }
            if (-not $configurationWasCurrent -and (Test-Path -LiteralPath $configurationPath)) {
                try { Remove-Item -LiteralPath $configurationPath -Force -ErrorAction Stop }
                catch { Write-Warning "Candidate configuration cleanup failed: $($_.Exception.Message)" }
            }
            if ($cleanupComplete) {
                Write-Information "Startup failed; cleanup of this attempt's recorded processes is complete. Logs were retained." -InformationAction Continue
            }
            throw $failure
        }
        if (Test-Path -LiteralPath $runtimeStatePath) {
            try { Remove-Item -LiteralPath $runtimeStatePath -Force }
            catch { Write-Warning "Setup succeeded, but pending runtime state could not be removed: $($_.Exception.Message)" }
        }

        $stage = 'complete'
        Write-Information "SUCCESS: $portalUrl`nWeb PID $($webRecord.Id); logs: $($webRecord.StandardOutputLog), $($webRecord.StandardErrorLog)`nWorker PID $($workerRecord.Id); logs: $($workerRecord.StandardOutputLog), $($workerRecord.StandardErrorLog)" -InformationAction Continue
        [pscustomobject]@{
            Action = $RequestedAction; Changed = $true; PortalUrl = $portalUrl
            ConfigurationPath = $configurationPath; LogDirectory = $logDirectory
            WorkerNodeId = $nodeId; WorkerHeartbeatUtc = $ready.WorkerHeartbeatUtc
            WebProcessId = $webRecord.Id; WorkerProcessId = $workerRecord.Id
            WebOutputLog = $webRecord.StandardOutputLog; WebErrorLog = $webRecord.StandardErrorLog
            WorkerOutputLog = $workerRecord.StandardOutputLog; WorkerErrorLog = $workerRecord.StandardErrorLog
            StopCommand = '.\Setup-TestEnvironment.ps1 -Action Stop'
            RestartCommand = '.\Setup-TestEnvironment.ps1 -Action Restart'
        }
    }
    catch {
        $failure = $_
        Write-Warning "FAILED during $stage`: $($failure.Exception.Message)"
        Write-Information "Logs: $logDirectory" -InformationAction Continue
        if ($stage -in @('start', 'readiness')) {
            try {
                $diagnosticPaths = @(
                    foreach ($record in @($webRecord, $workerRecord)) {
                        if ($null -eq $record) { continue }
                        Get-ObjectProperty $record 'StandardErrorLog'
                        Get-ObjectProperty $record 'StandardOutputLog'
                    }
                    if (Test-Path -LiteralPath $logDirectory -PathType Container) {
                        Get-ChildItem -LiteralPath $logDirectory -File -Filter '*.log' |
                            Where-Object { $_.LastWriteTimeUtc -ge $setupStartedUtc.AddSeconds(-1) } |
                            Sort-Object LastWriteTimeUtc -Descending |
                            Select-Object -First 4 -ExpandProperty FullName
                    }
                ) | Where-Object { $_ } | Select-Object -Unique -First 4
                foreach ($path in $diagnosticPaths) {
                    Write-Information "Log: $path" -InformationAction Continue
                    $tail = Get-UsefulLogTail $path
                    if ($tail) {
                        Write-Information $tail -InformationAction Continue
                    }
                }
            }
            catch {
                Write-Warning "Failure log diagnostics could not be completed: $($_.Exception.Message)"
            }
        }
        throw $failure
    }
    finally {
        if ($lockTaken) {
            [void]$mutex.ReleaseMutex()
        }
        $mutex.Dispose()
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    Invoke-TestEnvironmentSetup -InvocationParameters $PSBoundParameters -RequestedAction $Action `
        -RequestedSqlServer $SqlServer -RequestedDatabaseName $DatabaseName `
        -RequestedAdministratorGroup $AdministratorGroup -RequestedWebPort $WebPort `
        -TimeoutSeconds $ReadinessTimeoutSeconds -RequestedInventory:$EnableInventory `
        -AllowDatabaseAdoption:$AdoptExistingDatabase `
        -WhatIf:$WhatIfPreference
}
