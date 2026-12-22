# Test environment setup validation

## Scope and status

Validation ran on 2026-09-07 UTC for the one-command test setup change. The final .NET sequence passed. Independent live setup on the agent host remains blocked on Windows development-certificate trust; the user subsequently supplied successful startup and rendered-portal evidence from their host. Full acceptance and production readiness are not established.

User-reported evidence from `C:\WindowsScriptRunner` records successful startup at **2026-09-07T14:01:27Z**, a rendered portal at `https://localhost:7127`, and heartbeat `2026-09-07T14:01:27.0770173Z`. This was not an agent-run verification. Rerun/data preservation, stop/restart, failure recovery, and adoption checks remain outstanding; no commit is claimed. The separately supplied Desktop `test-release.log`, last modified September 6, reports 687 passed and 55 failed (54 SQL tests requiring missing LocalDB and one `HandlerExceptionIsObservedAndSafelyReleasesUnstartedLease` timeout); this older log is not evidence of a current regression.

## Live acceptance, 21 December 2026

Run on Windows 11 Pro 10.0.26200 with PowerShell 7.7.1, .NET SDK 10.0.302, a local default SQL Server instance and a non-elevated session, against a new `WindowsScriptRunner_Test` database. The operator approved the certificate prompt. This closes the checks listed as outstanding below; the older sections are kept as history.

| Check | Result |
| --- | --- |
| Trusted HTTPS start | Passed after the certificate fix below. An anonymous portal request returned 401 and `/health/ready` returned 200. |
| Rerun | Passed after the permission fix below. A healthy environment reported `ALREADY RUNNING` with `Changed=false`. |
| Restart and data | Passed. Jobs, reports, audit events, Worker identity and the inventory choice were unchanged. |
| Stop | Passed. No managed process or listener remained; a second stop changed nothing. |
| Failed startup | Passed. With the port held by another socket, Web exited, both processes were cleaned up, the saved configuration stayed selected and the next start succeeded. |
| Crashed Worker | Passed. The next start replaced both processes. |
| Existing database adoption | Refused without consent; passed with `-AdoptExistingDatabase` after the Worker identity fix below, with all data kept. |
| Inventory job off (default) | Passed. The portal returned 409 and wrote no job. |
| Inventory job on | Passed. Requests from the portal's Jobs page completed with one `worker:<guid>` target and one typed report each, in about 10 seconds. |

Defects found and fixed:

- **Rerun without elevation failed.** Setup rewrote the permissions of its existing state directory, which needs `SeSecurityPrivilege`. It now verifies an existing directory and sets permissions only when creating one.
- **Certificate selection broke when an old localhost certificate had lost its private key.** `dotnet dev-certs https --check` then always reports no valid certificate, and Kestrel served an untrusted one. Setup now checks the certificate Kestrel will load, and Kestrel loads only a trusted one.
- **Adoption created a second Worker with an existing name**, so the Worker exited. Setup now reuses the identity this computer already registered.
- **A Worker heartbeat between reading and saving made job requests and lease claims fail with a conflict.** The save now rechecks whether the Worker is still enabled instead of comparing its row version.

Repository checks on the same change: Release build with zero warnings, **773 .NET tests** passed with zero failures or skips, 29 setup and 19 deployment Pester tests passed, and format and the EF pending-model check were clean. PSScriptAnalyzer reported nothing on the setup script, and five "assigned but never used" warnings on its test file, which are false positives for variables set in Pester `BeforeAll` blocks.

## Final repository checks (September)

With session-local user-profile .NET SDK **10.0.302**, all six requested commands passed against the frozen application changes: tool restore, restore, Release build, Release tests, format verification, and the pending-model check. Build reported zero warnings/errors; **742 tests passed, zero failed, zero skipped**. EF reported no changes since the last migration.

PowerShell 7.6.5 parsed both setup/test scripts without errors. PSScriptAnalyzer 1.25.0 reported zero warnings/errors. Independent Pester 5.8.0 initially passed six tests and failed eight because test executable discovery combined two installed `dotnet` paths. After selecting one executable, an implementation-agent run reported 13 passed and one Web command-line test process timeout; that earlier transient failure remains part of the evidence. The final independent rerun passed **14 tests, zero failed, zero skipped** in 32.78 seconds with both SDK installations on PATH. The changed test file also passed analyzer review. The passing final run does not establish that the earlier timeout's cause was resolved.

```powershell
Import-Module Pester -RequiredVersion 5.8.0
Invoke-Pester -Path .\tests\Setup-TestEnvironment.Tests.ps1 -Output Detailed
Invoke-ScriptAnalyzer -Path .\Setup-TestEnvironment.ps1 -Severity Warning,Error
Invoke-ScriptAnalyzer -Path .\tests\Setup-TestEnvironment.Tests.ps1 -Severity Warning,Error
```

## Baseline checks

### SDK patch-resolution follow-up

After correcting setup to let `dotnet --version` resolve `global.json` from the repository directory, an independent targeted Pester run passed both resolver cases: native `latestPatch` selection from a lower feature-band patch while restoring the caller directory, and fallback after an incompatible host. Result: **2 passed, zero failed/skipped; 14 other tests not run**. Setup and test files passed parser checks and PSScriptAnalyzer 1.25.0 with zero warnings/errors; `git diff --check` passed. No full .NET-suite or live setup rerun was performed for this correction; the certificate-consent acceptance block remains.

### Missing sqlcmd diagnostic follow-up

The missing-executable guard now checks the discovered command before reading `Source`. Independent setup-safety and SDK tests passed **9 cases, zero failed/skipped; 8 external-application tests not run**. The new regression verifies the actionable missing-sqlcmd error and zero SQL calls, configuration writes, or application starts. No pre-fix failing test run is claimed. Parser, PSScriptAnalyzer 1.25.0, and diff checks passed; no full .NET suite, live setup, or installation was performed for this correction.

### Child environment cleanup follow-up

Independent setup, SDK, and launch-helper tests passed **11 cases, zero failed/skipped; 8 external-application tests not run**. Two real PowerShell child processes verified absent inherited settings and the selected configuration marker, plus exact restoration of conflicting, empty, and absent parent values. Inspection confirmed cleanup when the parent configuration marker was originally absent and migration connection restoration preserving absent versus empty; those branches were not separately exercised by the new child tests. Parser, PSScriptAnalyzer 1.25.0, and diff checks passed. Authentication, process identity, and disabled automation boundaries were preserved. No full .NET suite, live SQL, certificate operation, or successful Worker startup was verified by this bounded check.

### Startup diagnostics follow-up

Independent setup/helper/SDK/readiness tests passed **15 cases, zero failed/skipped; 8 external-application tests not run**. Coverage includes early child exit, exited-process readiness failure, retained probe errors on timeout, the configured readiness URL, and one structured result only after heartbeat advancement. Parser, PSScriptAnalyzer 1.25.0, and diff checks passed. Review confirmed information-stream status messages, bounded log excerpts, preserved original failures, and unchanged authentication/automation boundaries.

An actual `-WhatIf` with the proposed database, `BUILTIN\Administrators`, and `-WebPort 7128` printed preflight, `https://localhost:7128`, and the log directory, without `SUCCESS` or `ALREADY RUNNING`. State-file hashes were unchanged and SQL confirmed the proposed database remained absent. This check did not start applications or modify certificate trust; full live acceptance remains unverified.

The initial six commands stopped at SDK resolution: the system-installed SDKs did not satisfy `global.json`. Retrying with the existing user-profile SDK selected through session-local `DOTNET_ROOT` and `PATH` used .NET SDK **10.0.302**. No SDK policy or machine-wide environment setting was changed.

| Command | Actual result |
| --- | --- |
| `dotnet tool restore` | Passed; dotnet-ef 10.0.10 restored |
| `dotnet restore` | Passed |
| `dotnet build --configuration Release` | Passed; zero warnings and errors |
| `dotnet test --configuration Release` | Passed; 742 passed, zero failed, zero skipped |
| `dotnet format --verify-no-changes` | Failed; CRLF markers in Web/Worker `Program.cs`, `PortalWebFlowTests.cs`, and `MigrationTests.cs` |
| EF pending-model check below | Passed; no model changes since the last migration |

```powershell
dotnet tool run dotnet-ef migrations has-pending-model-changes --project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --startup-project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --configuration Release --no-build
```

Test totals: Unit 408, Security 110, Worker 55, SQL Server 56, PowerShell 110, Integration 3. These ran on Windows, including the SQL Server and real PowerShell suites. Implementation edits overlapped this baseline, so it is not final-revision acceptance evidence.

Raw logs are retained outside Git by the validating operator; machine configuration, generated state, and credentials are not included here.

## Setup checks performed

The first actual `-WhatIf` invocation exposed suppressed read-only member extraction under PowerShell's inherited WhatIf preference. After implementation remediation, the same check passed. SQL and filesystem inspection confirmed that the proposed database and default state directory remained absent.

```powershell
.\Setup-TestEnvironment.ps1 -DatabaseName WindowsScriptRunner_SetupTest_20260907 -AdministratorGroup 'BUILTIN\Administrators' -WhatIf
```

A real first run with those explicit inputs reached `dotnet dev-certs https --trust` and waited for Windows certificate consent. After the unresolved prompt blocked verification, only the two setup-owned trust processes were cancelled after matching their command lines, parent relationship, and creation times. Setup failed normally and released its mutex. Certificate verification was not bypassed and no certificate was removed.

SQL inspection confirmed that the dedicated database had **not been created**. The protected state directory contains empty `Logs` and `DatabaseOwnership` directories; no successful state, runtime journal, or application configuration was committed there. No managed Web/Worker application was started.

Real negative preflight checks also passed: an unreachable local SQL port, nonexistent group, existing user identity supplied as a group, and a temporary occupied loopback port each produced a specific rejection. The temporary listener was closed and SQL confirmed that the proposed database remained absent.

## Outstanding verification at the September checkpoint

All of these were completed in the December run above.

- Dedicated database: first run, rerun, preserved data and Worker identity, stop/restart, and no duplicate managed applications.
- Live readiness: Web database readiness and subsequent Worker heartbeat advancement.
- Failure paths after persisted setup: failed startup, partial-state recovery, and safe existing-database adoption.

Passing baseline tests or WhatIf did not prove them.

At the September validation checkpoint these changes remained local. Resume with the one-command setup in an interactive Windows session, approve the development-certificate trust dialog, and complete the outstanding live checks before acceptance.

## Review limitations

The pinned upstream sources were retrieved and their 58 manifest hashes verified. Standards reading is partial; this record does not claim complete external-baseline application. The platform rejected a separate validation agent because its agent-thread limit was reached, so the existing independent reviewer was reused for validation and documentation. Full compliance with the prescribed model-role allocation is not claimed.

Production IIS/Windows Service rollout, certificate/SPN/Kerberos deployment, backup/restore rehearsal, and production approval are outside this test setup evidence.
