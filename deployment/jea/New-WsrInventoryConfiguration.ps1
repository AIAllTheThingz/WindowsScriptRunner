# Writes the session configuration that Register-WsrInventoryEndpoint.ps1 registers and the tests run.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Path,

    [Parameter(Mandatory)]
    [string]$CollectorAccount,

    [ValidateSet('Inventory', 'ServiceWatch')]
    [string]$Endpoint = 'Inventory'
)

$session = @{
    Inventory = @{
        Guid = '5b6c2d53-0f0e-4d9c-8f0b-51a9d1f0c6b7'
        Description = 'Read-only server inventory for Windows Script Runner.'
        Function = 'Get-WsrServerInventory'
    }
    ServiceWatch = @{
        Guid = '245d9179-aed4-4a25-ab00-b3eacbbe8ee0'
        Description = 'Read-only state of one watched service for Windows Script Runner.'
        Function = 'Get-WsrWatchedService'
    }
}[$Endpoint]
$usersGroup = ([Security.Principal.SecurityIdentifier]'S-1-5-32-545').Translate([Security.Principal.NTAccount]).Value.Split('\')[-1]
# An empty session does not load modules on demand, so the ones that the function uses are named here. Their
# commands stay hidden from the caller. The fixed GUID, author and company keep the file identical between runs.
New-PSSessionConfigurationFile -Path $Path `
    -Guid $session.Guid `
    -Author 'Windows Script Runner' `
    -CompanyName 'Windows Script Runner' `
    -Description $session.Description `
    -SessionType Empty `
    -LanguageMode NoLanguage `
    -RunAsVirtualAccount `
    -RunAsVirtualAccountGroups $usersGroup `
    -ModulesToImport 'CimCmdlets', 'Microsoft.PowerShell.Utility', "WindowsScriptRunner.$Endpoint" `
    -RoleDefinitions @{ $CollectorAccount = @{ VisibleFunctions = $session.Function } }
