# SQL Server persistence

`WindowsScriptRunner.Infrastructure` implements the Application persistence contracts with EF Core and SQL Server. The schema currently includes domain aggregates, audit records, durable worker leases, immutable typed job reports, the server list, server collection results, patch baselines, and the service watch rule.

## Configuration

Web and Worker read the database connection from `ConnectionStrings:WindowsScriptRunner`.

```json
{
  "Persistence": {
    "CommandTimeoutSeconds": 30,
    "RetryCount": 3,
    "RetryDelaySeconds": 5,
    "ApplyMigrationsOnStartup": false,
    "EnableDetailedErrors": false
  }
}
```

The connection string is intentionally absent from committed application settings. Supply it through a protected environment-specific configuration source such as environment variables, .NET user secrets, or the JSON file named by `WindowsScriptRunnerConfig`. Windows integrated authentication and externally supplied SQL authentication are supported by the SQL Server provider. Detailed errors default to false, and sensitive-data logging is disabled.

Local-development-only SQL Server example:

```text
Server=localhost;Database=WindowsScriptRunner_Dev;Integrated Security=true;Encrypt=false
```

Production-oriented encrypted example:

```text
Server=sql.example.internal;Database=WindowsScriptRunner;Encrypt=true;TrustServerCertificate=false;Integrated Security=true
```

Set either value without committing it:

```powershell
$env:ConnectionStrings__WindowsScriptRunner = '<connection string supplied externally>'
```

## Runtime behavior

One scoped `WindowsScriptRunnerDbContext` is shared by the repositories, `SqlAuditWriter`, and `SqlUnitOfWork`. Repositories load tracked aggregates with cancellation support and stage graph changes without saving. When an operation uses unchanged aggregate roots as validation dependencies, the unit of work rowversion-revalidates them (or, for worker nodes, rechecks the enabled state, because heartbeats change the rowversion) and commits aggregate and audit changes together with one `SaveChangesAsync` call inside a serializable transaction. Other commits retain the normal `SaveChangesAsync` transaction. Validation dependencies are protected without unchanged writes or rowversion churn.

The reviewed local-host inventory completion stages the typed report, job lifecycle change, lease deletion, and audit event in the same unit of work. Report persistence has no update path. Query reconstruction requires one consistent typed detail row and fails closed on missing, duplicate, or mismatched data. Raw PowerShell stdout and stderr are never stored.

A server collection request stages one job and one collection row for each server and commits them together. Each job later stores its typed result or failure reason with its lifecycle change, lease deletion, and audit event. `SqlPortalOverviewReader` serves the portal lists with bounded, untracked queries. For the patch report it reads every enabled server with its last successful answer in one query.

`SqlServerCollectionRepository.DeleteFinishedBeforeAsync` reads one bounded batch of old collections with their jobs in one query and stages the deletion. The rowversion of each job makes the slower of two Workers fail without changing anything. The Worker's SQL account needs the right to delete rows, which the `db_datawriter` role includes.

Mutable root rows have SQL Server rowversion tokens. Stale updates and changed validation dependencies become bounded concurrency exceptions. The serializable commit transaction runs inside the configured SQL Server execution strategy. Transient provider failures, including nested retry-exhaustion shapes, are translated without exposing connection strings, SQL text, parameter values, or raw provider messages.

Large aggregate loads use split queries to avoid cartesian result growth. EF parameterizes values rather than concatenating caller input.

Credential-reference duplicate detection hashes the external identifier with SHA-256 inside Infrastructure and indexes the provider/hash pair. A hash match is compared with the actual stored identifier: an exact match is a duplicate, while a different identifier is rejected as a collision. The identifier is never written to logs.

## Health

- `/health` and `/health/live` are liveness endpoints and do not require SQL Server.
- `/health/ready` requires SQL connectivity and an up-to-date migration history.

Startup migration is registered behind `Persistence:ApplyMigrationsOnStartup`, which defaults to `false`.

## SQL Server tests

Tests use `WINDOWSSCRIPTRUNNER_TEST_SQLSERVER` when supplied. Otherwise they use the default SQL Server instance on `localhost`. Every test creates a unique disposable database, applies migrations, and deletes the database afterward. Windows CI sets the variable to SQL Server LocalDB. SQLite and EF InMemory are not used as SQL Server evidence.

Durable polling, fenced claiming, lease recovery, the reviewed PowerShell package, typed local-host inventory reporting, the server list, server collection, patch baselines, the service watch, and bounded Web-facing queries are implemented. Phase 8 does not persist a Web identity, browser session, role, or approval-fingerprint table; trusted Windows SID mapping and fingerprint calculation occur above this persistence layer. [Migration tooling](../deployment/sql/README.md) and the [recovery procedure](phase-9-deployment.md#native-dba-recovery-and-upgrade-procedure) exist; least-privilege database identities and a rehearsed restore remain Phase 9 work.
