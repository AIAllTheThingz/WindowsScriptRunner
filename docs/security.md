# Security properties

These properties describe the current implementation, including server collection. It has not been deployed to production.

- No raw credential property exists in the domain model; `CredentialReference` stores only an external identifier.
- `SecureReference` job parameters must contain a canonical non-empty `CredentialReferenceId` GUID. Application handlers resolve the ID, reject missing or disabled references, store only the canonical ID, and never audit external vault identifiers.
- Null, empty, and whitespace are one absent-value representation. The pinned definition accepts or rejects absence before type parsing or credential lookup. Accepted absence removes the explicit draft binding; required absence without a default leaves the job unchanged and performs no credential lookup, persistence update, success audit, or commit.
- Parameter defaults remain immutable `ScriptParameterDefinition` metadata. Clearing an override never copies a default into `JobParameter`, and clear audit data never contains a prior value or credential-reference ID.
- Sensitive job parameters redact `ToString`, query responses, and audit values.
- `JobParameter` stores only name/value binding data. Parameter type, sensitivity, SecureReference classification, value validation, audit classification, and response redaction derive from the pinned immutable `ScriptParameterDefinition`.
- Parameter audit events store bounded metadata such as parameter name, pinned type, pinned sensitivity, value-present flag, and serialized length. Full parameter values are not written to audit properties.
- Credential external identifiers must be provider-scoped reference URIs whose scheme matches the provider type and which contain an authority and path. User information, query strings, fragments, unlabelled values, and obvious embedded-secret markers are rejected.
- Draft, submitted, approved, executing, and terminal job responses derive redaction from the pinned script version. Inconsistent or corrupted parameter bindings fail closed and do not expose raw values.
- Script paths must be relative and reject rooted or traversal forms.
- Script SHA-256 metadata must contain exactly 64 hexadecimal characters.
- Published script versions reject mutation.
- Published Execute-capable script versions must also support DryRun; Execute job submissions enforce the same invariant defensively before policy capture.
- Web has no direct reference to Worker, Automation, or PowerShell.
- Domain references no solution, ASP.NET Core, Entity Framework Core, or SQL client assembly.
- Submission captures trusted script risk plus Execute- and PostValidation-phase capabilities in an immutable job policy snapshot only after rejecting undefined risk and phase enum values.
- New submissions require the selected script definition to be enabled and the selected version to be published. Disabling a script later prevents new submissions; already-submitted jobs keep their captured policy until runtime governance is implemented.
- Submitted jobs enforce the requested phase: Validation stops after validation, DryRun stops after dry-run, and only Execute requests may enter approval/execution states.
- Requesters cannot self-approve Medium, High, or Critical work, and callers cannot lower risk at approval time. The current policy permits ReadOnly and Low self-approval.
- Windows user identities compare with ordinal case-insensitive equality so casing cannot bypass self-approval checks. Web maps only an authenticated Windows user SID to `sid:<canonical-sid>`; names and role claims are not stable identity fallbacks.
- Read-only completion requires captured ReadOnly risk and a captured absence of Execute support; callers cannot override either value.
- Approval, rejection, execution, and completion states require dedicated evidence-bearing operations; the generic application transition handler rejects protected targets and refuses to terminalize jobs with active execution attempts.
- Execution outcomes complete the active `JobExecution` and terminalize the parent `Job` in one aggregate operation, preventing orphaned active attempts.
- Aggregate actor, timestamp, lifecycle, and child-object validation occurs before mutation.
- `ScriptDefinition.UpdateDetails` validates both proposed text fields before assigning either, preventing partial field changes when validation fails.
- Source project files are parsed to enforce exact project-reference allowlists, including explicit Web-to-Worker and Web-to-PowerShell prohibitions.
- Strong identifiers are immutable reference records with no public parameterless constructor; aggregate boundaries reject null identifiers.
- Script definitions reject duplicate semantic versions and duplicate `ScriptVersionId` values before mutation.
- Audit properties reject control characters and obvious sensitive key names.
- SQL persistence uses parameterized EF Core queries; no raw SQL is assembled from caller input.
- EF sensitive-data logging is not enabled. Repository and health logs use bounded identifiers and categories without parameter values, external credential identifiers, connection strings, or provider exception text.
- Credential-reference rows contain only provider metadata, a validated external identifier, and its SHA-256 lookup hash. They never contain raw credential material.
- Mutable aggregate roots use SQL Server rowversion concurrency tokens. Persistence exceptions are translated to bounded application exceptions without leaking SQL text or connection details.
- Audit events are append-only through the application abstraction and are committed in the same transaction as aggregate changes.
- Production startup migration is disabled by default. Readiness reports unhealthy if SQL is unavailable or migrations are pending, while liveness remains independent of SQL.
- Database constraints and triggers repeat critical integrity rules, including unique aggregate keys, one active execution per job, valid enum ranges, temporal ordering, and Execute-with-DryRun publication.

Executable signing, external credential retrieval, operating-system sandboxing, runtime cancellation policy for already-submitted jobs after script disable, and production operational hardening are not implemented. External identity federation, account provisioning, and integration with a secret vault are not implemented either. IIS and HTTPS are configured by the [deployment tooling](../deployment/README.md); SPNs, Kerberos, and a representative IIS host have not been validated.

## Windows identity, authorization, and portal security

- Production Web registers only ASP.NET Core Negotiate authentication. The fallback policy requires an authenticated principal for every endpoint except explicit static assets and health checks.
- `WindowsPrincipalMapper` requires exactly one authenticated user SID from `PrimarySid`, then `Sid`, then trusted `WindowsIdentity.User`. Missing, ambiguous, malformed, control-character, and built-in-group user SIDs fail closed. Display names are never used for ownership, actor, approval, or group authority.
- Canonical group SIDs come from valid authenticated GroupSid claims and the authenticated `WindowsIdentity.Groups` token collection. Invalid group values and the user SID are discarded. Configured role groups are normalized SIDs; duplicate, Everyone, Anonymous, and service-account groups are rejected, and non-test startup requires an administrator group.
- Operator, ReportReader, Approver, and Administrator policies use those configured group SIDs only. Resource authorization additionally checks stable requester ownership and job state. Administrator capability does not grant cross-requester draft mutation.
- The portal exposes no generic administration action. Administrators can maintain the server list under `/Administration/Servers`. It holds names, environments and owners only; no credential is stored. Only the Worker connects to a listed server, and only as [remote server collection](#remote-server-collection-security) and [service watch](#service-watch-security) describe. Server names must be full DNS names, so an IP address, port, path or command cannot be stored as one. Every addition and change is audited with the old and new values. The same holds for patch baselines under `/Administration/PatchBaselines` and for the service watch rule under `/Administration/ServiceWatch`.
- The patch report is open to report readers, approvers, and administrators. Its CSV download quotes every value and puts an apostrophe before one that a spreadsheet could read as a formula, because names, owners, and Windows names come from people and servers.
- Inventory list, lookup, and detail views use a dedicated safe view model. They do not render raw stdout/stderr, arbitrary JSON, rejected input, worker identity, lease ID, fencing token, PowerShell execution ID, hash, execution working files, or secure references.
- Approval/rejection POSTs use Razor Pages antiforgery validation, reload and reauthorize the resource, obtain the actor only from `ICurrentUser`, and apply POST-Redirect-GET on success. Caller-supplied requester, approver, role, risk, separation-of-duties, and fingerprint-calculation fields are ignored or cannot grant authority.
- `ApprovalFingerprintService` binds versioned canonical trusted job/script/policy/target/parameter/execution evidence to a lowercase SHA-256 fingerprint. Decision handlers recompute and compare it in constant time; a stale or malformed browser echo fails before mutation.
- Domain remains the separation-of-duties authority: Medium, High, and Critical requesters cannot approve their own jobs even when their authenticated group permits an approval attempt. Audit, job state, and lease behavior remain outside Web.
- Test-only synthetic authentication exists exclusively in the test project to exercise deterministic SID/group cases. It is absent from the production Web assembly and does not represent IIS/Kerberos/domain deployment validation.

See [Windows authentication](windows-authentication.md), [authorization matrix](authorization-matrix.md), [approval workflow](approval-workflow.md), and [approval fingerprints](approval-fingerprints.md).

## Queue and routing security

- With both reviewed packages disabled, production registers no `IJobWorkHandler`, advertises zero routes, and leases no jobs.
- Worker continues to have no PowerShell project reference, `Process.Start`, `System.Diagnostics.Process`, or `System.Management.Automation` use.
- Candidate and claimed-work descriptors contain no parameters, serialized values, credential-reference IDs, external identifiers, or script content.
- The SQL candidate projection is bounded, parameterized, filters exact eligible status, lease absence, and handler-supported `ScriptVersionId`, and orders deterministically.
- Every worker-controlled mutation requires current lease ID, worker ID, and fencing token. Domain validation precedes mutation; stale audit and job state cannot commit.
- Acquisition revalidates that the persisted worker is enabled and live. Heartbeat failure immediately pauses new claims, and claims stay paused until a heartbeat is stored again, however long SQL Server is unavailable.
- Renewal uses the existing fencing token and writes no routine audit. Loss or inability to renew safely cancels the handler.
- Audit metadata is limited to work kind, worker ID, lease ID, fencing token, expiration, and recovery disposition. `FencingToken` is coordination metadata, not authentication or secret material.
- Logs use identifiers, counts, outcomes, and bounded persistence categories. They omit parameter values, credential data, scripts, connection strings, SQL authentication data, and approval comments.
- Lease coordination is at-least-once. A future side-effecting handler must make its downstream operations idempotent and propagate or validate fencing where that downstream system supports it.

## PowerShell process security

- PowerShell runs only as an external `pwsh.exe` process. Production projects contain no `Microsoft.PowerShell.SDK`, `System.Management.Automation`, runspace, `powershell.exe`, command-shell, or execution-policy-bypass dependency.
- Runtime discovery is deterministic and validates fixed JSON metadata. PowerShell Core, Windows, minimum version, preview policy, and architecture are enforced, and the successful runtime is cached.
- `TrustedPowerShellScript` has no public constructor. A PowerShell-owned factory is accessible only to the reviewed Automation assembly; there is no public arbitrary script API.
- The script must be an existing canonical local `.ps1` beneath the separator-normalized allowed root. UNC paths, device paths, alternate data streams, traversal, sibling-prefix escapes, and reparse-point components are rejected.
- SHA-256 is recomputed with a read-only file handle immediately before startup and compared in constant time. A small close-to-process-start time-of-check/time-of-use race remains.
- Parameter names use a conservative identifier grammar, must belong to the artifact allowlist, and are unique case-insensitively. Count and value length are bounded; null, NUL, leading-hyphen, and sensitive-classified values are rejected.
- `ArgumentList` supplies `-NoLogo`, `-NoProfile`, `-NonInteractive`, `-File`, the trusted path, and named literal values. No caller value enters `-Command`; no shell quoting heuristic or `ExecutionPolicy Bypass` is used.
- Command-line arguments are visible to operating-system process inspection. The boundary therefore does not accept secret values or perform secret injection.
- The child environment is cleared and rebuilt from a fixed Windows allowlist plus telemetry/update-check controls. Parent API keys, connection strings, and arbitrary variables are not inherited.
- Trusted-script and working roots cannot overlap or be nested. Each execution receives a unique directory beneath the configured working root. It is removed after exit, failure, timeout, cancellation, or output overflow.
- UTF-8 stdout and stderr are drained concurrently into fixed-size, bounded capture. Output text and parameter values are returned only to the caller and never logged; logs contain safe IDs, artifact/runtime metadata, durations, reasons, exit codes, byte counts, and truncation flags.
- Timeout, caller cancellation, and output overflow terminate the complete process tree through a kill-on-close Windows Job Object with a full-tree kill fallback. Termination is bounded and failure is not reported as ordinary success.
- Root exit does not cancel execution or probe watchdogs while redirected pipes remain open. The full-tree fallback is invoked after root exit when descendants still retain inherited handles.
- Execution IDs are reserved separately, directories are created with exclusive Windows semantics, and an internal open claim prevents a competing directory or reparse point from being accepted or replacing the execution root before cleanup.
- Job Objects provide lifetime containment only. They do not restrict filesystem, registry, network, privileges, or the PowerShell language. The immediate post-start assignment has a small race because the process is not created suspended.
- Web and Worker do not reference PowerShell directly. Only enabled Worker-side Automation composition registers the boundary.

## Reviewed automation-package security

- `WindowsScriptRunner.Automation` contains exactly three production `.ps1` files: `windows.local-host-inventory`, `windows.remote-server-inventory` and `windows.service-watch`, all version `1.0.0`. A test fails if another is added or a hash changes. The points below describe the local package; [remote server collection](#remote-server-collection-security) lists what differs for the second one, and [service watch](#service-watch-security) for the script without a job.
- The catalog compile-pins stable definition/version IDs, package name/version, ReadOnly risk, DryRun-only phase, relative path, SHA-256, minimum runtime, timeout, JSON format, and an empty parameter allowlist.
- Enabled composition rejects a configured PowerShell minimum version lower than the package-pinned `7.4.0`; a stronger operator minimum remains permitted.
- Configuration can only enable the known package, opt into registration, and choose the Phase 5 roots. It cannot redefine identity, path, hash, parameters, or script content.
- Startup fails when an enabled artifact is absent, outside the trusted root, a reparse/path escape, or hash-mismatched. Trust is checked again immediately before process launch.
- Bootstrap registration is disabled by default, transactional, auditable, and idempotent. It creates and publishes the exact immutable aggregate only when absent; any existing mismatch fails closed and is never overwritten.
- SQL candidate discovery accepts exact `(JobWorkKind, ScriptVersionId)` routes. The production route set contains only the reviewed DryRun versions of the enabled packages; unknown packages and versions remain unclaimed.
- Claimed descriptors contain only job/work/version and fenced lease metadata. The handler loads the job, script definition, version, and bindings in a fresh scope only after confirming current ownership.
- The package defines no parameters. Defense-in-depth mapping rejects any definition or binding that is not compile-allowlisted, and rejects all sensitive and `SecureReference` definitions before boundary invocation.
- The execution ID is deterministically derived from immutable `JobId`. The handler invokes only `IPowerShellExecutionBoundary`; process creation remains confined to PowerShell.
- Success, nonzero exit, timeout, output overflow, trust failure, runtime/startup failure, and caller cancellation map to controlled lease-aware outcomes. Lease loss prevents stale terminal mutation, and uncertain persistence is left to expiration recovery.
- The local script performs only local, bounded inventory collection. It has no remoting, network, credential, installation, registry-write, or file-write behavior and does not enumerate software, users, environment variables, certificates, or network configuration.
- Raw stdout, stderr, inventory JSON, argument values, script contents, roots, hashes, executable paths, connection strings, and environment values are not written to application logs or audit properties.
- This read-only operation is externally safe to retry under at-least-once coordination. The system does not claim exactly-once execution.

## Remote server collection security

`windows.remote-server-inventory` reads inventory from the servers in the server list. It is off by default. It,
the [service watch](#service-watch-security) and the [patch baseline feed](#patch-baseline-feed-security) are the only code that connects to another computer besides SQL Server. [ADR 0010](decisions/0010-remote-server-inventory-and-patch-reports.md)
holds the design. It ran with real Kerberos, a managed service account and JEA in a [test domain](validation-report.md#server-collection-in-a-test-domain), not in production.

- **No credential.** The Worker signs in as its own Windows service account. The application stores, reads, prompts for and passes on no password. The script allows Kerberos only, so it cannot fall back to NTLM, and it follows no redirection.
- **Least privilege on the server.** The endpoint accepts one account and offers one read-only function without parameters. It has no language and no providers, runs as a temporary account in the local Users group, and is refused on domain controllers. The module must be signed by the certificate that the administrator names, unless a lab switch is set. Registration fails if any other account may connect.
- **The Worker decides where it connects.** The name must be a full DNS name below a domain in the Worker's own protected configuration. This is checked on every job, so a changed database or portal cannot send the Worker elsewhere; such a job ends as `Blocked` before PowerShell starts. So does a job whose server was disabled after the request. Enabling the package without a domain stops the Worker at startup.
- **One allowlisted argument.** The script receives only the server name. It comes from the job target, not from a script parameter, and appears in the process list. It is not secret.
- **The answer is not trusted.** The answering server may be compromised. The script accepts at most 256 KiB and exactly one string, and prints it as plain text. It never passes the answer to PowerShell's formatter, which would run display code that the server selects. The parser then accepts at most 8 KiB of strict JSON with exactly the expected fields, no duplicates, bounded text, numbers and dates, and the name of the requested server. Anything else is reported as an invalid answer and is not stored.
- **A Worker that is taken over** can read the same facts from the listed servers. It cannot run commands on them through the endpoint.
- **Limits.** Each server has 60 seconds. A server cannot have two open collections: a request leaves out servers that are still being collected, and two requests at the same moment cannot both succeed. A new request cancels a job that no Worker took within 24 hours.
- **Audit.** One event records each request with the environment and the number of servers. Each server's result is one event with the outcome and the reason. Collected values are not written to the audit log or application logs.
- **Access.** Operators and administrators start a collection. Report readers, approvers and administrators see every run; others see only their own, so an operator does not see nightly runs.
- **Schedule.** The nightly run is off by default, and only the Worker's protected configuration can turn it on. It uses the same request, checks and limits as an operator's. Its requester and audit actor are `system:server-collection-schedule`, which no portal user can have, because a portal identity always starts with `sid:`. SQL Server allows one run per night, whatever the number of Workers.
- **Deletion.** Deleting old collections is off by default, and only the Worker's protected configuration can turn it on. A number of days outside 0 to 3650 stops the Worker at startup. Only finished server collections and their jobs are deleted, at most 200 at a time. Open jobs, the latest success and latest attempt of each server, servers, baselines, Local Host Inventory data and audit events are never deleted. Each batch commits together with an audit event that holds counts only. Deletion cannot be undone except from a database backup. The audit events of a deleted job stay and still name its identifier.
- **Repeated work.** Reading a server twice is harmless, and a saved result cannot be saved again by the same lease.

## Service watch security

The Worker can watch one dummy service on one listed server and record each new start. This is off by default, only
reads, and starts nothing. [ADR 0011](decisions/0011-watch-one-service-and-start-another.md) holds the design. It has not run
against a real server. It uses the account, sign-in, domain list and size limits of
[remote server collection](#remote-server-collection-security); the points below are different.

- **Its own endpoint.** The endpoint is separate from the inventory endpoint and only on the watched server. It offers one function without parameters that returns the state of the service and the creation time of its process. Registration has no switch for an unsigned module, and refuses a service that is missing, shares its process or depends on others.
- **A fixed service.** The service name is in reviewed code. No form, setting or database value can change it, and a test checks that all parts use the same one.
- **What the portal and the database decide.** Only which listed server is asked, and only administrators may save that. The Worker still checks that the server is enabled and inside its own domain list, before each contact.
- **The answer is not trusted.** The parser accepts only the expected fields, the requested server, the fixed service, three states and one exact time format. Anything else is recorded as an invalid answer and never counts as a start or a stop. A watched server that is taken over can report starts that did not happen; they are recorded and lead to nothing.
- **No job.** This script runs without a job, so its checks are not in the job list. The rule's row holds the last check, and an audit event by `system:service-watch` records each new start with the decision.
- **Limits.** One check has 30 seconds. Each Worker asks at most about once a minute, and not while another one got a certain answer less than 50 seconds ago. The watched server closes a session that a check left behind after a minute. An answer for a rule that changed in the meantime is thrown away.

## Patch baseline feed security

The Worker can set the patch baselines from Microsoft's public security update feed. This is off by default, and only
the Worker's protected configuration can turn it on. It is the application's only internet connection.

- **One address.** The Worker connects over HTTPS to `api.msrc.microsoft.com`, which is fixed in the code. It follows no redirect. A security test keeps HTTP client code in one file with one address.
- **Nothing is sent.** A request contains only the year and month. No server names, results or credentials leave the network.
- **The answer is not trusted.** It may have at most 128 MB. Only a build, a revision and a date are taken from it, as bounded numbers and a date that is not in the future. A document without the expected fields changes nothing.
- **What a false feed could do.** It could set wrong baselines, so that the patch report shows wrong results. It cannot start a job or change a server.
- **Audit.** Each added or changed baseline is an audit event with the old values, by `system:patch-baseline-feed`. All changes of one reading commit together.

## Typed report security

- Reporting is independent of PowerShell, Infrastructure, EF Core, and SQL client packages. Automation adapts the complete bounded result into a narrow Reporting input; Worker never parses JSON or owns persistence policy.
- Successful exit code alone is insufficient. The parser also requires untruncated streams, whitespace-only stderr, a valid execution window, strict UTF-8, an 8 KiB maximum document, strict JSON without comments/trailing commas/trailing content, exact case-sensitive properties, no duplicate properties at any level, bounded strings without controls or malformed Unicode, conservative computer-name grammar, supported architecture, invariant versions, PowerShell `>= 7.4.0`, and a round-trip offset timestamp within five seconds of the execution window.
- Parser exceptions contain bounded policy messages and never echo rejected JSON, property values, computer names, stdout, or stderr. The parser has no logger.
- The write command accepts only `ValidatedLocalHostInventoryReport`; it has no arbitrary JSON, package, schema policy, report type, sensitivity, risk, format, or terminal-status parameter.
- Application revalidates the exact pinned package and fenced DryRun lease with SQL time before staging. Lease loss, expiration, wrong work kind, wrong worker, wrong script version, or wrong PowerShell execution ID creates no report and causes no stale terminal mutation.
- Report identity is deterministic from job/package/schema. Canonical SHA-256 covers immutable provenance and typed content. Exact replays require every persisted value to match; conflicting identity, content, worker, lease, fencing token, execution, job, version, schema, or digest fails closed and never overwrites.
- `JobReports` and `LocalHostInventoryReports` store typed data only. There is no raw stdout, stderr, JSON blob, update repository, generic schema table, upload, or report mutation path.
- Report, completed job, lease deletion, and bounded audit event share the existing SQL unit-of-work transaction. Uniqueness and concurrency failures become bounded Application exceptions.
- Audit properties contain report ID/type/schema/format, script version ID, worker ID, and created status only. They exclude computer name, OS data, PowerShell version, collected values, JSON, hash inputs, secrets, and credential references.
- The typed read path is bounded to one report by Job ID or Report ID and fails closed on missing or inconsistent typed detail. It returns an immutable DTO and never returns EF entities, Domain entities, raw output, audit internals, or JSON.
- Web still has no Reporting project reference, generic report endpoint, raw-output download, report mutation, or anonymous inventory exposure. Its Phase 8 pages call bounded Application queries and render only the safe typed view model after authorization.
