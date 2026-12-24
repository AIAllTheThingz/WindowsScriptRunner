# Windows Script Runner

A Windows-only .NET 10 application that runs reviewed PowerShell packages, reads a list of Windows servers and stores typed results in SQL Server. `Web` is a Razor Pages portal with Windows sign-in. `Worker` is a Windows service that runs the jobs. It is not in production.

## Read first

- [docs/roadmap.md](docs/roadmap.md) is the source of truth for status and what comes next. Do not repeat status in this file.
- [docs/README.md](docs/README.md) is the index of all documentation. Decisions are in `docs/decisions/`; read the matching one before changing a design.
- Before changing files under `deployment/`, read [deployment/AGENTS.md](deployment/AGENTS.md).
- Before changing files under `src/WindowsScriptRunner.PowerShell/`, read [its AGENTS.md](src/WindowsScriptRunner.PowerShell/AGENTS.md).

## Build and test

`global.json` accepts only SDK 10.0.302 or a later 10.0.3xx. If `dotnet` reports that no compatible SDK was found, use the one in the user profile. Set it in the same command as the `dotnet` call, because variables do not carry over between tool calls:

```powershell
$env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"; $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
```

The full check. CI runs the same steps on every pull request, except the tool restore and the migration check:

```powershell
dotnet tool restore
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build
dotnet ef migrations has-pending-model-changes --project src\WindowsScriptRunner.Infrastructure --startup-project src\WindowsScriptRunner.Infrastructure --configuration Release --no-build
```

One project or test:

```powershell
dotnet test tests\WindowsScriptRunner.UnitTests --configuration Release --filter "FullyQualifiedName~ServerCollection"
```

- Warnings are errors, including style rules and packages with known vulnerabilities.
- `SqlServerTests` need SQL Server on `localhost` and create and delete their own databases. `PowerShellTests` need PowerShell 7.4 or later.
- The scripts have Pester 5 tests. Always pass `-MaximumVersion 5.99` to `Import-Module Pester`. Run `tests\Setup-TestEnvironment.Tests.ps1` in PowerShell 7, and `deployment\tests` and `tests\Install-ActiveDirectoryForest.Tests.ps1` in Windows PowerShell 5.1. If Windows PowerShell finds only Pester 3.4, import the `Pester.psd1` of a 5.x version from `Documents\PowerShell\Modules\Pester` by its full path.
- To run the application, use `.\Setup-TestEnvironment.ps1` (`-EnableInventory` for a working job, `-Action Stop` to stop). See [docs/development-setup.md](docs/development-setup.md).

## Rules that must hold

- **Only reviewed packages run.** No script upload, no free-form commands, no script text from a request, configuration or SQL.
- **Web never runs PowerShell.** `ProjectBoundaryTests` lists the project references that are allowed. Do not extend that list to make a build pass.
- **Everything risky is off by default:** both packages, the nightly schedule, retention, and migrations at startup.
- **Every page is authorized.** Give each page model `[Authorize]`, with a policy from `AuthorizationPolicies` when only some roles may open it. Test allowed and denied users in `PortalWebFlowTests`, and update `docs/authorization-matrix.md`.
- **A change and its audit event commit together,** through the unit of work. Audit data holds no secrets.
- **Script output is untrusted.** Parse it strictly in `Reporting` and store typed values only, never raw output.
- **Use the right clock.** Any time that is stored or compared between machines is SQL Server time, through `IWorkerCoordinationClock`. `IClock` is only for timing inside the Worker process.
- **This repository is public.** Never commit secrets, or server names, domains, accounts or addresses from a real or test network.

## Changes that touch several places

**A script under `src/WindowsScriptRunner.Automation/Artifacts/`:** a published version never changes. Any edit needs a new version folder and a new SHA-256. The hash is repeated in the source, the installer and the tests; run `git grep -i <old hash>` to find every copy. These files use LF line endings, and everything else uses CRLF.

**A database migration:** create it with the command in [docs/database-migrations.md](docs/database-migrations.md), then update:

- the expected tables in `Setup-TestEnvironment.ps1` (`Get-DatabaseInspection`)
- the table lists and migration count in `MigrationTests.cs`
- `deployment/sql/README.md`, `docs/database-migrations.md` and `docs/database-schema.md`

**A NuGet package:** versions are only in `Directory.Packages.props`.

## Working in this repository

- Branch from an up-to-date `origin/main`, one pull request per change. Pull requests are squash-merged, so the title becomes the commit message: a plain sentence such as "Add the managed server list with CSV import".
- Say in the pull request what was checked and what was not tested. Never report a skipped or unavailable check as passed, and never describe a passing build as production-ready.
- Update the affected docs in the same pull request, including `docs/roadmap.md` when status changes and `docs/validation-report.md` for new test evidence.
- Other sessions may be working in `.claude/worktrees/`. Leave those folders alone.
