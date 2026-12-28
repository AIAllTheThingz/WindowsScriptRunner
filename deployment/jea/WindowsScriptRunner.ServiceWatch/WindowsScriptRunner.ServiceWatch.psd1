@{
    RootModule = 'WindowsScriptRunner.ServiceWatch.psm1'
    ModuleVersion = '1.0.0'
    GUID = '04e6db75-a8cf-4518-9814-4628985b1a89'
    Author = 'Windows Script Runner'
    Description = 'Read-only state of one watched service for the Windows Script Runner service watch endpoint.'
    PowerShellVersion = '5.1'
    FunctionsToExport = @('Get-WsrWatchedService')
    CmdletsToExport = @()
    VariablesToExport = @()
    AliasesToExport = @()
}
