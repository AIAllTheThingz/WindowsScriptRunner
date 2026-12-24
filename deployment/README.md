# Phase 9 deployment foundation

Phase 9 is in progress. The repository now contains explicit operator-run deployment tooling for
the first production-hardening seam:

- `iis/Install-WindowsScriptRunnerWeb.ps1` configures an HTTPS IIS site, an application pool, the
  ASP.NET Core published output, and a locked-down publish folder;
- `windows-service/Install-WindowsScriptRunnerWorker.ps1` installs or upgrades the Worker service,
  configures automatic restart actions, and locks down the publish folder;
- `sql/Invoke-ReviewedMigration.ps1` takes and verifies a `COPY_ONLY` backup before applying an
  idempotent, reviewed migration script through Windows-integrated `sqlcmd`;
- `powershell/Install-ReviewedAutomationArtifact.ps1` verifies the compile-pinned SHA-256 before
  atomically installing a reviewed inventory artifact into a locked-down, dedicated folder; and
- `jea/Register-WsrInventoryEndpoint.ps1` registers the read-only inventory endpoint on a server that is
  collected from, and `jea/Unregister-WsrInventoryEndpoint.ps1` removes it.

Before using them, prepare each server with
[`PSScripts/Install-ServerPrerequisites.ps1`](../PSScripts/Install-ServerPrerequisites.ps1), which
installs what is missing for its role: domain controller, portal, IIS, SQL Server, command and control
(the Worker), or general. It has not been run on a real server yet.

All scripts in this folder that change something support `-WhatIf`, require an `ExpectedMachineGuid` (the endpoint scripts, which run on many servers, check the domain instead), and report whether work was
`Applied`, `WhatIf`, or `Declined`. IIS tooling requires native 64-bit Windows PowerShell 5.1 and
preflights IIS modules and the ASP.NET Core 10 runtime. The scripts require absolute local paths, avoid accepting database
passwords or application secrets, and do not enable application startup migrations. Production
operators must supply the service identity, certificate, protected configuration, backup location,
and maintenance-window approval from the target environment.

The scripts are deployment building blocks, not evidence of a completed production rollout. A
representative Windows Server/IIS host, SQL Server backup and restore rehearsal, certificate and
SPN/Kerberos validation, secret-provider integration, observability export, retention policy, and
end-to-end upgrade/rollback sign-off remain outstanding Phase 9 work.

On a host with Pester 5.8 and PSScriptAnalyzer 1.25 installed, run the deployment regression tests
in native 64-bit Windows PowerShell 5.1:

```powershell
Invoke-Pester .\deployment\tests -Output Detailed
```

These tests use mocks and temporary directories. They do not change IIS or migrate SQL Server.
Tests that change folder ownership run only when elevated. The Worker service test installs, upgrades,
starts, and removes a real service, and runs only on GitHub-hosted runners.

See the component runbooks:

- [IIS](iis/README.md)
- [Windows Service](windows-service/README.md)
- [SQL Server](sql/README.md)
- [PowerShell artifact](powershell/README.md)
- [Inventory endpoint](jea/README.md)
