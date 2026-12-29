# Web

Web is the ASP.NET Core Razor Pages composition root. It registers Application and Infrastructure, serves protected portal views and static assets, and exposes:

- `/health` — process liveness
- `/health/live` — process liveness
- `/health/ready` — SQL connectivity and migration readiness

Windows Negotiate is the only production authentication scheme. The fallback policy protects all non-static, non-health routes. `WindowsPrincipalMapper` maps the authenticated Windows user to `sid:<canonical-sid>` and group policies use only configured Windows group SIDs. Configure `WindowsAuthorization` from protected environment-specific configuration; group names and user names are not accepted substitutes.

Protected portal pages include:

- `/Account/SignOut` and `/AccessDenied` safe session/denial guidance;
- `/Administration` under the Administrator policy, with the server list, its edit page and its CSV import ([file format](../../deployment/jea/README.md#fill-the-server-list)), the patch baselines, and the [service watch](../../deployment/jea/README.md#watch-the-dummy-service);
- `/Jobs/Details/{jobId:guid}` after job resource authorization;
- `/` dashboard with job counts, Worker counts, and recent jobs, limited to what the user may view;
- `/Jobs` for the paged job list, filtered by status, under the View job rule;
- `/Workers` under the WorkerReader policy, with heartbeat state judged by `Worker:WorkerStaleAfterSeconds`
  (default 90; set it in Web too if the Worker uses another value);
- `/Jobs/Request` for an antiforgery-protected `WindowsScriptRunner.JobOperator` request of the fixed local,
  parameterless, ReadOnly/DryRun Local Host Inventory package; the canonical authenticated actor is
  supplied by `ICurrentUser` and the request queues the eligible local Worker atomically;
- `/Collections` for server collection runs, `/Collections/Details/{runId:guid}` for the result of each server, and `/Collections/Request` for an antiforgery-protected `WindowsScriptRunner.JobOperator` request;
- `/Reports/LocalHostInventory` and `/Reports/LocalHostInventory/Details/{reportId:guid}` for safe typed inventory list, lookup, and detail;
- `/Reports/Patches` under the ReportReader policy, with filters and a CSV download; and
- `/Approvals` and `/Approvals/Review/{jobId:guid}` for authorized antiforgery-protected approval/rejection review.

Stored times are UTC. Pages and the CSV download show them in the `TimeZone` setting, a Windows time zone ID that is
`Central Standard Time` by default. Web does not start when Windows does not know the ID.

`/Scripts`, `/Audit` and `/Privacy` are authenticated placeholder pages without data and are not in the navigation.

Job submission and approval POSTs delegate to Application. The authenticated actor comes from
`ICurrentUser`; the fixed inventory request uses no browser-supplied package, target, or parameters, and a
collection request accepts only an environment name. The Application handler commits the jobs and audit
event atomically. A successful request redirects to the job details or the collection run. Approval handlers recompute trusted fingerprint evidence and Domain retains separation of
duties rules. A successful decision redirects to the queue; stale or invalid decisions show a generic
error.

Web does not:

- execute PowerShell;
- reference Worker, Automation, PowerShell, or Reporting;
- expose raw stdout/stderr, arbitrary JSON, report downloads, lease/fencing/working-file provenance, or secure references;
- trust browser user names, roles, fingerprints, or separation-of-duties claims;
- upload or select scripts, inject credentials, retrieve secrets, or dispatch arbitrary
  work; or
- include production IIS configuration.

The request binds the approved Worker host whose stable `Worker:NodeId` matches
`Automation:LocalHostInventory:ApprovedWorkerNodeId` (environment key
`Automation__LocalHostInventory__ApprovedWorkerNodeId`); it stores one `worker:<canonical-guid>`
target and does not run on the IIS or browser machine. Missing or invalid binding configuration and
missing or disabled registration fail closed before writes, and legacy `local-worker` jobs are not
silently retargeted. No generic package discovery or upload exists. Negotiate sign-out is a Windows/browser-session
concern, not an application cookie operation. IIS/TLS/SPN/Kerberos/browser-zone validation and
deployment hardening remain Phase 9 work. See [Windows authentication](../../docs/windows-authentication.md),
[authorization matrix](../../docs/authorization-matrix.md), and [approval workflow](../../docs/approval-workflow.md).

See [Development setup](../../docs/development-setup.md), [Architecture](../../docs/architecture.md), and [IIS deployment status](../../deployment/iis/README.md).
