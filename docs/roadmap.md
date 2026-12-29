# Windows Script Runner roadmap

This is the single source of truth for project status and execution order. Its direction was reset on
2026-12-21. It was last reconciled on 2026-12-24 against `main` at `70b19f9` (PR #31).

## Direction

Windows Script Runner is growing into a tool for one operations team and about 800 Windows servers. It
will hold a server inventory, run reviewed work against remote targets, and produce patch-level
reports. Development proceeds in this order, one pull request per change:

| Step | Outcome | Status |
| --- | --- | --- |
| 1 | Accepted one-command test environment with an opt-in end-to-end inventory job; Pester in CI | Complete ([PR #19](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/19), [PR #21](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/21)) |
| 2 | Installers that lock down their directories and are covered by tests | Complete ([PR #22](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/22)) |
| 3 | Portal job list, Workers page, and dashboard | Complete ([PR #23](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/23)) |
| 4 | Server inventory and patch-level report against remote servers | Complete, off by default; the pilot of about 10 servers in [ADR 0010](decisions/0010-remote-server-inventory-and-patch-reports.md) [passed in a test domain](validation-report.md#pilot-with-10-listed-servers-in-a-test-domain), not in production; next is the last open point there, which forests trust the Worker's forest |
| 5 | Watch one dummy service in the test domain and start it on a second server; the first change that the application makes to a server | In progress; design accepted in [ADR 0011](decisions/0011-watch-one-service-and-start-another.md), and its [first test](validation-report.md#first-test-for-starting-a-service-on-a-second-server) supports it. The part that only watches is [built](validation-report.md#service-watch-without-a-real-server) and off by default; next it watches for at least one day in the test domain. The start is not built |
| 6 | Restart services, restart servers and install updates from the portal, with a trial run and an approval by a second person | Planned; design accepted in [ADR 0012](decisions/0012-actions-that-change-servers.md); its first test needs its own approval and comes before any code. It follows the start in step 5. Installing updates also waits until it is known how the servers get them today |

Step 4 is delivered in five pull requests:

| Part | Outcome | Status |
| --- | --- | --- |
| 1 | Server list with CSV import and audit | Complete ([PR #25](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/25)) |
| 2 | Read-only collection through a restricted endpoint on each server | Complete ([PR #28](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/28)); passed in a test domain, also in the pilot; off by default |
| 3 | Patch report: baselines, report page, and CSV download | Complete ([PR #29](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/29)) |
| 4 | Nightly schedule and data retention | Complete ([PR #30](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/30)); both off by default; the schedule passed two real nights in a test domain, retention has not run with real servers |
| 5 | Patch baselines from Microsoft's update feed | Complete ([PR #38](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/38)); off by default; an installed Worker read the feed once in a test domain |

[`Install-ServerPrerequisites.ps1`](../PSScripts/Install-ServerPrerequisites.ps1) ([PR #26](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/26),
[PR #27](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/27)) prepares servers for the test domain and later deployments.

This work does not wait for Phases 9B–11. Those phases still gate every production deployment, and
each production release must validate the capabilities it contains.

## Product boundary

Windows Script Runner supports two reviewed, hash-pinned, ReadOnly/DryRun automation packages.
`windows.local-host-inventory` version `1.0.0` reads the Worker's own host.
`windows.remote-server-inventory` version `1.0.0` reads the servers in the server list. Both are off by
default. So is the watch script `windows.service-watch` version `1.0.0`, which reads the state of one dummy service on one
listed server without a job. The remote package passed in a test domain on 2026-12-24, and its pilot passed there on 2026-12-26:
8 servers were collected, and 2 more list entries failed as planned. It has not run in production. The application still
holds no credential.

Status meanings:

- **Complete** — merged and validated for the implemented scope.
- **In review** — implemented and waiting for its pull request to merge.
- **In progress** — some of its pull requests have merged or are open.
- **Planned** — agreed scope that has not started.
- **Blocked** — waits for the preceding milestone or an unmet external prerequisite.
- **Unscheduled** — a possible future capability, not a commitment.

## Delivered baseline

| Phase | Outcome | Status | Evidence |
| --- | --- | --- | --- |
| 1 | Repository and solution scaffold | Complete | `main` history |
| 2 | Domain model and Application contracts | Complete | [PR #1](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/1) |
| 3 | SQL Server persistence and migrations | Complete | [PR #2](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/2) |
| 4 | Worker queue, leasing, recovery, and dispatch | Complete | [PR #3](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/3), [PR #4](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/4) |
| 5 | Isolated, bounded PowerShell 7 execution | Complete | [PR #5](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/5), [PR #6](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/6) |
| 6 | First reviewed Local Host Inventory package | Complete | [PR #8](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/8) |
| 7 | Strict parsing and durable typed reporting | Complete | [PR #7](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/7) |
| 8 | Windows identity, authorization, safe report UI, and approval workflow | Complete | [PR #9](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/9) |
| 9A | Windows Service, IIS, SQL migration, and reviewed-artifact deployment tooling | Complete | [PR #10](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/10) |

Phase 6 was merged before its dependent Phase 7 work. Subsequent merged work adopted the pinned
Public-AI-Governance baseline, removed redundant code and assets, and corrected SQL and full-suite
test portability through PRs #11–#16. [PR #17](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/17) added guarded target-machine deployment, native
IIS/Hosting Bundle preflight, certificate and SNI verification, backup verification, and the
authenticated fixed Local Host Inventory request path. [PR #18](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/18) added Windows CI and made the
Worker survive SQL Server outages. [PR #20](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/20) made the Administration page enforce its policy.

[PR #31](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/31) made the Worker installer register the event source, so an installed Worker can
write to the Windows Application log.

The current validation record is 933 .NET tests and 127 Pester tests passed, with 0 failed and 0 skipped,
in Windows CI for `main` at `70b19f9`; see the [validation report](validation-report.md).

The Phase 9 foundation is implemented, but it is not production-readiness evidence.
No representative Windows Server/IIS deployment, production SQL rollout, or production use is
claimed.

## Execution roadmap

### Phase 9B — close production-readiness gaps

**Status: Blocked pending the representative environment and accountable production-readiness
approval recorded in the [deployment runbook](phase-9-deployment.md).**

Use the existing [deployment runbook](phase-9-deployment.md) and deployment scripts against an
approved representative environment. Validate one fixed release; product development continues
separately.

Required work:

1. Select and record the supported Windows Server, IIS, .NET Hosting Bundle, SQL Server, and host
   topology.
2. Assign operational, security, database, support, and production-approval owners.
3. Provision least-privilege Web, Worker, and database identities; verify filesystem, service, IIS,
   and SQL permissions.
4. Configure protected production settings and the approved secret source without committing
   secrets.
5. Configure HTTPS, certificate renewal, SPNs, Kerberos, and browser-zone behavior; verify expected
   and denied access.
6. Export redacted telemetry; define health signals, alerts, retention, escalation, and operator
   runbooks.
7. Rehearse SQL backup, forward migration, restore, application verification, and data-retention
   handling.
8. Provide and validate a supported authorized submission path, either a protected Web flow or a
   reviewed operator procedure, for the existing pinned package with its local-only, parameterless,
   ReadOnly/DryRun constraints, requester identity, approved Worker binding via
   `Automation:LocalHostInventory:ApprovedWorkerNodeId`, one `worker:<canonical-guid>` target, and
   audit evidence. Missing or invalid binding and disabled registration must fail closed; legacy
   `local-worker` jobs must not be silently retargeted.
9. Deploy an immutable release, verify Web and Worker startup, run the reviewed package end to end,
   then rehearse upgrade and rollback.
10. Run security, privacy, accessibility, failure, recovery, and capacity checks appropriate to the
   selected environment.

Exit gate:

- the exact release artifact, configuration class, and representative environment are recorded;
- an authorized submission path for the existing package is exercised end to end with its requester,
  target, audit, and typed-report evidence;
- deployment, authentication, authorization, health, alerting, backup/restore, upgrade, and rollback
  evidence pass;
- known limitations and residual risks are either resolved or explicitly accepted by accountable
  humans; and
- production-readiness approval is recorded separately from implementation completion.

### Phase 10 — controlled ReadOnly pilot

**Status: Blocked by Phase 9B**

Pilot only the existing Local Host Inventory package on an explicit operational allowlist of Worker
hosts and users. Keep the package local-only, parameterless, ReadOnly, and DryRun-only. Monitor job success,
lease recovery, execution bounds, authorization denials, report availability, audit records, alerts,
and support procedures through an approved observation window. The pilot of about 10 servers for remote
collection is a separate gate in [ADR 0010](decisions/0010-remote-server-inventory-and-patch-reports.md); it passed in a test
domain on 2026-12-26.

Exit gate:

- pilot scope, owners, stop criteria, and rollback are approved;
- no unresolved high or critical finding remains without explicit risk acceptance;
- an operator completes incident and rollback exercises using the runbooks; and
- pilot evidence supports a separate release decision.

### Phase 11 — release the existing capability

**Status: Blocked by Phase 10**

Release the proven Local Host Inventory capability without expanding its execution boundary. Finalize
supported versions, installation and upgrade documentation, operational objectives, capacity and
retention limits, release notes, incident ownership, and support handoff.

Exit gate:

- release, support, security, operations, and rollback approvals identify the exact artifact and
  supported environment;
- a clean install passes and, if the artifact or configuration changed after the pilot, an upgrade
  from the pilot passes; and
- user, administrator, accessibility, and recovery documentation is reviewed and current.

## Unscheduled capability backlog

These items are deliberately outside Phases 9–11:

1. Additional reviewed local ReadOnly packages.
2. Package lifecycle and discovery beyond the compiled allowlist.
3. Typed report families beyond the patch-level report.
4. Side-effecting automation beyond steps 5 and 6.

Each item requires its own scoped design, threat analysis, authorization model, failure and recovery
behavior, tests, and approval before it can enter the execution roadmap. Arbitrary script upload or
arbitrary command execution is not a planned product capability.

## Maintenance rule

Update this file in the same pull request as a material scope or status change. Move a milestone to
Complete only when the change is merged and its required evidence is recorded. Implementation,
validation, review, production approval, and operational verification are separate states.
