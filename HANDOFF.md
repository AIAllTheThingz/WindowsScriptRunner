# Windows Script Runner handoff

**24 December 2026 · main at [70b19f9](https://github.com/AIAllTheThingz/WindowsScriptRunner/commit/70b19f9)**

**Direction:** grow this into a tool for the team and about 800 servers, with a server inventory, remote targets and patch-level reports. Work proceeds in six steps. The first three are complete: the test environment, hardened installers and the portal pages. Step 4 is remote inventory and patch reporting. Its four parts are merged: the server list, collection, the patch report, and the nightly schedule with data retention. Step 5 watches one dummy service in the test domain and starts it on a second server; its design is accepted and its first test is done. The part that only watches is built, off by default, and has not run in the test domain. Nothing can start the second service yet. Step 6 restarts services, restarts servers and installs updates from the portal, with a trial run and an approval; its design is accepted in [ADR 0012](docs/decisions/0012-actions-that-change-servers.md) and nothing is built. The [roadmap](docs/roadmap.md#direction) tracks them.

**Next development action:** let the watching part of step 5, number 2 in [ADR 0011](docs/decisions/0011-watch-one-service-and-start-another.md#pull-requests), run in the test domain for at least one day, as [ADR 0011](docs/decisions/0011-watch-one-service-and-start-another.md#testing) describes. Each installation there needs its own approval. After that comes number 3, the start, and then the first test of [ADR 0012](docs/decisions/0012-actions-that-change-servers.md#testing), which needs its own approval too. The [first test](docs/validation-report.md#first-test-for-starting-a-service-on-a-second-server) supported the design on 26 December 2026. Separately, settle the last open point in [ADR 0010](docs/decisions/0010-remote-server-inventory-and-patch-reports.md), which forests trust the Worker's forest. The [pilot](docs/validation-report.md#pilot-with-10-listed-servers-in-a-test-domain) passed in the test domain on 26 December 2026: 8 servers were collected, and 2 more list entries failed as planned. Collection [passed in the test domain](docs/validation-report.md#server-collection-in-a-test-domain) on 24 December 2026 with real Kerberos, a managed service account and the endpoint.

**Production is still blocked at Phase 9B.** Development continues in parallel. The next production action is for the release owner to open a protected change record, identify the representative Windows Server/IIS and SQL Server environment, and secure named owners and a maintenance window. Production approval, the Phase 10 pilot and release are outstanding.

Use the [roadmap](docs/roadmap.md) for scope and sequencing and the [deployment runbook](docs/phase-9-deployment.md) for the acceptance record and exact procedures. Update the roadmap when scope or milestone status changes. This handoff records the state at the commit above, except the direction, the next action, the service watch and the open items for remote targets, which are from 28 December 2026, and step 6, which is from 29 December 2026.

## What ships together

The .NET 10 Razor Pages portal authenticates users through Windows Negotiate and authorizes by group SID. SQL Server stores jobs, leases, audit evidence and typed reports. A Windows Worker claims supported jobs and runs a reviewed script in a bounded PowerShell 7.4+ child process. Process isolation provides execution limits, with no OS sandbox.

Two packages are executable. Both are hash-pinned, ReadOnly, DryRun-only and off by default:

- **windows.local-host-inventory 1.0.0** reads the approved Worker's own host and has no parameters.
- **windows.remote-server-inventory 1.0.0** reads one listed server through a restricted endpoint. It signs in with Kerberos as the Worker's service account, and the Worker connects only to domains in its own configuration.

A third hash-pinned script, **windows.service-watch 1.0.0**, is not a package and has no jobs. It reads the state of one dummy service on one listed server, about once a minute, and is off by default.

Keep startup migrations, inventory enablement, startup registration, the nightly run, the patch baseline feed, the service watch and data retention disabled by default. The portal has a dashboard, job list, Workers page, server list with CSV import, collection requests and results, patch baselines and a patch report with a CSV download, a fixed local inventory request, and authorized typed report views. It accepts no commands or scripts and offers no raw-output downloads. Neither package supports Execute, so nothing reaches the approval queue yet.

## Completed work

The [merged pull requests](https://github.com/AIAllTheThingz/WindowsScriptRunner/pulls?q=is%3Apr+is%3Amerged) and [architecture decisions](docs/decisions/) preserve the implementation history.

| Phase and PRs | Delivered |
| --- | --- |
| 1–2 · scaffold and #1 | Solution layout, typed domain identifiers, immutable published versions, job state machine and application contracts. |
| 3 · #2 | SQL Server persistence, EF Core migrations, transactional audit and schema. |
| 4 · #3–4 | Worker queue, routing, lease claims, recovery, dispatch and terminal-state race fixes. |
| 5 · #5–6 | Isolated PowerShell execution, bounded output and UTF-8-safe truncation. |
| 6–7 · #8 and #7 | Reviewed inventory artifact, strict output parsing, durable typed results and report queries. |
| 8 · #9 | Windows identity mapping, SID authorization, trusted approval fingerprints, approval/rejection workflow and safe report UI. |
| 9A · #10 | Windows Service, IIS, SQL migration and reviewed artifact installation tooling. |
| Maintenance · #11–16 | Governance pilot and pinned baseline, redundant code and asset cleanup, SQL test configuration and Release suite fixes, roadmap reconciliation. |
| 9B implementation · #17 | Target-machine checks, native IIS and Hosting Bundle preflight, certificate/SNI and backup verification, authenticated submission pinned to one Worker. |
| Build and resilience · #18 | Updated .NET packages and SQL client, added Windows CI, removed root AGENTS.md and retained scoped deployment and PowerShell instructions. Worker retries heartbeat failures through SQL outages and pauses claims until heartbeat persistence succeeds. |
| Step 1 · #19 and #21 | One-command test environment, optional external JSON configuration for both hosts, live acceptance, opt-in inventory job, Pester in CI, and a fix for conflicts between Worker heartbeats and job requests. |
| Access fix · #20 | The Administration page now enforces the Administrator policy. |
| Step 2 · #22 | Installers lock down their folders, refuse folders that ordinary users can change, and the Worker installer is tested with a real service in CI. |
| Step 3 · #23 | Dashboard, paged job list and Workers page. The inventory request moved to `/Jobs/Request`. |
| Step 4 · #24–25 | Accepted design for remote inventory (ADR 0010), then the server list with CSV import and audit. |
| Server preparation · #26–27 | `Install-ServerPrerequisites.ps1` for six server roles, including SQL Server setup from a remote session. |
| Step 4 · #28 | Server collection: endpoint scripts, second package, strict parser, Collections pages, migration `AddServerCollections`, and a migration-script fix for `QUOTED_IDENTIFIER`. |
| Step 4 · #29 | Patch report: baselines with audit, report page with filters and CSV download, and migration `AddPatchBaselines`. |
| Step 4 · #30 | Nightly run of all enabled servers, once per night however many Workers there are, and deletion of old collections. No migration. |
| Worker event log · #31 | The Worker installer registers the event source, so an installed service can write to the Windows Application log. |

## Validation at this baseline

[Windows CI for 70b19f9](https://github.com/AIAllTheThingz/WindowsScriptRunner/actions/runs/51629132651) passed restore, format verification, Release build and **933 .NET tests with zero failures or skips** on Windows Server 2025 with SQL LocalDB: 522 unit, 134 security, 118 PowerShell, 77 SQL Server, 79 Worker and 3 integration. It also passed 29 setup and 98 deployment Pester tests. [CodeQL](https://github.com/AIAllTheThingz/WindowsScriptRunner/actions/runs/51629131411) passed. A nightly run has passed with real servers; data retention has not run with them yet. See the [validation report](docs/validation-report.md#rehearsal-of-the-current-version-in-a-test-domain).

On Windows Server 2022 test servers, the prerequisites script ran on eight servers and the first six migrations were applied to a SQL Server 2022 database. A Worker service under a managed service account then collected from six servers through the endpoint. After an upgrade with the installer from PR #31, its messages [reached the Application log](docs/validation-report.md#worker-event-log-in-a-test-domain). The current version, with all seven migrations and the portal under IIS and HTTPS, [was rehearsed there](docs/validation-report.md#rehearsal-of-the-current-version-in-a-test-domain) on 24 December 2026.

[PR #18](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/18) reports recovery after separate SQL Server 2022 stop and freeze exercises with one Worker process. Installed-service recovery remains to be demonstrated. Use the [validation report](docs/validation-report.md) for earlier results and [development setup](docs/development-setup.md) and [validation commands](README.md#validate-the-solution) to reproduce checks. Revalidate the exact release candidate if it changes.

## One-command test environment

[PR #19](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/19) added `Setup-TestEnvironment.ps1`. Both hosts accept an optional absolute JSON file via `WindowsScriptRunnerConfig`; environment variables and command-line overrides take precedence.

The live checks were completed on 21 December 2026 on Windows 11 with SQL Server and a non-elevated session. The [validation record](docs/test-environment-validation.md) has the results.

- [x] Trusted HTTPS startup, rerun with data preserved, stop/restart, failure recovery, and adoption of an existing database.
- [x] The inventory job end to end: portal request, Worker claim, isolated execution, typed report. `-EnableInventory` turns it on; it stays off by default.
- [x] Both Pester suites run in CI.

The test environment covers the local package only. Server collection needs a domain and is set up separately.

The checks found and fixed four defects: reruns failed without elevation, an old certificate with a missing key broke certificate selection, adoption collided with the registered Worker name, and a Worker heartbeat could make a valid job request or lease claim fail with a conflict.

## Phase 9B — remaining acceptance work

Record each outcome, evidence location, reviewer and date against the same release and environment. Keep private identifiers and protected settings in the change record. Names, targets and sign-offs remain open.

- [ ] **Release and infrastructure owners** — Record Windows Server build, support lifecycle, domain and host topology, IIS, Hosting Bundle, SQL instance/version, maintenance window, stop criteria and rollback authority. Confirm the deployment scripts support that topology.
- [ ] **Security and operations** — Provision separate least-privilege Web, Worker, runtime SQL and migration identities. Verify filesystem, service, IIS and database permissions. Configure approved group SIDs, protected .NET environment variables, secret rotation and separate absolute local trusted and working roots. External vault integration is unavailable.
- [ ] **Release engineer** — Publish immutable Web and Worker outputs. Record commit, configuration class, artifact hashes and separate reviewed script hash. Independently review the idempotent EF script. Run discovery and every mutating script with `-WhatIf` and the approved `ExpectedMachineGuid`.
- [ ] **DBA** — Confirm local SQL backup path permissions and restore authority. Verify a COPY_ONLY backup, rehearse forward migration and actual restore, then check migration state, retained data and application readiness. Rollback requires an explicit restore decision. Follow the [DBA procedure](docs/phase-9-deployment.md#native-dba-recovery-and-upgrade-procedure).
- [ ] **Windows and IIS operators** — Install the reviewed artifact, Worker service and HTTPS site. Quiesce the queue and upgrade every Worker before enabling requests. Older Workers lack binding enforcement. Verify service account, startup, Hosting Bundle, certificate/SNI, renewal, SPNs, Kerberos, browser zones, allowed and denied users and `/health/ready`. IIS administration uses Windows PowerShell 5.1.
- [ ] **Application and security reviewers** — Match stable `Worker:NodeId` to `Automation:LocalHostInventory:ApprovedWorkerNodeId` and the enabled registration. Exercise the authorized request through execution and report retrieval. Capture requester, exactly one `worker:<canonical-guid>` target, actual host, audit trail and typed result. Prove missing or invalid binding and disabled registration reject before writes. Preserve legacy `local-worker` targets without automatic reassignment.
- [ ] **Operations and support** — Export redacted telemetry. Set thresholds, severity, routes, acknowledgment and escalation times for service health, readiness, heartbeat, queue, jobs, authorization, audit, migrations, backups and certificates. Alert on stale heartbeats and repeated heartbeat errors. The Worker can remain running during a SQL outage. Define retention, access and deletion authority for logs, reports, audits and backups.
- [ ] **Test and recovery leads** — Exercise installed-service SQL outages, claim suspension and resumption, lease recovery, execution limits, alert delivery, upgrade and rollback. Verify application and data after recovery. Record security, privacy, accessibility and capacity results and update operator procedures.
- [ ] **Accountable approvers** — Review the evidence with security, database, operations and support owners. Resolve or explicitly accept residual risks. Record a separate production-readiness decision for the exact artifact, configuration and environment before advancing.

## Phase 10 — controlled pilot, blocked by Phase 9B

- [ ] Approve an explicit allowlist of users and Worker hosts, pilot owners, observation window, stop criteria and rollback plan. Keep the inventory execution boundary fixed.
- [ ] Track job success, lease recovery, execution bounds, denials, report availability, audit completeness, alerts and support outcomes throughout the window.
- [ ] Have an operator exercise incident response and rollback from the runbooks. Resolve or formally accept every high or critical finding. Review pilot evidence and record a separate release decision.

## Phase 11 — release, blocked by the pilot

- [ ] Finalize supported versions, operational objectives, capacity and retention limits, incident ownership, support handoff and release notes.
- [ ] Review user, administrator, accessibility, install, upgrade and recovery guidance. Prove a clean install and test an upgrade from the pilot if artifacts or configuration changed.
- [ ] Obtain release, support, security, operations and rollback approvals tied to the exact artifact and supported environment. Record rollout and operational verification separately.

## Remote targets and later work

Remote targets, the server inventory and the patch-level report are scheduled as step 4 of the [roadmap](docs/roadmap.md#direction). [ADR 0010](docs/decisions/0010-remote-server-inventory-and-patch-reports.md) holds the accepted design, including how credentials are handled. What remains, in order:

- [x] [Validate the endpoint](deployment/jea/README.md) in the test domain. Passed on 24 December 2026, also with a signed module.
- [x] Run a pilot of about 10 servers. [Passed](docs/validation-report.md#pilot-with-10-listed-servers-in-a-test-domain) in the test domain on 26 December 2026, not in production.
- [ ] Settle the last open point in ADR 0010: which forests trust the Worker's forest.
- [x] Merge the patch report, [PR #29](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/29).
- [x] Merge the nightly schedule and data retention, [PR #30](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/30).
- [ ] Turn both on in production after collection works on the first servers there: 02:00 Central Time and 90 days are approved. Data retention has not run with real servers yet.

Other reviewed local ReadOnly packages, discovery beyond the compiled allowlist, further typed report families and side-effecting automation beyond steps 5 and 6 are unscheduled. Each needs separate design, threat analysis, authorization, failure recovery, tests and approval. Arbitrary script upload and command execution are outside the product plan.

For deeper context see the [architecture](docs/architecture.md), [authorization matrix](docs/authorization-matrix.md), [approval workflow](docs/approval-workflow.md), [Worker queue](docs/worker-queue.md), [security model](docs/security.md) and [deployment scripts](deployment/).
