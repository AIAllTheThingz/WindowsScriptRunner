# Worker queue

The Worker provides durable lease coordination and one production handler for each enabled package: `windows.local-host-inventory` `1.0.0` and `windows.remote-server-inventory` `1.0.0`, both DryRun only. Valid output is persisted only as a typed result. Both packages are disabled by default; with both disabled, the supported route set is empty, candidate discovery is skipped, and no queued job is leased.

## Startup and liveness

The configured `NodeId` is the durable `WorkerNodeId`. Production requires a non-empty GUID and never generates or persists an arbitrary identity file. `AllowEphemeralNodeId` defaults to false and exists only for explicit development use. Startup creates or loads the node, requires the configured name to match, rejects a disabled row, atomically synchronizes capabilities, records a heartbeat, and commits once.

Normal heartbeat uses a fresh scope, records SQL Server UTC, and creates no audit event. A persistence failure marks heartbeat unhealthy immediately, stopping new acquisitions. Failures retry with persistence backoff bounded by `PersistenceFailureBackoffMaximumSeconds` for as long as SQL Server is unavailable. The Worker process stays up and claims nothing until a heartbeat is stored again, so it resumes without operator action. Once no heartbeat has been stored for `WorkerStaleAfterSeconds`, each further failure is logged as an error instead of a warning; alert on that. Failures other than SQL Server unavailability still stop the service.

## Handler registry and polling

`JobWorkHandlerRegistry` is immutable after startup. It rejects invalid or duplicate `(JobWorkKind, ScriptVersionId)` routes. Candidate discovery receives exactly that registry's supported route set. No route means no query and no claim.

For each non-overlapping poll, `JobQueueWorker`:

1. removes and observes completed dispatches;
2. stops when cancellation is requested or queue processing is disabled;
3. pauses acquisition while registration or heartbeat is unhealthy;
4. calculates available local concurrency slots;
5. requests at most the smaller of available slots and `ClaimCandidateBatchSize`;
6. attempts candidates one at a time through fresh scopes;
7. treats optimistic-concurrency or ownership changes as expected claim conflicts;
8. starts a tracked handler and renewal loop only after a committed lease;
9. resets empty-queue backoff after work is found; and
10. uses a separate persistence-failure backoff for SQL unavailability.

Eligible work is:

- `DryRunQueued` mapped to `JobWorkKind.DryRun`;
- `ExecutionQueued` mapped to `JobWorkKind.Execute`;
- without an active lease; and
- with a `ScriptVersionId` in the exact handler-supported route set.

The production registry contains the DryRun route of each enabled package and nothing else. A Local Host Inventory job is returned only to the Worker named in its `worker:<guid>` target. A server collection job may be taken by any Worker that has the remote package enabled. Unsupported versions are excluded by SQL rather than claimed and released repeatedly. Ordering is FIFO-like and deterministic: `UpdatedUtc`, `CreatedUtc`, then `JobId`. No priority or scheduling model is added.

## Backoff and concurrency

Empty queue and persistence failure each keep independent exponential state. Both start at `QueuePollingIntervalMilliseconds`, double to their configured maximum, and add bounded ±10% jitter without exceeding the maximum. Successful database access resets persistence backoff; a successful claim resets empty backoff. Randomness and delays are injectable for deterministic tests.

`MaxConcurrentJobs` is local to one Worker process and is bounded from 1 through 32. A candidate query and claim count never exceed available slots. Every dispatch task is tracked; completion, failure, and cancellation are observed, and a completed dispatch releases its local slot. For server collection it is the number of servers collected at once. No global static semaphore, fire-and-forget `Task.Run`, or overlapping uncontrolled poll loop is used.

## Dispatch, renewal, and return invariant

The handler receives `ClaimedJobWork`: job ID, work kind, pinned script-version ID, lease ID, worker ID, fencing token, and expiration only. It receives no script path, hash, parameters, credentials, or content. Renewal uses the same fenced credentials, SQL Server UTC, and a fresh scope. After a persistence backoff it retries immediately rather than waiting another scheduled renewal interval. A lost/missing/recovered lease cancels the handler. SQL failure retries only while renewal can still be assured before the current expiration; otherwise the handler is cancelled.

A successful handler must have removed its lease through an explicit lifecycle completion or safe release. If it returns with the lease still current, the Worker logs an invariant violation and attempts release only if work remains unstarted. Active work is left for expiration recovery.

Each production handler independently revalidates the current fenced lease, loads the pinned job and script aggregate only after ownership is established, and uses fresh scopes for every lifecycle mutation. Controlled failure outcomes remove the lease. Caller cancellation terminalizes only while the same lease is current; lease loss leaves recovery authoritative.

For a code-zero Local Host Inventory execution, Automation first sends the complete bounded result to the strict Reporting parser. Malformed, truncated, stderr-producing, wrong-schema, or otherwise untrusted success output becomes a controlled failed DryRun and creates no report. A valid typed result goes to the package-specific Application completion command. That command atomically inserts the deterministic typed report, moves the ReadOnly job to `Completed`, deletes the lease, and writes the bounded audit event. An uncertain or concurrent commit is retried through fresh scopes; an already committed exact report is idempotent success, while any content or provenance mismatch remains a conflict. Worker itself never parses inventory JSON or owns report persistence rules.

The remote handler works the same way with its own parser. Before PowerShell starts, it also checks the server name against `AllowedDomainSuffixes` and that the server is still enabled; otherwise the job ends as `Blocked`. Its result, or its failure reason, is saved in the transaction that ends the job. See [architecture](architecture.md#remote-server-collection).

## Shutdown

Host cancellation stops polling and acquisition first, signals all tracked handlers, and continues their existing renewal loops during the drain window. The Worker waits up to `DrainTimeoutSeconds`. Completed/cancelled unstarted work is safely released. Active work that may have side effects is never force-released; after timeout its renewal stops and the lease expires for recovery. Final logs distinguish a normal drain from an unexpected background-service failure.

## Configuration

| Option | Default | Rule |
|---|---:|---|
| `NodeId` | empty | Non-empty in production |
| `Name` | empty | Required, at most 200 characters |
| `HeartbeatIntervalSeconds` | 30 | Positive |
| `WorkerStaleAfterSeconds` | 90 | Greater than two heartbeat intervals |
| `QueuePollingIntervalMilliseconds` | 1000 | 50–60000 |
| `EmptyQueueBackoffMaximumSeconds` | 30 | Positive, bounded |
| `PersistenceFailureBackoffMaximumSeconds` | 30 | At least heartbeat interval |
| `LeaseDurationSeconds` | 120 | Positive, bounded |
| `LeaseRenewalIntervalSeconds` | 30 | Less than half lease duration |
| `LeaseRecoveryIntervalSeconds` | 30 | Positive |
| `DrainTimeoutSeconds` | 60 | Positive |
| `MaxConcurrentJobs` | 1 | 1–32 |
| `ClaimCandidateBatchSize` | 10 | 1–100 |
| `QueueProcessingEnabled` | true | Disable to stop queue acquisition |
| `AllowEphemeralNodeId` | false | Development-only explicit opt-in |
| `Capabilities` | empty | Unique case-insensitive names |

Automation composition adds these options outside the Worker section. Both packages are disabled by default:

| Option | Default | Rule |
|---|---:|---|
| `Automation:LocalHostInventory:Enabled` | false | Registers only the local handler and the PowerShell boundary |
| `Automation:LocalHostInventory:RegisterOnStartup` | false | Requires `Enabled=true`; creates the exact package if absent and otherwise verifies an exact match |
| `Automation:RemoteServerInventory:Enabled` | false | Registers only the remote handler and the PowerShell boundary; requires `AllowedDomainSuffixes` |
| `Automation:RemoteServerInventory:RegisterOnStartup` | false | Same rule as for the local package |
| `Automation:RemoteServerInventory:AllowedDomainSuffixes` | empty | List of full DNS domains, for example `contoso.com`; the Worker does not start when it is empty and the package is enabled |
| `Automation:RemoteServerInventory:NightlyRunTime` | empty | Local start time of the nightly run for all enabled servers, for example `02:00`; empty means no nightly run. No effect while the package is disabled |
| `TimeZone` | `Central Standard Time` | Windows time zone ID for `NightlyRunTime`; the Worker does not start when Windows does not know it |
| `Automation:RemoteServerInventory:RetentionDays` | 0 | 0–3650; how long finished server collections and their jobs are kept, and 0 keeps them all. No effect while the package is disabled |
| `Automation:RemoteServerInventory:UpdateBaselinesFromMicrosoft` | false | Sets the patch baselines once a day from Microsoft's update feed; needs outgoing HTTPS to `api.msrc.microsoft.com`. No effect while the package is disabled |
| `Automation:RemoteServerInventory:WatchService` | false | Checks the service of the [service watch](../deployment/jea/README.md#watch-the-dummy-service) rule about once a minute; it only reads and uses no queue slot. No effect while the package is disabled |

When enabled, `PowerShellExecution:AllowedScriptRoot` must be the absolute directory that contains the `windows.local-host-inventory\1.0.0` or `windows.remote-server-inventory\1.0.0` folder of each enabled package, and `windows.service-watch\1.0.0` when `WatchService` is on; `WorkingRoot` must be a separate absolute non-overlapping directory. The configured PowerShell minimum version cannot be lower than the package-pinned `7.4.0`, and the configured maximum timeout cannot be lower than 60 seconds. The [artifact installer](../deployment/powershell/README.md) places the files under `<InstallRoot>\automation`, so that folder is the allowed root on a deployed Worker. Build and publish output holds the same `automation` folder for development use. No configuration key can change package identity, version, relative path, SHA-256, phases, or parameter allowlist.

## Observability

Safe structured logs contain worker/job/lease IDs, work kind, fencing token, expiration, counts, outcomes, recovery disposition, and bounded persistence categories. `System.Diagnostics.Metrics` publishes:

- `worker.queue.polls`, `worker.queue.claims`, `worker.queue.claim_conflicts`, `worker.queue.empty_polls`;
- `worker.queue.dispatch_started`, `worker.queue.dispatch_completed`, `worker.queue.dispatch_failed`;
- `worker.lease.renewed`, `worker.lease.lost`, `worker.lease.recovered`;
- `worker.heartbeat.success`, `worker.heartbeat.failure`; and
- gauges `worker.active_dispatches` and `worker.available_slots`.

Testable runtime state exposes Registered, heartbeat health, queue health, last successful poll, and active dispatch count. No Worker HTTP endpoint or telemetry exporter is added. An installed service writes its warnings and errors to the [Windows Application log](../deployment/windows-service/README.md#event-log).
