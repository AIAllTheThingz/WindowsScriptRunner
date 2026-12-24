# Writes the session configuration that Register-WsrInventoryEndpoint.ps1 registers and the tests run.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Path,

    [Parameter(Mandatory)]
    [string]$CollectorAccount
)

$usersGroup = ([Security.Principal.SecurityIdentifier]'S-1-5-32-545').Translate([Security.Principal.NTAccount]).Value.Split('\')[-1]
# An empty session does not load modules on demand, so the ones that the function uses are named here. Their
# commands stay hidden from the caller. The fixed GUID, author and company keep the file identical between runs.
New-PSSessionConfigurationFile -Path $Path `
    -Guid '5b6c2d53-0f0e-4d9c-8f0b-51a9d1f0c6b7' `
    -Author 'Windows Script Runner' `
    -CompanyName 'Windows Script Runner' `
    -Description 'Read-only server inventory for Windows Script Runner.' `
    -SessionType Empty `
    -LanguageMode NoLanguage `
    -RunAsVirtualAccount `
    -RunAsVirtualAccountGroups $usersGroup `
    -ModulesToImport 'CimCmdlets', 'Microsoft.PowerShell.Utility', 'WindowsScriptRunner.Inventory' `
    -RoleDefinitions @{ $CollectorAccount = @{ VisibleFunctions = 'Get-WsrServerInventory' } }
