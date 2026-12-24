#Requires -Version 5.1
#Requires -PSEdition Desktop
#Requires -RunAsAdministrator

<#
.SYNOPSIS
    Turns a Windows Server 2022 machine into the first domain controller of a new forest.
.DESCRIPTION
    Installs the AD DS and DNS roles with their management tools, creates the forest, and
    restarts the server. Run the same command again after the restart to verify the domain
    controller; on an existing domain controller the script only verifies and changes nothing.

    Set the final computer name and a static IP address before running this script.
.PARAMETER DomainName
    Fully qualified DNS name of the new domain, for example corp.example.com.
.PARAMETER DomainNetbiosName
    Short domain name of up to 15 characters. Windows derives it from DomainName when omitted.
.PARAMETER SafeModeAdministratorPassword
    Directory Services Restore Mode password. Windows prompts for it, with confirmation, when
    omitted. Store it safely: it is needed to recover the domain controller.
.EXAMPLE
    .\Install-ActiveDirectoryForest.ps1 -DomainName corp.example.com

    Prompts for confirmation and the restore mode password, installs, and restarts. Run it
    again after the restart to verify the result.
.EXAMPLE
    .\Install-ActiveDirectoryForest.ps1 -DomainName corp.example.com -WhatIf

    Checks the server and reports what would be done without changing anything.
.EXAMPLE
    .\Install-ActiveDirectoryForest.ps1 -DomainName corp.example.com -SafeModeAdministratorPassword $Password -Confirm:$false

    Runs unattended, where $Password is a SecureString from your secret store.
#>

[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]([a-z0-9-]{0,61}[a-z0-9])\z')]
    [ValidateLength(1, 64)]
    [string]$DomainName,

    [ValidatePattern('\A[a-z0-9]([a-z0-9-]{0,13}[a-z0-9])?\z')]
    [string]$DomainNetbiosName,

    [ValidateNotNull()]
    [securestring]$SafeModeAdministratorPassword
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$operatingSystem = Get-CimInstance -ClassName Win32_OperatingSystem
# ProductType: 1 = workstation, 2 = domain controller, 3 = member or standalone server.
if ($operatingSystem.ProductType -eq 1 -or $operatingSystem.BuildNumber -ne '20348') {
    throw "This script requires Windows Server 2022 (build 20348). Found: $($operatingSystem.Caption), build $($operatingSystem.BuildNumber)."
}

if ($operatingSystem.ProductType -eq 2) {
    $stopped = @(Get-Service -Name NTDS, ADWS, DNS, Netlogon | Where-Object Status -ne 'Running')
    if ($stopped) {
        throw "Domain controller services are not running: $($stopped.Name -join ', '). If the server just started, wait a few minutes and retry."
    }

    $domain = Get-ADDomain -Server localhost
    if ($domain.DNSRoot -ne $DomainName) {
        throw "This server is already a domain controller for '$($domain.DNSRoot)', not '$DomainName'."
    }

    $shares = @(Get-SmbShare).Name
    foreach ($share in 'SYSVOL', 'NETLOGON') {
        if ($share -notin $shares) {
            throw "The $share share is missing. If the server just started, wait a few minutes and retry."
        }
    }

    $locatorRecord = "_ldap._tcp.dc._msdcs.$DomainName"
    if (-not (Resolve-DnsName -Name $locatorRecord -Type SRV -Server 127.0.0.1 -ErrorAction SilentlyContinue |
                Where-Object Type -eq 'SRV')) {
        throw "DNS has no domain controller locator record ($locatorRecord). If the server just started, wait a few minutes and retry."
    }

    Write-Output "Verified: $env:COMPUTERNAME is a working domain controller for $DomainName."
    return
}

if ((Get-CimInstance -ClassName Win32_ComputerSystem).PartOfDomain) {
    throw 'This server is joined to a domain. A new forest can only be created on a standalone server.'
}

# Only a warning: cloud VMs correctly receive a reserved address through DHCP.
if (Get-NetIPInterface -AddressFamily IPv4 -Dhcp Enabled -ConnectionState Connected -ErrorAction SilentlyContinue) {
    Write-Warning 'A network adapter gets its address from DHCP. A domain controller needs a static or reserved IP address.'
}

if (-not $PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Install AD DS and DNS, create the new forest '$DomainName', and restart")) {
    return
}

$feature = Install-WindowsFeature -Name AD-Domain-Services, DNS -IncludeManagementTools -Confirm:$false -ErrorAction Stop
if (-not $feature.Success) {
    throw "Role installation failed: $($feature.ExitCode)."
}
if ($feature.RestartNeeded -ne 'No') {
    throw 'Windows must restart before the forest can be created. Restart the server and run this script again.'
}

$forest = @{
    DomainName  = $DomainName
    InstallDns  = $true
    Force       = $true
    ErrorAction = 'Stop'
}
foreach ($name in 'DomainNetbiosName', 'SafeModeAdministratorPassword') {
    if ($PSBoundParameters.ContainsKey($name)) {
        $forest[$name] = $PSBoundParameters[$name]
    }
}

# Runs Microsoft's prerequisite checks first and restarts the server on success.
$result = Install-ADDSForest @forest
if ($result.Status -ne 'Success') {
    throw "Forest creation failed: $($result.Message) See $env:SystemRoot\debug\dcpromo.log."
}

Write-Output 'Forest created. The server is restarting; run this command again afterwards to verify it.'
