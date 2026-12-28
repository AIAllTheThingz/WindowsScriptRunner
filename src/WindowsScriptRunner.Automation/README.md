# Automation

Automation is the narrow reviewed bridge from Worker composition to PowerShell execution.

It owns exactly two production packages. The first reads the Worker's own host:

- ID `windows.local-host-inventory`
- version `1.0.0`
- ReadOnly risk
- local Worker execution
- DryRun only
- JSON report format
- no parameters, credentials, remoting, network calls, or side effects

`windows.remote-server-inventory` `1.0.0` reads one server from the server list. It has the same risk, phase and format. It gets one allowlisted argument, the server name, and connects with Kerberos as the Worker's service account. The Worker's own `Automation:RemoteServerInventory:AllowedDomainSuffixes` decides which servers it may contact. See [inventory endpoint](../../deployment/jea/README.md).

`windows.service-watch` `1.0.0` is a reviewed script but not a package: `WatchedServiceReader` runs it without a job, for the [service watch](../../deployment/jea/README.md#watch-the-dummy-service). It gets the same single argument, checks the same domain list, and returns only a typed state.

Each package compile-pins its identity, stable definition/version IDs, relative artifact path, SHA-256, argument allowlist, minimum PowerShell version, and timeout. Configuration may only enable a package, opt into idempotent registration, select trusted and working roots, limit the domains, set the time of the nightly server collection and how long its results are kept, and turn on the update feed and the service watch.

Both handlers share `InventoryJobWorkHandler`, which validates current fenced ownership and the pinned script, starts DryRun, invokes only the PowerShell boundary, and maps controlled failures. The remote handler also turns the script's exit code into a reason that the portal shows. A code-zero result must pass the strict Reporting parser. Parse failure completes as a controlled failure with no report; a valid typed value goes to the atomic Application completion handler of that package. Raw stdout and stderr remain in memory only until parsing finishes.

Automation is not a plugin system and exposes no arbitrary script, path, command, parameter, report type, schema, or output-persistence surface.

See [ADR 0007](../../docs/decisions/0007-first-production-automation-package.md), [ADR 0010](../../docs/decisions/0010-remote-server-inventory-and-patch-reports.md), [Worker queue](../../docs/worker-queue.md), and [Reporting](../WindowsScriptRunner.Reporting/README.md).
