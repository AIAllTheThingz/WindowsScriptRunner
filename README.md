# Windows Script Runner

Windows Script Runner is a Windows-hosted .NET application for controlled automation. It reads the Worker's own host and, once turned on, the Windows servers in a managed list. It has not been deployed to production.

## Current status

The solution includes:

- an independent Domain model and Application use cases;
- SQL Server persistence, migrations, health checks, and transactional auditing;
- a fenced, lease-backed Worker queue with SQL-authoritative coordination time;
- an isolated PowerShell 7 child-process boundary;
- two reviewed, hash-pinned production packages, `windows.local-host-inventory` and `windows.remote-server-inventory`, both version `1.0.0`;
- a reviewed, hash-pinned watch script, `windows.service-watch` version `1.0.0`, which reads the state of one dummy service on one listed server and records each new start; it is off by default and starts nothing;
- strict Local Host Inventory parsing with immutable typed report persistence;
- a server list with CSV import, read-only inventory collection from those servers, on request or each night, a patch report that compares each server with a baseline, automatic baselines from Microsoft's update feed, and deletion of old results; collection, its schedule, the feed and the deletion are off by default;
- a Negotiate-protected Razor Pages portal with SID-based authorization, a dashboard, job list, Workers page, server list, collection results, patch report, safe typed inventory views, and trusted approval/rejection workflow; and
- installers for IIS, the Worker service, SQL migrations, the reviewed scripts and the read-only endpoints, plus a prerequisites script for each server role.

The local inventory package is ReadOnly, local-only, parameterless, and DryRun-only. Its successful result is validated against the exact schema and stored as one typed SQL report in the same transaction that completes the job, removes the lease, and records bounded audit metadata. Raw stdout, stderr, and arbitrary JSON are not persisted.

The remote package is also ReadOnly and DryRun-only. It takes one argument, the server name, and signs in with Kerberos as the Worker's service account. Each server is its own job, and its typed result or failure reason is stored in the transaction that ends that job.

Phases 1–8, the Phase 9 deployment tooling, the server list, collection, the patch report, the nightly schedule with data retention, and the prerequisites script are merged into `main`. Collection [passed in a test domain](docs/validation-report.md#server-collection-in-a-test-domain), and so did its [pilot](docs/validation-report.md#pilot-with-10-listed-servers-in-a-test-domain) there: 8 servers were collected, and 2 more list entries failed as planned. Collection, the nightly schedule and data retention stay off by default, and data retention has not run with real servers; see the [roadmap](docs/roadmap.md). Representative-environment validation, backup/restore and rollback rehearsal, operational ownership, and production approval remain open Phase 9 work. No production rollout is claimed.

## Solution structure

- `src/WindowsScriptRunner.Web` — Razor Pages portal and liveness/readiness endpoints
- `src/WindowsScriptRunner.Worker` — registration, heartbeat, queue polling, lease renewal/recovery, dispatch, the nightly collection schedule, and the service watch
- `src/WindowsScriptRunner.Application` — use-case handlers and persistence, audit, clock, and report abstractions
- `src/WindowsScriptRunner.Automation` — reviewed package catalog, registration, PowerShell orchestration, the two production handlers, and the service watch reader
- `src/WindowsScriptRunner.Domain` — aggregates, lifecycle rules, identifiers, managed servers, and immutable report model
- `src/WindowsScriptRunner.Infrastructure` — EF Core SQL Server persistence, repositories, migrations, and health checks
- `src/WindowsScriptRunner.Contracts` — immutable transport DTOs
- `src/WindowsScriptRunner.PowerShell` — bounded out-of-process PowerShell 7 execution
- `src/WindowsScriptRunner.Reporting` — strict inventory parsing, validation, canonicalization, and digest calculation
- `tests` — unit, security, Worker, SQL Server, integration, real PowerShell, and setup-script tests
- `automation` — reserved repository-maintenance automation area
- `deployment` — deployment tooling, its tests, runbooks, and status
- `PSScripts` — `Install-ServerPrerequisites.ps1`, which prepares a server for its role, `Install-WsrDummyService.ps1`, which installs the service that the Worker can watch in a test domain, and `Install-ActiveDirectoryForest.ps1`
- `docs` — architecture, security, operations, ADRs, roadmap, and validation evidence

## Prerequisites

- Git
- A .NET SDK compatible with `global.json`: 10.0.302 or a later 10.0.3xx patch; 10.0.400 alone does not satisfy its `latestPatch` policy
- PowerShell 7.4 or later for real execution tests and the reviewed packages
- SQL Server; the default SQL Server instance on `localhost` is used for development and tests
- Microsoft `sqlcmd` on PATH for the one-command test setup

## Start a test environment

From the repository root in PowerShell 7.4 or later on Windows:

```powershell
.\Setup-TestEnvironment.ps1
```

The script prompts for a database and existing Windows administrator group, resolves the group SID, applies migrations, and starts Web and Worker. Accept the Windows development-certificate trust dialog when prompted. Configuration and logs stay under your local application-data directory. Subsequent runs reuse saved settings and healthy managed processes.

Add `-EnableInventory` to run the Local Host Inventory job end to end from the portal's Jobs page. It is off by default.

Use `-Action Stop` or `-Action Restart` with the same script. See [development setup](docs/development-setup.md) for SQL permissions, overrides, recovery, and limitations, and [test setup validation](docs/test-environment-validation.md) for actual verification status.

## Validate the solution

```powershell
dotnet tool restore
dotnet restore
dotnet build --configuration Release
dotnet test --configuration Release
dotnet format --verify-no-changes
dotnet tool run dotnet-ef migrations has-pending-model-changes --project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --startup-project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --configuration Release --no-build
```

The PowerShell scripts have separate Pester tests; see [development setup](docs/development-setup.md#test-the-powershell-scripts). Windows CI runs the restore, build, test and format commands and the Pester tests on every pull request.

The current full-suite evidence and historical phase validation are recorded in the [validation report](docs/validation-report.md).

See [development setup](docs/development-setup.md) for local configuration and startup instructions.

## Deploy and collect

1. Prepare each server with [`Install-ServerPrerequisites.ps1`](PSScripts/Install-ServerPrerequisites.ps1).
2. Follow the [deployment runbook](docs/phase-9-deployment.md) and the [component runbooks](deployment/README.md).
3. To collect from other servers, follow [inventory endpoint](deployment/jea/README.md). Try it in a test domain first, then on about 10 servers.

## Operational defaults

- `Persistence:ApplyMigrationsOnStartup` is `false`.
- `Automation:LocalHostInventory:Enabled` is `false`.
- `Automation:LocalHostInventory:RegisterOnStartup` is `false`.
- `Automation:RemoteServerInventory:Enabled` is `false`; enabling it also needs `AllowedDomainSuffixes`.
- `Automation:RemoteServerInventory:WatchService` is `false`, and it has no effect while the remote package is disabled.
- Production Worker identity requires a stable non-empty `Worker:NodeId`.
- The trusted script root and execution working root must be absolute, local, and non-overlapping.
- Web and Worker read an optional JSON file outside the release when `WindowsScriptRunnerConfig` holds its absolute path. Environment variables and command-line options override it.
- Web authenticates with Windows Negotiate. Configure only approved Windows group SIDs through protected environment-specific configuration; `AdministratorGroupSids` must be non-empty outside tests.

Apply reviewed migrations before production startup. Startup migration is an explicit controlled-environment option, not the production default.

## Current limitations

- Only the two reviewed inventory packages and the reviewed watch script are executable, and none has side effects or stored credentials.
- The service watch has not run against a real server; the second server of its rule is only saved.
- The local package has no parameters, remoting, or network access. The remote package connects only to listed servers in the configured domains; see [inventory endpoint](deployment/jea/README.md).
- Queue routing is constrained to the exact `(JobWorkKind, ScriptVersionId)` supported route.
- Web shows inventory only through authenticated, authorized pages backed by safe typed view models. It has no generic report endpoint or raw-output download.
- The Scripts and Audit pages are placeholders without data and are not in the navigation.
- No package supports Execute, so the approval workflow is implemented and tested but no current package reaches it.
- Windows Negotiate, stable SID identity mapping, authorization, trusted approval fingerprints, and approval/rejection workflow are implemented; IIS/Kerberos/SPN/HTTPS deployment validation is not.
- External secret retrieval and injection are not implemented.
- There is no generic package discovery, arbitrary script upload, generic reporting, or operating-system sandbox.
- Representative IIS/Windows Service installation, production SQL rollout, backup/restore rehearsal, certificate/SPN/Kerberos validation, and operational deployment sign-off are not complete.
- There is no password, application session, account provisioning, identity federation, or server-side Windows sign-out; Windows-session sign-out guidance is provided instead.
- The product is not production-ready.

## Documentation

Start with the [documentation index](docs/README.md), [roadmap](docs/roadmap.md), [Windows authentication](docs/windows-authentication.md), [authorization matrix](docs/authorization-matrix.md), [approval workflow](docs/approval-workflow.md), [architecture](docs/architecture.md), [security model](docs/security.md), and [validation report](docs/validation-report.md).
