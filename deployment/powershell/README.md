# PowerShell deployment

## Status

The isolated PowerShell 7 execution boundary and three reviewed production artifacts are implemented. Phase 9 now provides `Install-ReviewedAutomationArtifact.ps1`, which verifies the compile-pinned SHA-256 and atomically installs one artifact under a separate absolute root. A production install has not been performed.

| `-Package` | Reviewed source under `src/WindowsScriptRunner.Automation/Artifacts` |
| --- | --- |
| `LocalHostInventory` (default) | `windows.local-host-inventory/1.0.0/Collect-LocalHostInventory.ps1` |
| `RemoteServerInventory` | `windows.remote-server-inventory/1.0.0/Collect-RemoteServerInventory.ps1` |
| `ServiceWatch`, needed only when `WatchService` is on | `windows.service-watch/1.0.0/Read-WatchedService.ps1` |

Run the installer once for each artifact you use; all use the same install root. The files end up below `<InstallRoot>\automation`; set `PowerShellExecution:AllowedScriptRoot` to that folder. The Automation project copies each file to the same path below `automation/` in the Worker build and publish output. The compiled catalog pins its relative path and SHA-256. Runtime configuration may select only the absolute trusted root and a separate working root; it cannot replace the package identity, path, hash, phases, or parameter allowlist.

The installer requires `ExpectedMachineGuid` and provides installation, upgrade protection, staging, hash verification, lockdown of the install root (which must hold nothing else), and explicit `Applied`/`WhatIf`/`Declined` status. It does not install PowerShell, alter execution policy, retrieve secrets, or perform an automatic rollback. Runtime installation, integrity monitoring, working-root provisioning, and representative-host verification remain outstanding. Operators must not copy or modify the artifact independently of its reviewed catalog metadata.

See [PowerShell execution boundary](../../docs/powershell-execution-boundary.md) and [security](../../docs/security.md).
