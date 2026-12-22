Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-WindowsDeploymentHost {
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
        throw 'WindowsScriptRunner deployment tooling must run on Windows.'
    }
}

function Assert-NativeWindowsPowerShell51 {
    if ($PSVersionTable.PSEdition -ne 'Desktop' -or
        $PSVersionTable.PSVersion.Major -ne 5 -or
        $PSVersionTable.PSVersion.Minor -ne 1 -or
        -not [Environment]::Is64BitProcess) {
        throw 'IIS deployment tooling must run in native 64-bit Windows PowerShell 5.1.'
    }
}

function Assert-IisTargetName {
    param(
        [Parameter(Mandatory)]
        [string]$Name,

        [Parameter(Mandatory)]
        [string]$Description
    )

    if ([string]::IsNullOrWhiteSpace($Name) -or
        $Name -in @('.', '..') -or
        $Name -notmatch '\A[A-Za-z0-9 ._-]+\z') {
        throw "$Description must contain only letters, digits, spaces, dots, underscores, or hyphens and must not be . or .."
    }
}

function Assert-IisHostName {
    param(
        [Parameter(Mandatory)]
        [string]$HostName
    )

    if ([string]::IsNullOrWhiteSpace($HostName) -or $HostName.Length -gt 253) {
        throw 'HostName must be a DNS hostname.'
    }
    foreach ($label in $HostName.Split('.')) {
        if ($label.Length -eq 0 -or
            $label.Length -gt 63 -or
            $label -notmatch '\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z') {
            throw 'HostName must be a DNS hostname.'
        }
    }
}

function Assert-DeploymentAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'An elevated Administrator PowerShell session is required.'
    }
}

function Assert-DeploymentTargetMachine {
    param(
        [Parameter(Mandatory)]
        [string]$ExpectedMachineGuid
    )

    $expected = [Guid]::Empty
    if (-not [Guid]::TryParse($ExpectedMachineGuid, [ref]$expected)) {
        throw 'ExpectedMachineGuid must be a valid GUID.'
    }

    $actualValue = Get-ItemPropertyValue `
        -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Cryptography' `
        -Name 'MachineGuid'
    $actual = [Guid]::Empty
    if (-not [Guid]::TryParse([string]$actualValue, [ref]$actual)) {
        throw 'This computer does not expose a valid MachineGuid.'
    }
    if ($actual -ne $expected) {
        throw 'ExpectedMachineGuid does not match this computer.'
    }
}

function Resolve-DeploymentAbsolutePath {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description
    )

    if ([string]::IsNullOrWhiteSpace($Path) -or $Path -notmatch '^[A-Za-z]:[\\/]') {
        throw "$Description must be an absolute local path."
    }

    $resolved = [IO.Path]::GetFullPath($Path)
    $root = [IO.Path]::GetPathRoot($resolved)
    if ([string]::IsNullOrWhiteSpace($root) -or
        $resolved.TrimEnd('\').Equals(
            $root.TrimEnd('\'),
            [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Description must not be a volume root."
    }

    $current = $resolved
    while ($true) {
        $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and
            ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "$Description must not contain a reparse point."
        }

        $parent = [IO.Directory]::GetParent($current)
        if ($null -eq $parent) {
            break
        }
        $current = $parent.FullName
    }

    return $resolved
}

function Assert-DeploymentPathsDoNotOverlap {
    param(
        [Parameter(Mandatory)]
        [string]$FirstPath,

        [Parameter(Mandatory)]
        [string]$FirstDescription,

        [Parameter(Mandatory)]
        [string]$SecondPath,

        [Parameter(Mandatory)]
        [string]$SecondDescription
    )

    $first = $FirstPath.TrimEnd('\')
    $second = $SecondPath.TrimEnd('\')
    if ($first.Equals($second, [StringComparison]::OrdinalIgnoreCase) -or
        $first.StartsWith("$second\", [StringComparison]::OrdinalIgnoreCase) -or
        $second.StartsWith("$first\", [StringComparison]::OrdinalIgnoreCase)) {
        throw "$FirstDescription and $SecondDescription must not overlap: '$FirstPath' and '$SecondPath'."
    }
}

function Assert-DeploymentDirectory {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description
    )

    $null = Resolve-DeploymentAbsolutePath $Path $Description
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        throw "$Description does not exist: $Path"
    }
}

function Assert-DeploymentFile {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description
    )

    $null = Resolve-DeploymentAbsolutePath $Path $Description
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Description does not exist: $Path"
    }
}

function Get-DeploymentCertificate {
    param(
        [Parameter(Mandatory)]
        [string]$CertificateThumbprint
    )

    if ($CertificateThumbprint -notmatch '^[0-9A-Fa-f]{40}$') {
        throw 'CertificateThumbprint must be a 40-character certificate thumbprint.'
    }

    $certificate = Get-Item `
        -LiteralPath "Cert:\LocalMachine\My\$CertificateThumbprint" `
        -ErrorAction SilentlyContinue
    if ($null -eq $certificate) {
        throw "HTTPS certificate was not found in the LocalMachine\\My store: $CertificateThumbprint"
    }
    if (-not $certificate.HasPrivateKey) {
        throw 'HTTPS certificate must include a private key.'
    }

    $now = [DateTime]::Now
    if ($certificate.NotBefore -gt $now) {
        throw 'HTTPS certificate is not valid yet.'
    }
    if ($certificate.NotAfter -le $now) {
        throw 'HTTPS certificate has expired.'
    }

    return $certificate
}

function Assert-IisDeploymentEnvironment {
    foreach ($moduleName in 'AspNetCoreModuleV2', 'WindowsAuthenticationModule') {
        if ($null -eq (Get-WebGlobalModule -Name $moduleName -ErrorAction SilentlyContinue)) {
            throw "IIS prerequisite '$moduleName' is not installed."
        }
    }

    $runtimeRoot = Join-Path `
        ([Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)) `
        'dotnet\shared\Microsoft.AspNetCore.App'
    $runtime = Get-ChildItem `
        -LiteralPath $runtimeRoot `
        -Directory `
        -ErrorAction SilentlyContinue |
        Where-Object Name -match '^10\.' |
        Select-Object -First 1
    if ($null -eq $runtime) {
        throw 'The ASP.NET Core 10 runtime required by this deployment is not installed.'
    }
}

function Invoke-DeploymentNativeCommand {
    param(
        [Parameter(Mandatory)]
        [string]$FilePath,

        [Parameter(Mandatory)]
        [string[]]$ArgumentList
    )

    $command = Get-Command -Name $FilePath -CommandType Application, ExternalScript -ErrorAction Stop
    $previousErrorActionPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $command.Source @ArgumentList *> $null
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
    }
    if ($exitCode -ne 0) {
        throw "$FilePath failed with exit code $exitCode."
    }
}

function Resolve-DeploymentIdentitySid {
    param(
        [Parameter(Mandatory)]
        [string]$Account
    )

    # Windows derives these SIDs from the name, but resolves the name only once the service or pool exists.
    if ($Account -match '\A(NT SERVICE|IIS AppPool)\\(.+)\z') {
        $isService = $Matches[1] -eq 'NT SERVICE'
        $name = if ($isService) { $Matches[2].ToUpperInvariant() } else { $Matches[2].ToLowerInvariant() }
        $sha1 = [Security.Cryptography.SHA1]::Create()
        try {
            $hash = $sha1.ComputeHash([Text.Encoding]::Unicode.GetBytes($name))
        }
        finally {
            $sha1.Dispose()
        }
        $parts = 0, 4, 8, 12, 16 | ForEach-Object { [BitConverter]::ToUInt32($hash, $_) }
        $authority = if ($isService) { 80 } else { 82 }
        return [Security.Principal.SecurityIdentifier]::new("S-1-5-$authority-$($parts -join '-')")
    }

    return ([Security.Principal.NTAccount]::new($Account)).Translate([Security.Principal.SecurityIdentifier])
}

function Assert-DeploymentItemTrusted {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description,

        [switch]$RejectWrite
    )

    $sidType = [Security.Principal.SecurityIdentifier]
    $trustedSids = @(
        'S-1-5-18'
        'S-1-5-32-544'
        'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464' # TrustedInstaller
        [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    )
    $acl = Get-Acl -LiteralPath $Path
    $owner = $acl.GetOwner($sidType).Value
    if ($owner -notin $trustedSids) {
        throw "$Description is not safe: '$Path' is owned by $owner, not an administrator. Review it, then publish again to a folder only administrators can change."
    }

    # The generic bits (GENERIC_ALL, GENERIC_WRITE) are not named in FileSystemRights.
    $rejected = 0x50000000 -bor
        [int][Security.AccessControl.FileSystemRights]'DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
    if ([IO.Path]::GetPathRoot($Path) -ne $Path) {
        $rejected = $rejected -bor [int][Security.AccessControl.FileSystemRights]::Delete
    }
    if ($RejectWrite) {
        $rejected = $rejected -bor [int][Security.AccessControl.FileSystemRights]'WriteData, AppendData'
    }
    foreach ($rule in $acl.GetAccessRules($true, $true, $sidType)) {
        if ($rule.AccessControlType -eq 'Allow' -and
            ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -eq 0 -and
            $rule.IdentityReference.Value -notin $trustedSids -and
            # App capability SIDs only narrow what the same user may already do.
            $rule.IdentityReference.Value -notlike 'S-1-15-*' -and
            ([int]$rule.FileSystemRights -band $rejected) -ne 0) {
            throw "$Description is not safe: '$Path' can be changed by $($rule.IdentityReference.Value). Use a folder only administrators can change."
        }
    }
}

function Assert-DeploymentTreeTrusted {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description,

        [switch]$Locked
    )

    $ancestor = [IO.Directory]::GetParent($Path.TrimEnd('\'))
    while ($null -ne $ancestor) {
        if ($ancestor.Exists) {
            Assert-DeploymentItemTrusted $ancestor.FullName $Description
        }
        $ancestor = $ancestor.Parent
    }
    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }

    Assert-DeploymentItemTrusted $Path $Description -RejectWrite:$Locked
    $directories = [Collections.Generic.Queue[string]]::new()
    $directories.Enqueue($Path)
    while ($directories.Count -gt 0) {
        foreach ($item in Get-ChildItem -LiteralPath $directories.Dequeue() -Force) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "$Description must not contain a reparse point: '$($item.FullName)'."
            }
            Assert-DeploymentItemTrusted $item.FullName $Description -RejectWrite:($Locked -or -not $item.PSIsContainer)
            if ($item.PSIsContainer) {
                $directories.Enqueue($item.FullName)
            }
        }
    }
}

function Protect-DeploymentTree {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description,

        [Parameter(Mandatory)]
        [Security.Principal.SecurityIdentifier]$ReaderSid
    )

    Assert-DeploymentTreeTrusted $Path $Description

    $administrators = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($administrators)
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($grant in @(
            @([Security.Principal.SecurityIdentifier]::new('S-1-5-18'), 'FullControl'),
            @($administrators, 'FullControl'),
            @($ReaderSid, 'ReadAndExecute'))) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                $grant[0], $grant[1], 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
    }
    Set-Acl -LiteralPath $Path -AclObject $acl

    if ($null -ne (Get-ChildItem -LiteralPath $Path -Force | Select-Object -First 1)) {
        $children = Join-Path $Path '*'
        # Check ownership again before resetting it, in case a file arrived before the root was locked.
        Assert-DeploymentTreeTrusted $Path $Description
        Invoke-DeploymentNativeCommand 'icacls.exe' @($children, '/setowner', '*S-1-5-32-544', '/T')
        Invoke-DeploymentNativeCommand 'icacls.exe' @($children, '/reset', '/T')
    }
    Assert-DeploymentTreeTrusted $Path $Description -Locked
}
