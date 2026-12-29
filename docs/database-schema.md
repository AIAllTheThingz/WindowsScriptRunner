# Database schema

The current schema includes the initial aggregate model, durable worker leases, the typed Local Host Inventory report, accepted DryRun evidence, the server list, server collection results, patch baselines, and the service watch rule. It is created by eight migrations; see [database migrations](database-migrations.md).

No table stores a Web identity, session, role, or approval fingerprint. Authenticated SID mapping and approval fingerprints are calculated from the Windows token and trusted persisted state, including the DryRun evidence columns of `wsr.Jobs`.

The initial migration creates the `wsr` schema and uses `wsr.__EFMigrationsHistory` for migration history.

## Aggregate tables

- `ScriptDefinitions` with owned `ScriptVersions`, `ScriptVersionPhases`, `ScriptVersionReportFormats`, `ScriptParameterDefinitions`, and `ScriptParameterAllowedValues`
- `Jobs` with owned `JobTargets`, `JobParameters`, `JobExecutions`, and `JobApprovals`
- `WorkerNodes` with owned `WorkerCapabilities`
- `CredentialReferences`
- `Servers`, the managed server list, unique by lower-case full DNS name
- `ServerCollections`, one row for each server in a collection run, keyed by its job; check constraints allow a complete result, a failure reason, or neither
- `PatchBaselines`, the lowest acceptable update revision for each Windows build
- `ServiceWatch`, the one service watch rule and what its last checks found
- append-only `AuditEvents` with `AuditEventProperties`

Foreign keys preserve aggregate ownership and use explicit delete behavior. Script-to-version, version-to-child, job-to-child, worker-to-capability, and audit-to-property relationships cascade only within their aggregate. Jobs use a composite `(ScriptDefinitionId, ScriptVersionId)` foreign key to ensure the pinned version belongs to the pinned script. Job-to-script, job-to-version, and execution-to-worker relationships use `NO ACTION`, so historical jobs cannot disappear through cross-aggregate deletion.

Unique indexes enforce semantic version uniqueness per script, child-name uniqueness, normalized worker-name uniqueness, credential provider/reference uniqueness, and audit event identity. A filtered unique index permits at most one active execution for each job.

Operational indexes cover job status/update time, job creation time, requester/creation time, pinned script IDs, approval decision time, worker enabled/heartbeat state, and audit queries by time, entity, actor, and event type. Indexes are limited to implemented repository and audit access patterns; speculative indexes are not added.

Mutable aggregate roots use SQL Server `rowversion` columns. Check constraints enforce defined enum ranges, bounded temporal ordering, policy consistency, execution completion consistency, and other invariants that can be represented declaratively. Triggers enforce cross-table publication rules: a published Execute-capable script version must also support DryRun, and parameter allowed values are restricted to Enum definitions.

Database constraints are defense in depth. Domain rules remain authoritative for valid lifecycle operations.

## Phase 4 lease schema

`wsr.JobLeases` is a one-to-one owned child of `wsr.Jobs`; `JobId` is its primary key. `LeaseId` is independently unique. The row stores `WorkerNodeId`, `WorkKind`, `FencingToken`, `AcquiredUtc`, `LastRenewedUtc`, `ExpiresUtc`, and a SQL `rowversion`.

The Job foreign key cascades so aggregate deletion cannot orphan a lease. The Worker foreign key uses `NO ACTION`, preventing deletion of a worker that owns leases. Checks require non-empty IDs, `DryRun` or `Execute`, a positive fencing token, `LastRenewedUtc >= AcquiredUtc`, and `ExpiresUtc > LastRenewedUtc`. Indexes cover `ExpiresUtc`, `(WorkerNodeId, ExpiresUtc)`, `(WorkKind, ExpiresUtc)`, and unique `LeaseId`.

`wsr.JobLeaseFencingSequence` starts at 1 and increments globally. Gaps are expected because sequence allocation is not rolled back; monotonic uniqueness, not density, is the safety property. Candidate discovery uses the existing Jobs status/update index plus lease absence and returns a bounded projection ordered by `UpdatedUtc`, `CreatedUtc`, then `JobId`.

## Phase 7 report schema

`wsr.JobReports` is the immutable report envelope. It stores deterministic `Id`, `JobId`, pinned `ScriptDefinitionId` and `ScriptVersionId`, exact package/version/report/schema/format values, `WorkerNodeId`, immutable `LeaseId` and fencing token provenance, PowerShell execution ID, SQL-created UTC, collected UTC, and a lowercase SHA-256 digest. It has restrictive `NO ACTION` foreign keys to Job, ScriptDefinition, the composite pinned ScriptVersion, and WorkerNode. The lease provenance intentionally has no foreign key because successful atomic completion deletes the live lease row.

`wsr.LocalHostInventoryReports` is the required one-to-one typed detail keyed by `ReportId`. It contains only `ComputerName`, `OsDescription`, `OsVersion`, `OsArchitecture`, and `PowerShellVersion`. Deleting an envelope cascades to its detail; cross-aggregate deletion remains restrictive. No table or column stores stdout, stderr, an unrestricted JSON document, or a generic payload.

Database checks independently require non-empty identifiers, positive fencing tokens, the exact `windows.local-host-inventory` `1.0.0` / `LocalHostInventory` / schema `1.0` / `Json` tuple, bounded timestamps, lowercase 64-character digests, bounded computer-name grammar, supported architectures, and bounded numeric-dot version representations.

The primary key is deterministic. Unique indexes on `(JobId, PackageId, SchemaVersion)`, `LeaseId`, and `PowerShellExecutionId` independently constrain duplicate attempts. Application permits an exact replay only after full provenance and content comparison; SQL uniqueness alone never authorizes a replay.

## Phase 8 evidence columns

`wsr.Jobs` holds the accepted DryRun evidence that approval fingerprints use: its source, the lease, Worker, and fencing provenance, and the execution window. The check constraint `CK_Jobs_AcceptedDryRunEvidence` rejects incomplete, inconsistent, or non-DryRun evidence.

## Server tables

`wsr.Servers` stores the full DNS name (at most 253 characters, unique through `UX_Servers_Name`), environment, owner, enabled flag, created and updated times, and a `rowversion`. `LastCollectionJobId` is empty or points to the server's newest collection job. Because a request changes this column, two requests at the same moment cannot both collect from one server.

`wsr.ServerCollections` has one row for each collection job, keyed by `JobId`, with `RunId`, `ServerId`, and either nothing yet, a failure reason, or the complete typed inventory: collection time, Windows name and edition, build, revision, last update date, last start, and pending restart. `CK_ServerCollections_RunId`, `CK_ServerCollections_Failure`, and `CK_ServerCollections_Inventory` enforce this. Indexes cover `RunId` and `ServerId`. The foreign keys use `NO ACTION`. The rejected answer of a server is never stored.

When a retention period is configured, the Worker deletes old rows of `wsr.ServerCollections` together with their jobs; the targets, executions and lease of each job follow by cascade. It keeps every row that is open, that `LastCollectionJobId` points to, or that holds the newest successful answer of its server. Audit events have no foreign key to jobs and stay. The existing index on job status and update time finds the old rows, so no index was added.

`wsr.PatchBaselines` has one row for each Windows build, keyed by `Build`, with the lowest acceptable `Revision`, the `ReleaseDate` of that update, the updated time, and a `rowversion`. `CK_PatchBaselines_Numbers` requires a positive build and a revision of 0 or more. The patch report is calculated when it is opened and is not stored.

`wsr.ServiceWatch` holds at most one row, because `CK_ServiceWatch_OnlyRow` allows only the key `1`. It has the two servers, which must differ, who saved the rule and when, and a `rowversion`. Six more columns hold what the checks found: the last check and its result, the last certain answer, the creation time of the last process, and the last new start with its decision. `CK_ServiceWatch_LastCheck` and `CK_ServiceWatch_LastStart` allow only the known results and complete groups of values. All times are SQL Server UTC except `LastProcessCreatedUtc`, which comes from the watched server and is only compared for equality. The foreign keys to `wsr.Servers` use `NO ACTION`. The service name is not stored.
