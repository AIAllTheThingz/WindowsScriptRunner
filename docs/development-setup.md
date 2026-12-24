# Development setup

## One-command test environment

From the repository root in **PowerShell 7.4 or later on Windows**, run:

```powershell
.\Setup-TestEnvironment.ps1
```

Install these prerequisites first:

- Git and a .NET SDK compatible with `global.json`: **10.0.302 or a later 10.0.3xx patch**, including 10.0.303. The `latestPatch` policy does not accept 10.0.400 alone. Setup searches PATH, `%USERPROFILE%\.dotnet`, and the system .NET installation; it does not install an SDK or change machine-wide environment variables.
- SQL Server running locally. The default `localhost` selects the default **MSSQLSERVER** instance. LocalDB and remote SQL hosts are not supported.
- Microsoft's `sqlcmd.exe` on PATH.
- An existing local or domain Windows group approved for portal administration. Your browser's Windows identity must belong to that group to access administrator pages. Windows removes `BUILTIN\Administrators` from non-elevated sessions, so a normal browser window is denied with that default; choose another group you belong to, or use an elevated browser. Setup warns when the chosen group is not active in your session.
- An integrated SQL login with `CREATE ANY DATABASE` for a new database, or `db_owner`/database `CONTROL` for an existing database, plus permission to read its database identity metadata. Setup checks these permissions before modifying the database.
- A free local HTTPS port, default **7127**. Internet/package-feed access may be needed to restore repository tools and build dependencies.

First run prompts for a test database name and an existing Windows administrator group. Enter accepts the offered `WindowsScriptRunner_Test` and `BUILTIN\Administrators` defaults. Setup resolves and validates the group SID; there is no SID copying, account creation, or authentication bypass.

Setup prints pending migrations, builds Web and Worker, creates the selected database if necessary, applies migrations, and starts both applications in the background. If a trusted ASP.NET Core development HTTPS certificate is missing, **Windows may display a certificate-trust confirmation dialog**. Approve that local development certificate to continue; certificate verification is not bypassed. Kestrel is configured to load a trusted localhost certificate from your personal store, so older untrusted ones are ignored. The application readiness wait starts after prerequisite/build/migration work and defaults to 90 seconds.

Successful output includes the portal URL, configuration and log locations, Worker identity, fresh heartbeat, and stop/restart commands. The default portal is [https://localhost:7127](https://localhost:7127). Web readiness checks SQL connectivity and pending migrations; setup also waits for Worker heartbeat advancement after registration. Use a Windows-authenticated browser for the portal; an anonymous health response is not proof of administrator access.

Setup prints stage messages and the effective portal URL and log directory. `SUCCESS` or `ALREADY RUNNING` appears only after readiness succeeds, with process IDs and individual log paths. Startup errors identify the failing stage and include bounded log excerpts where available; readiness timeouts retain the last Web/SQL probe errors and heartbeat status. Early child exits fail promptly rather than waiting out the readiness timeout. These messages use the information stream; the success pipeline still returns one structured result.

## Reruns and options

Run the same command again to reuse saved settings, database, Worker identity, and healthy managed processes. Stop or rebuild/restart the managed applications with:

```powershell
.\Setup-TestEnvironment.ps1 -Action Stop
.\Setup-TestEnvironment.ps1 -Action Restart
```

Stop preserves the database and configuration. A later default Start starts the saved environment again. Processes are matched using executable, actual DLL argument, creation time, and setup configuration marker; unrelated applications are not deliberately stopped.

### Run the inventory job

The Worker queue and the reviewed inventory package are off by default, so no job can run. Opt in with:

```powershell
.\Setup-TestEnvironment.ps1 -EnableInventory
```

This registers the reviewed Local Host Inventory package, enables Worker queue processing, and binds portal requests to this Worker. Open the portal's **Jobs** page, choose **Request inventory**, and confirm on the next page. The job details page opens, and the typed report appears under **Reports** within a few seconds. The job reads only this computer, as your own account.

This covers the local package only. Collecting from other servers needs a domain, a managed service account and an endpoint on each server; see [inventory endpoint](../deployment/jea/README.md). The server list and its CSV import do work in the test environment, and a collection request is refused because the remote package is not registered.

The choice is saved for later runs. Turn it off with `-EnableInventory:$false`; completed jobs and reports are kept.

### Other options

Explicit parameters replace saved answers:

```powershell
.\Setup-TestEnvironment.ps1 -SqlServer 'localhost\TESTSQL' -DatabaseName 'WindowsScriptRunner_Test' -AdministratorGroup 'BUILTIN\Administrators' -WebPort 7443
.\Setup-TestEnvironment.ps1 -ReadinessTimeoutSeconds 120
.\Setup-TestEnvironment.ps1 -WhatIf
Get-Help .\Setup-TestEnvironment.ps1 -Full
```

`-SqlServer` accepts only a local host, optionally followed by an instance or port. `-WhatIf` performs discovery and reports the proposed operation without creating the database, configuration, or applications. `-Confirm` uses PowerShell's confirmation support. Existing compatible databases not already managed by setup require typing the exact database name to adopt them; `-AdoptExistingDatabase` supplies explicit adoption authorization for scripted use.

Setup checks migration continuity, expected application objects, and essential columns before modifying an existing database. Unknown histories and incompatible schemas are rejected. It never drops, resets, or seeds a database to make setup succeed. Reviewed migrations can still change application state: the trusted DryRun evidence migration cancels legacy Execute jobs without persisted evidence and removes their leases. Review the printed pending migration list before adopting an older database.

## Configuration, logs, and recovery

Machine state is stored outside Git under:

```text
%LOCALAPPDATA%\WindowsScriptRunner\TestEnvironment\
  state.json
  runtime.json                          (only while startup/recovery is pending)
  appsettings.TestEnvironment.<hash>.json
  DatabaseOwnership\
  Logs\
  Work\                                 (only with -EnableInventory)
```

The state directory grants access to the current user and SYSTEM. Configuration is stored in separate generations; state is written atomically and selects the successful generation. Failed startup preserves previously selected settings, attempts to stop the new processes, and reports cleanup failures. Pending process records support recovery after an interrupted run. Database ownership is checked against database identity as well as its name. Databases and earlier successful configuration generations remain available; setup has no uninstall or data-reset operation.

Both hosts load the selected external JSON through the setup-provided `WindowsScriptRunnerConfig` environment value. Missing or invalid selected files fail startup. Host configuration precedence is ordinary settings, selected external JSON, environment variables, then command-line options; file changes require restart. Setup supplies both children's settings and removes inherited application-specific overrides, so no separate terminal configuration is needed. SQL uses Windows integrated authentication; this local-only test connection does not request SQL transport encryption. Do not reuse these settings for remote or production hosting.

Web and Worker standard output/error logs are under `Logs`. If startup fails, inspect those files and the setup error, correct the prerequisite/configuration problem, and rerun the same script. A readiness timeout is not success. Invalid SQL settings, unresolved groups, or an occupied port stop setup; choose an available port or correct the supplied value. A rejected state-directory ACL or malformed state record must be investigated before trusting it; do not erase working database/configuration state to silence the check.

Setup leaves `Persistence:ApplyMigrationsOnStartup=false` and a stable nonempty Worker identity. Without `-EnableInventory`, reviewed package enablement/registration and `Worker:QueueProcessingEnabled` are also false. It does not configure IIS, Windows Services, firewall rules, Kerberos/SPNs, production certificates, or remote access. See [Windows authentication](windows-authentication.md), [authorization matrix](authorization-matrix.md), and [Worker queue](worker-queue.md) for application behavior.

## Validate the solution

For manual validation, ensure `dotnet --version` resolves the repository SDK. If it is installed only under your profile, select it in this validation session:

```powershell
$env:DOTNET_ROOT = Join-Path $env:USERPROFILE '.dotnet'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
```

Then run the complete repository sequence:

```powershell
dotnet tool restore
dotnet restore
dotnet build --configuration Release
dotnet test --configuration Release
dotnet format --verify-no-changes
dotnet tool run dotnet-ef migrations has-pending-model-changes --project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --startup-project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --configuration Release --no-build
```

The tests create disposable databases on the default `localhost` instance and delete them afterwards. To use another instance, for example LocalDB as CI does, set this first:

```powershell
$env:WINDOWSSCRIPTRUNNER_TEST_SQLSERVER = 'Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Encrypt=false'
```

### Test the PowerShell scripts

These tests need Pester 5. Windows includes only Pester 3.4, which cannot run them. PowerShell 7 and Windows PowerShell keep separate module folders, so install Pester 5 once in each:

```powershell
Install-Module Pester -MinimumVersion 5.0 -MaximumVersion 5.99 -Scope CurrentUser -SkipPublisherCheck
```

Run the setup tests in PowerShell 7:

```powershell
Import-Module Pester -MinimumVersion 5.0 -MaximumVersion 5.99
Invoke-Pester .\tests\Setup-TestEnvironment.Tests.ps1
```

Run the deployment tests in 64-bit Windows PowerShell 5.1, because the IIS tooling requires it:

```powershell
Import-Module Pester -MinimumVersion 5.0 -MaximumVersion 5.99
Invoke-Pester .\deployment\tests
```

Deployment tests that change folder ownership or install the Worker service are skipped unless the session is elevated or runs on a disposable CI machine.

The current setup verification and checks not yet completed are recorded in [test setup validation](test-environment-validation.md). Historical evidence remains in [validation report](validation-report.md) and [local refactor validation](local-refactor-validation.md). Passing unit/build checks does not establish a working local setup or production readiness.
