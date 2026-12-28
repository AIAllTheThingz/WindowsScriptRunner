# Deployment tooling

This folder contains the operator-run deployment scripts. No production deployment has been performed, and
Phase 9 acceptance is still open.

- `iis/Install-WindowsScriptRunnerWeb.ps1` configures an HTTPS IIS site, an application pool, the
  ASP.NET Core published output, and a locked-down publish folder;
- `windows-service/Install-WindowsScriptRunnerWorker.ps1` installs or upgrades the Worker service,
  configures automatic restart actions, registers its event log source, and locks down the publish folder;
- `sql/Invoke-ReviewedMigration.ps1` takes and verifies a `COPY_ONLY` backup before applying an
  idempotent, reviewed migration script through Windows-integrated `sqlcmd`;
- `powershell/Install-ReviewedAutomationArtifact.ps1` verifies the compile-pinned SHA-256 before
  atomically installing a reviewed artifact into a locked-down, dedicated folder; and
- `jea/Register-WsrInventoryEndpoint.ps1` registers a read-only endpoint on a server: the inventory
  endpoint where the Worker collects, or the [service watch endpoint](jea/README.md#watch-the-dummy-service) where it
  watches the dummy service. `jea/Unregister-WsrInventoryEndpoint.ps1` removes it.

Before using them, prepare each server with
[`PSScripts/Install-ServerPrerequisites.ps1`](../PSScripts/Install-ServerPrerequisites.ps1), which
installs what is missing for its role: domain controller, portal, IIS, SQL Server, command and control
(the Worker), or general. It was run on eight Windows Server 2022 test servers on 2026-12-23. The
[deployment runbook](../docs/phase-9-deployment.md#prepare-the-servers) lists what each role installs.

All scripts in this folder that change something support `-WhatIf` and report what happened. The four
installers require an `ExpectedMachineGuid` and report `Applied`, `WhatIf`, or `Declined`. Removing the endpoint
requires it too; registering runs on many servers and checks the domain instead. The endpoint scripts report
`Registered`, `Unchanged`, `Removed`, `NotRegistered`, `WhatIf`, or `Declined`. IIS and endpoint tooling
requires native 64-bit Windows PowerShell 5.1. The IIS installer checks for the IIS modules and the ASP.NET
Core 10 runtime first. The scripts require absolute local paths, accept no database passwords or application
secrets, and do not enable application startup migrations. Production operators must supply the service
identity, certificate, protected configuration, backup location, and maintenance-window approval from the target environment.

The scripts are deployment building blocks, not evidence of a completed production rollout. A
representative Windows Server/IIS host, SQL Server backup and restore rehearsal, certificate and
SPN/Kerberos validation, secret-provider integration, observability export, retention policy, and
end-to-end upgrade/rollback sign-off remain outstanding Phase 9 work.

On a host with Pester 5.8 and PSScriptAnalyzer 1.25 installed, run the deployment regression tests
in native 64-bit Windows PowerShell 5.1:

```powershell
Import-Module Pester -MinimumVersion 5.0 -MaximumVersion 5.99
Invoke-Pester .\deployment\tests -Output Detailed
```

These tests use mocks and temporary directories. They do not change IIS or migrate SQL Server.
Tests that change folder ownership run only when elevated. The Worker service test installs, upgrades,
starts, and removes a real service, and runs only on GitHub-hosted runners, as does the test that runs the
prerequisites script for real. [Development setup](../docs/development-setup.md#test-the-powershell-scripts)
explains how to install Pester 5.

See the component runbooks:

- [IIS](iis/README.md)
- [Windows Service](windows-service/README.md)
- [SQL Server](sql/README.md)
- [PowerShell artifact](powershell/README.md)
- [Inventory endpoint](jea/README.md)
