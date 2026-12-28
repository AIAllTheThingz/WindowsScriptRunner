# SQL Server deployment

## Status

The EF Core SQL Server model and reviewed migrations are implemented through the service watch. `Invoke-ReviewedMigration.ps1` provides an explicit, Windows-integrated rollout path. It creates a `COPY_ONLY` backup before applying a reviewed idempotent script and supports `-WhatIf`. On 2026-12-23 the first six migrations were applied to a SQL Server 2022 test server. That run found that `sqlcmd` turns `QUOTED_IDENTIFIER` off, which filtered indexes do not allow; the script now turns it on. The seventh migration was applied there on 2026-12-24; the eighth, `AddServiceWatch`, has not been applied there. No production database has been changed.

`Invoke-ReviewedMigration.ps1` requires `ExpectedMachineGuid` and intentionally supports only a local SQL Server host or instance and a local absolute backup path. It verifies the copy-only backup before applying the migration. The SQL Server service account must have write access to the local backup directory before the migration is attempted.

Migration source is owned by:

`src/WindowsScriptRunner.Infrastructure/Persistence/Migrations`

The current history includes:

1. `InitialSqlServerPersistence`
2. `AddWorkerQueueLeases`
3. `AddDurableLocalHostInventoryReports`
4. `AddTrustedDryRunApprovalEvidence`
5. `AddServers`
6. `AddServerCollections`
7. `AddPatchBaselines`
8. `AddServiceWatch`

Production startup migration is disabled by default. The repository supports design-time migration commands and tests clean apply, upgrade, rollback, reapply, and pending-model detection. The rollout script still requires an operator-generated reviewed [idempotent script](../../docs/database-migrations.md), an approved backup path, Windows-integrated `sqlcmd`, a maintenance window, and an operator sign-off record.

The rollout script reports `Applied`, `WhatIf`, or `Declined` status and does not implement rollback automatically. Restoring the pre-migration backup and revalidating application readiness remains the supported rollback boundary. Phase 9 must still rehearse forward migration, restore, retention, and verification against a representative topology.

See [database migrations](../../docs/database-migrations.md), [database schema](../../docs/database-schema.md), and [SQL Server persistence](../../docs/sql-server-persistence.md).
