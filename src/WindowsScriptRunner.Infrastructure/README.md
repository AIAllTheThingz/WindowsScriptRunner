# Infrastructure

Infrastructure implements the Application persistence contracts with EF Core and SQL Server.

- `Persistence/Entities` contains internal database row types.
- `Persistence/Configurations` contains explicit schema, column, key, index, relationship, constraint, and rowversion mappings.
- `Persistence/Mapping` translates between domain aggregates and tracked row graphs.
- `Persistence/Repositories` implements domain-specific repositories without committing.
- `SqlAuditWriter` stages append-only audit events.
- `SqlUnitOfWork` owns the single atomic `SaveChangesAsync` boundary.
- `Persistence/Migrations` contains the reviewed SQL Server migration history.
- `Persistence/Health` provides SQL readiness checks.
- `Persistence/Queue` provides bounded queue/expired-lease projections, the SQL fencing-sequence source, and the SQL Server UTC worker-coordination clock.

Call `services.AddInfrastructure(configuration)` from a composition root. Configure `ConnectionStrings:WindowsScriptRunner`. `Persistence:ApplyMigrationsOnStartup` defaults to `false`; prefer applying reviewed migration artifacts before production startup.

The eight migrations provide initial persistence, `JobLeases` with `JobLeaseFencingSequence`, the immutable `JobReports` envelope with its typed `LocalHostInventoryReports` detail, accepted DryRun evidence with the report-list index, `Servers`, `ServerCollections`, `PatchBaselines`, and `ServiceWatch`.

Queue projections load only bounded identifiers and routing metadata; full trusted aggregates are loaded inside Application handlers. Repositories and queue sources never commit. `SqlUnitOfWork` remains the single production `SaveChangesAsync` boundary.

`SqlJobReportRepository` supports only add and bounded typed Local Host Inventory lookup/list operations; no update method exists. `SqlJobRepository` also supplies the bounded `AwaitingApproval` list used by the protected portal. The report schema stores no raw stdout, stderr, or JSON payload and independently enforces metadata, provenance, typed bounds, deterministic uniqueness, and supported architecture. No identity, session, or fingerprint record is persisted.

`SqlManagedServerRepository`, `SqlServerCollectionRepository`, `SqlPatchBaselineRepository`, and `SqlServiceWatchRepository` store the server list, collection results, patch baselines, and the service watch rule. `SqlServerCollectionRepository` also deletes old collections in batches and keeps the latest answer of each server. `SqlPortalOverviewReader` serves the dashboard, job list, Workers, server list, and collection pages with bounded, untracked queries, and reads every enabled server with its last answer in one query for the patch report.

See [SQL Server persistence](../../docs/sql-server-persistence.md), [database schema](../../docs/database-schema.md), and [database migrations](../../docs/database-migrations.md).
