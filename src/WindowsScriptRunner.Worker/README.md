# Worker

The Worker coordinates durable fenced queue leases and can register the two reviewed production `IJobWorkHandler` implementations through Automation. Package enablement and bootstrap registration are disabled by default.

Startup requires `ConnectionStrings:WindowsScriptRunner` and a stable `Worker:NodeId` unless the development-only `Worker:AllowEphemeralNodeId` switch is explicitly enabled. The complete option reference is in [Worker queue](../../docs/worker-queue.md#configuration).

Hosted services:

- `WorkerRegistrationHostedService` registers identity, capabilities, and initial heartbeat atomically.
- `WorkerHeartbeatService` persists liveness, pauses claims while SQL Server is unavailable, and logs errors past the configured stale window.
- `JobQueueWorker` polls only handler-supported work, owns backoff/concurrency/renewal/drain behavior, and tracks every dispatch.
- `ExpiredLeaseRecoveryService` revalidates and resolves expired leases in bounded batches.
- `ServerCollectionScheduleService` starts the nightly server collection and deletes old ones. Both are off by default.
- `PatchBaselineFeedService` sets the patch baselines from Microsoft's update feed once a day. It is off by default.
- `ServiceWatchService` checks the dummy service of the service watch rule about once a minute. It is off by default.

Apply the reviewed database migrations before startup. `Persistence:ApplyMigrationsOnStartup` remains false by default. Production handlers must resolve leases explicitly and must not receive raw parameter or credential material through queue descriptors.

To enable the reviewed `windows.local-host-inventory` `1.0.0` package, set `Automation:LocalHostInventory:Enabled=true`, optionally set `RegisterOnStartup=true`, and configure absolute, non-overlapping `PowerShellExecution:AllowedScriptRoot` and `WorkingRoot` directories. The allowed root contains the deterministically copied `windows.local-host-inventory\1.0.0\Collect-LocalHostInventory.ps1`. The SQL candidate query advertises only its pinned DryRun/script-version route; unknown versions are never claimed.

To enable `windows.remote-server-inventory`, follow [inventory endpoint](../../deployment/jea/README.md). `Worker:MaxConcurrentJobs` sets how many servers are collected at once. `Automation:RemoteServerInventory:NightlyRunTime` and `RetentionDays` turn on the nightly run and the deletion of old results; `TimeZone` is the time zone of the start time. `UpdateBaselinesFromMicrosoft` turns on the daily reading of Microsoft's update feed, and `WatchService` the [service watch](../../deployment/jea/README.md#watch-the-dummy-service). Give every Worker the same values.

The Automation handler—not Worker—passes code-zero output to Reporting. Valid typed inventory goes to the atomic Application completion handler of its package; malformed or untrusted success output becomes a controlled failure with no stored result. Worker contains no inventory JSON parser and no report persistence policy.

Worker has no HTTP endpoint. It can run as a Windows Service through the
`Microsoft.Extensions.Hosting.WindowsServices` lifetime; installation, upgrade, rollback, and
verification remain explicit deployment-script operations. See the [Windows Service deployment
status](../../deployment/windows-service/README.md).

See [Worker queue](../../docs/worker-queue.md), [Worker leases](../../docs/worker-leases.md), and [Windows Service deployment status](../../deployment/windows-service/README.md).
