Describe 'Install-ActiveDirectoryForest' {
    BeforeAll {
        # The tests mock every system command, so they need neither elevation nor Windows Server.
        $source = Join-Path (Split-Path -Parent $PSScriptRoot) 'PSScripts\Install-ActiveDirectoryForest.ps1'
        $installer = Join-Path $TestDrive 'Install-ActiveDirectoryForest.ps1'
        Get-Content -LiteralPath $source | Where-Object { $_ -notmatch '^#Requires' } |
            Set-Content -LiteralPath $installer

        function Install-WindowsFeature {
            [CmdletBinding(SupportsShouldProcess)]
            param([string[]]$Name, [switch]$IncludeManagementTools)
        }
        function Install-ADDSForest {
            [CmdletBinding()]
            param($DomainName, $DomainNetbiosName, $SafeModeAdministratorPassword, [switch]$InstallDns, [switch]$Force)
        }
        function Get-ADDomain { [CmdletBinding()] param($Server) }
        function Get-SmbShare { [CmdletBinding()] param() }
        function Resolve-DnsName { [CmdletBinding()] param($Name, $Type, $Server) }
        function Get-NetIPInterface { [CmdletBinding()] param($AddressFamily, $Dhcp, $ConnectionState) }
    }

    BeforeEach {
        # One shared object: $script: inside a mock would mean the installer's scope, not this file's.
        $state = @{
            OS            = [pscustomobject]@{ ProductType = 3; BuildNumber = '20348'; Caption = 'Test OS' }
            PartOfDomain  = $false
            ServiceStatus = 'Running'
            Shares        = 'SYSVOL', 'NETLOGON'
        }
        Mock Get-CimInstance { $state.OS } -ParameterFilter { $ClassName -eq 'Win32_OperatingSystem' }
        Mock Get-CimInstance { [pscustomobject]@{ PartOfDomain = $state.PartOfDomain } } -ParameterFilter { $ClassName -eq 'Win32_ComputerSystem' }
        Mock Get-NetIPInterface { }
        Mock Install-WindowsFeature { [pscustomobject]@{ Success = $true; RestartNeeded = 'No'; ExitCode = 'Success' } }
        Mock Install-ADDSForest { [pscustomobject]@{ Status = 'Success'; Message = '' } }
        Mock Get-Service { [pscustomobject]@{ Name = 'NTDS'; Status = $state.ServiceStatus } }
        Mock Get-ADDomain { [pscustomobject]@{ DNSRoot = 'corp.example.com' } }
        Mock Get-SmbShare { $state.Shares | ForEach-Object { [pscustomobject]@{ Name = $_ } } }
        Mock Resolve-DnsName { [pscustomobject]@{ Type = 'SRV' } }
    }

    It 'installs the roles and creates the forest with the supplied values' {
        $password = [securestring]::new()
        & $installer -DomainName corp.example.com -DomainNetbiosName CORP -SafeModeAdministratorPassword $password -Confirm:$false

        Should -Invoke Install-WindowsFeature -Times 1 -Exactly
        Should -Invoke Install-ADDSForest -Times 1 -Exactly -ParameterFilter {
            $DomainName -eq 'corp.example.com' -and $DomainNetbiosName -eq 'CORP' -and
            $SafeModeAdministratorPassword -is [securestring] -and $InstallDns -and $Force
        }
    }

    It 'leaves the password prompt to Windows when none is supplied' {
        & $installer -DomainName corp.example.com -Confirm:$false
        Should -Invoke Install-ADDSForest -Times 1 -Exactly -ParameterFilter { $null -eq $SafeModeAdministratorPassword }
    }

    It 'changes nothing with -WhatIf' {
        & $installer -DomainName corp.example.com -WhatIf
        Should -Invoke Install-WindowsFeature -Times 0 -Exactly
        Should -Invoke Install-ADDSForest -Times 0 -Exactly
    }

    It 'warns about DHCP and continues' {
        Mock Get-NetIPInterface { [pscustomobject]@{ InterfaceAlias = 'Ethernet' } }
        & $installer -DomainName corp.example.com -Confirm:$false -WarningVariable warnings -WarningAction SilentlyContinue
        $warnings | Should -BeLike '*DHCP*'
        Should -Invoke Install-ADDSForest -Times 1 -Exactly
    }

    It 'rejects <Reason> before changing anything' -ForEach @(
        @{ Reason = 'a workstation'; ProductType = 1; Build = '20348'; Joined = $false; Message = '*requires Windows Server 2022*' }
        @{ Reason = 'another server version'; ProductType = 3; Build = '26100'; Joined = $false; Message = '*requires Windows Server 2022*' }
        @{ Reason = 'a domain member'; ProductType = 3; Build = '20348'; Joined = $true; Message = '*joined to a domain*' }
    ) {
        $state.OS.ProductType = $ProductType
        $state.OS.BuildNumber = $Build
        $state.PartOfDomain = $Joined
        { & $installer -DomainName corp.example.com -Confirm:$false } | Should -Throw $Message
        Should -Invoke Install-WindowsFeature -Times 0 -Exactly
    }

    It 'rejects the domain name <_>' -ForEach 'corp', 'corp.', '-corp.example.com', 'corp example.com', "corp.example.com`n" {
        { & $installer -DomainName $_ -Confirm:$false } | Should -Throw '*DomainName*'
        Should -Invoke Install-WindowsFeature -Times 0 -Exactly
    }

    It 'does not create the forest while a restart is pending' {
        Mock Install-WindowsFeature { [pscustomobject]@{ Success = $true; RestartNeeded = 'Yes'; ExitCode = 'SuccessRestartRequired' } }
        { & $installer -DomainName corp.example.com -Confirm:$false } | Should -Throw '*must restart*'
        Should -Invoke Install-ADDSForest -Times 0 -Exactly
    }

    It 'reports a failed promotion' {
        Mock Install-ADDSForest { [pscustomobject]@{ Status = 'Error'; Message = 'Prerequisite failed.' } }
        { & $installer -DomainName corp.example.com -Confirm:$false } | Should -Throw '*Prerequisite failed.*'
    }

    Context 'on an existing domain controller' {
        BeforeEach { $state.OS.ProductType = 2 }

        AfterEach {
            Should -Invoke Install-WindowsFeature -Times 0 -Exactly
            Should -Invoke Install-ADDSForest -Times 0 -Exactly
        }

        It 'verifies a healthy domain controller' {
            & $installer -DomainName corp.example.com | Should -BeLike 'Verified:*'
        }

        It 'rejects a different domain' {
            { & $installer -DomainName other.example.com } | Should -Throw "*already a domain controller for 'corp.example.com'*"
        }

        It 'reports stopped services' {
            $state.ServiceStatus = 'Stopped'
            { & $installer -DomainName corp.example.com } | Should -Throw '*not running: NTDS*'
        }

        It 'reports a missing share' {
            $state.Shares = 'SYSVOL'
            { & $installer -DomainName corp.example.com } | Should -Throw '*NETLOGON share is missing*'
        }

        It 'reports a missing locator record' {
            Mock Resolve-DnsName { [pscustomobject]@{ Type = 'SOA' } }
            { & $installer -DomainName corp.example.com } | Should -Throw '*no domain controller locator record*'
        }
    }
}
