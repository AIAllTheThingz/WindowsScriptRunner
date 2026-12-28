# Authorization matrix

Authorization is based on authenticated Windows token SIDs and configured group SIDs. Browser-provided names, role claims, or form fields do not grant access. All listed resource decisions use the `JobDetailResponse` produced by Application and fail closed when identity mapping or the resource is unavailable.

## Policies

| Policy | Required configured capability |
|---|---|
| Fallback / `WindowsScriptRunner.Authenticated` | Authenticated Negotiate principal |
| `WindowsScriptRunner.JobOperator` | Operator or Administrator |
| `WindowsScriptRunner.WorkerReader` | Operator, ReportReader, Approver, or Administrator |
| `WindowsScriptRunner.ReportReader` | ReportReader, Approver, or Administrator |
| `WindowsScriptRunner.Approver` | Approver or Administrator |
| `WindowsScriptRunner.Administrator` | Administrator |

Only static assets and the three health endpoints opt out of the fallback policy. `WindowsScriptRunner.Administrator` protects `/Administration` and the server list, patch baselines and service watch below it.

The capabilities come from the `WindowsAuthorization` group SIDs. See [Windows authentication](windows-authentication.md#group-configuration).

## Job resource requirements

| Requirement | Allowed identity/capability | Additional rule |
|---|---|---|
| View job | Requester SID, ReportReader, Approver, or Administrator | Requester comparison uses `sid:<canonical-sid>`, never display name. |
| Modify draft | Requester with Operator or Administrator | The job must be `Draft`; even an Administrator cannot mutate another requester's draft through this requirement. |
| View typed report | Requester SID, ReportReader, Approver, or Administrator | The report's owning job is authorized first. |
| Review approval | Approver or Administrator | Job must be `AwaitingApproval`. |
| Decide approval | Approver or Administrator | Job must be `AwaitingApproval`; Domain still enforces separation of duties. |

The review and decision requirements deliberately do not treat a group as evidence that a requester is independent. `Job.RecordApproval` rejects a Medium, High, or Critical requester's own approval using the authenticated stable identity. Rejection follows the Domain rule, which currently does not impose that same requester restriction.

## Protected portal routes

| Route | Protection and behavior |
|---|---|
| `GET /Account/SignOut` | Authenticated; displays safe Windows-session sign-out guidance. |
| `GET /AccessDenied` | Authenticated; returns 403 guidance. |
| `GET /Administration` | Administrator policy; links to the server list, the patch baselines and the service watch. |
| `GET /Administration/Servers` | Administrator policy; searches and pages through the server list. |
| `GET` and `POST /Administration/Servers/Edit/{serverId:guid?}` | Administrator policy; POST adds or changes one server with antiforgery, an audit event, and a conflict when the server changed since it was opened. |
| `GET` and `POST /Administration/Servers/Import` | Administrator policy; POST adds and changes up to 2,000 servers from a CSV file of at most 1 MB, all or nothing, with antiforgery and one audit event per change. |
| `GET /Administration/PatchBaselines` | Administrator policy; lists the patch baselines. |
| `GET` and `POST /Administration/PatchBaselines/Edit/{existingBuild:int?}` | Administrator policy; POST adds or changes one baseline with antiforgery, an audit event, and a conflict when the baseline changed since it was opened. |
| `GET` and `POST /Administration/ServiceWatch` | Administrator policy; shows the rule, the last check and the last new start. POST saves the two servers of the rule with antiforgery, an audit event, and a conflict when the rule changed since it was opened. It starts nothing. |
| `GET /Jobs/Details/{jobId:guid}` | Authenticated plus View job resource requirement. |
| `GET /` | Authenticated; counts and lists only jobs the user may view. Worker counts require `WindowsScriptRunner.WorkerReader`. |
| `GET /Workers` | `WindowsScriptRunner.WorkerReader`; lists at most 100 Workers with heartbeat state. |
| `GET /Jobs` | Authenticated; pages through jobs under the View job rule: every job for ReportReader, Approver, or Administrator, otherwise only the user's own. |
| `GET /Jobs/Request` | `WindowsScriptRunner.JobOperator`; presents the fixed Local Host Inventory request. |
| `POST /Jobs/Request` | `WindowsScriptRunner.JobOperator` and antiforgery; atomically queues the fixed local, parameterless, ReadOnly/DryRun request using the canonical authenticated actor. |
| `GET /Collections` | Authenticated; lists the latest 50 server collection runs under the View job rule. |
| `GET /Collections/Details/{runId:guid}` | Authenticated plus the View job rule; pages through the servers of one run. Another user's run is not found. |
| `GET` and `POST /Collections/Request` | `WindowsScriptRunner.JobOperator`; POST requires antiforgery and atomically queues one ReadOnly/DryRun job for each enabled server, or for each in one environment. |
| `GET /Reports/LocalHostInventory` | Authenticated; lists at most 100 typed reports and filters each through View typed report. |
| `GET /Reports/LocalHostInventory?JobId={jobId}` | Authenticated plus View typed report for that job. Unauthorized lookup is forbidden. |
| `GET /Reports/LocalHostInventory/Details/{reportId:guid}` | Authenticated plus View typed report for the report's job. |
| `GET /Reports/Patches` | `WindowsScriptRunner.ReportReader`; compares every enabled server with its patch baseline, with filters by result, environment, and owner. |
| `GET /Reports/Patches?handler=Csv` | `WindowsScriptRunner.ReportReader`; downloads the filtered patch report as CSV. |
| `GET /Scripts`, `GET /Audit`, `GET /Privacy` | Authenticated; placeholder pages without data. They are not in the navigation. |
| `GET /Approvals` | Approver policy; lists at most 100 `AwaitingApproval` jobs. |
| `GET /Approvals/Review/{jobId:guid}` | Approver policy plus Review and Decide resource requirements. |
| `POST /Approvals/Review/{jobId:guid}?handler=Approve` | Same review/decision authorization and ASP.NET Core antiforgery validation. |
| `POST /Approvals/Review/{jobId:guid}?handler=Reject` | Same review/decision authorization and ASP.NET Core antiforgery validation. |

`/health`, `/health/live`, `/health/ready`, and static assets are anonymous application surfaces; the
operator must explicitly verify these responses after IIS Windows Authentication is enabled. No route
uploads scripts, dispatches a worker directly, retrieves credentials, starts PowerShell, downloads raw
execution output, or supplies generic reporting. The Collections request accepts only an environment name; the servers come from the server list. The Jobs request remains browser-parameterless and
targets exactly the approved Worker host whose stable `Worker:NodeId` matches
`Automation:LocalHostInventory:ApprovedWorkerNodeId` (environment key
`Automation__LocalHostInventory__ApprovedWorkerNodeId`). It stores one `worker:<canonical-guid>`
target and does not target the IIS or browser machine. Missing, empty, or invalid configuration, or
a missing or disabled registered Worker, fails closed before writes; a legacy `local-worker` job is
not silently retargeted.
