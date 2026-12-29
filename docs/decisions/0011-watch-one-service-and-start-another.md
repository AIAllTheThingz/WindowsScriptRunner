# ADR 0011: Watch a service on one server and start it on a second one

- Status: Accepted 2026-12-26. The
  [first test](../validation-report.md#first-test-for-starting-a-service-on-a-second-server)
  supports the design, with one corrected statement about what Windows refuses. Number 2, the watching,
  is [built](../validation-report.md#service-watch-without-a-real-server) and off by default; it has not run in the test domain.
  Number 3 is not written. Each installation in the test domain needs its own approval.
- Date: 2026-12-26

## Context

Until now the application only reads from servers ([ADR 0010](0010-remote-server-inventory-and-patch-reports.md)). The
team wants to try the next step in the test domain: the Worker watches a service on one server, and when that service
starts, the Worker starts a service on a second server. This would be the first time that the application changes a
server.

The design covers one harmless dummy service. It will be installed on the two servers that were new in the
[pilot](../validation-report.md#pilot-with-10-listed-servers-in-a-test-domain). A real service, a second rule or any
other action needs a new decision.

## Decision in short

1. **One rule.** It names two servers from the server list: the *watched server* and the *second server*. The service
   name is fixed in reviewed code. Nobody can type it, and no setting or database value can change it.
2. **Watch.** About once a minute the Worker asks the watched server whether the service runs and when its process was
   created. This only reads, but each check leaves entries in the Security log of that server.
3. **Start.** When the Worker sees a new start, it starts the service on the second server, at most once for each
   start that it sees. It cannot stop or change a service, or start another one.
4. **Approval by a second person.** One person saves the rule and another approves it. One approval covers 10 starts.
5. **Off by default.** A start needs a Worker setting, a registered endpoint on each server, a saved rule and an
   approval. Without any one of them nothing is started.
6. **Proof first.** The design depends on Windows allowing the start without administrator rights. A short test on the
   two servers showed that before any product code was written.

## What counts as a start

The service is running, and its process has another creation time than the last one the Worker saved. The Worker only
checks whether the two values are equal and never compares them with a clock, so the time on the watched server does
not matter.

| Situation | Result |
| --- | --- |
| The service starts between two checks | One start |
| It stops and starts again between two checks, once or several times | One start |
| It starts and stops again between two checks | Not seen |
| The first good answer after the rule is saved or approved | No start, also when the service was started after the approval. This answer is only the starting point |
| The watched server restarts | No start. The dummy service starts only by hand, and that next start counts |
| The server does not answer, or its answer is incomplete or invalid | No start. The next check tries again |
| A new start is seen, but the last good answer is more than 10 minutes old | Recorded as *too late*. Nothing is started, because an action hours later would surprise people |

## What runs on each server

**The dummy service.** One script installs and removes it. It uses the compiler that is part of Windows to build a
service that does nothing, so there is nothing to download. The service runs as `LocalService` in its own process,
starts only by hand, depends on no other service and is not restarted by Windows after a crash. The script refuses
domain controllers and a service with that name that it did not create.

**Two new endpoints.** They use Just Enough Administration (JEA) like the inventory endpoint, but are separate from
it, because that one is documented as read-only and goes to every collected server. Each has one function without
parameters, accepts only the Worker's service account, has no language and no providers, and is refused on domain
controllers. The function runs under a temporary account that exists only during the call. For that time Windows
treats it as a member of the groups below.

| | Watched server | Second server |
| --- | --- | --- |
| Function | Returns the state and the creation time of the process | Starts the service if it is stopped, waits up to 10 seconds until it runs, and returns the result |
| Temporary account is in | The local Users group | The local Users group and one new local group that has no other members |
| Rights on the service | None added. A new service already lets the temporary account read its state | Read the state, start |

The limit on the second server is set by Windows, not only by our code: the group may start this one service, and may
not stop it, change it or change its rights. The group's right opens no other service.

Windows itself opens some of its services, such as Windows Update, to ordinary accounts on a server. The temporary
account is no exception: in the first test it could also start 73 other services and drivers and stop 13. The endpoint
has no function for that.

Registration refuses a service that depends on others or shares its process, and a group that has members. It checks
the rights each time, because they are lost when the service is installed again. Unregistering removes them.

## How the Worker watches

A background service in the Worker runs a reviewed, hash-pinned script once a minute through the existing PowerShell
boundary, with a limit of 30 seconds. Before each contact it checks that the server is in the list, enabled and inside
`AllowedDomainSuffixes`. The answer goes through a strict parser like every other answer, and must name the requested
server and the service.

A check is not a job. As collection jobs, the checks would write about 21,600 rows a day, fill the job list and wait
behind the nightly run. This is the first reviewed script that runs without a job.

The rule is one row in a new `ServiceWatch` table that cannot hold a second one. It holds the two servers, who saved
and approved the rule, the starts left, the last creation time, the last start and its result, and two times in SQL
Server time: the last check and the last good answer. A check without a good answer updates only the last check and
its result.

The Worker reads the row before it asks the watched server, and SQL Server accepts the answer only if the row has not
changed since then. Otherwise the Worker throws the answer away. So two Workers cannot use the same start, and a late
answer cannot look like a new one.

## How the Worker starts the service

1. It checks that the rule is approved for this version of the start script, the second server is enabled and inside
   `AllowedDomainSuffixes`, and the start is not too late. If not, it saves the new start with the reason and an audit
   event, starts nothing, and never comes back to this start.
2. It saves the new start, *requested, result not known* and an audit event together. This uses up one of the 10
   starts, whatever the result will be.
3. Only then does it call the second server, once, with a second hash-pinned script and a limit of 90 seconds.
4. It saves the result and a second audit event together, also when the row was changed during the call. If the row no
   longer shows this start, it writes only the audit event.

In this order a start can be lost, for example when the Worker stops between steps 2 and 3, but it cannot happen
twice. There is no automatic retry. The next start of the watched service is the next try.

| Result | Meaning |
| --- | --- |
| Started | The service was stopped and now runs |
| Already running | Nothing changed. This is a success |
| Not started | Windows refused, or the service stopped again at once |
| Not reachable, access denied or endpoint not registered | Nothing was sent |
| Not known | The connection broke, the time ran out, the answer was invalid, the service was still starting after 10 seconds, or the Worker stopped before it saved a result. The service may be running |

## Rule and approval

- An administrator chooses the two servers. They must be different.
- An approver or administrator approves the rule, but not the person who saved it last. The core code of the
  application checks this, not only the page. It is the same rule as for jobs of *Medium* risk.
- The approval counts only for the rule that the page showed. If the rule was changed since then, it is refused. The
  Worker's checks are not such a change.
- Approved means on. There is no second switch. Every approver and administrator can turn the rule off, at any time.
  This removes the approval, and the rule then only watches; the Worker setting stops the watching too. A start that
  is already on its way still happens.
- A changed rule loses its approval. So does a rule that has used its 10 starts, and a rule whose start script was
  replaced by a new version.
- Watching alone needs no approval, because it changes nothing.

**Why the start is not a job.** In the job workflow a person approves one job after its dry run. An automatic start
has nobody there to do that. The Worker would have to approve its own requests, which looks like an approval and is
none. The approval therefore belongs to the rule. The rule's page shows the last start, and every start is in the
audit events, but not in the job list. The portal has no audit page yet, so earlier starts can be read only in SQL
Server. The job workflow stays as it is. This is an exception for this one service and not a pattern for later
actions.

**Dry run.** Between the second and the third pull request the rule only watches. It records each start that it sees
and changes nothing.

**Audit.** Events record a saved rule, an approval, turning off, each start that was seen with the decision, and each
result. The actor of the Worker's events is `system:service-watch`. The events of a start also name the approver. A
check without a new start writes no event.

**Pages.** Administrators choose the servers on an administration page, which also shows the last check and the last
start. Approvers and administrators get a page that shows the exact rule, the last check, the last start and its
result, and why nothing can happen, for example because the Worker has not checked for 5 minutes.

**Settings.** One new Worker setting, `Automation:RemoteServerInventory:WatchService`, is `false` by default. It has
no effect while the inventory package is disabled. The interval and the limits are fixed in code.

## Threats

| Threat | Limit |
| --- | --- |
| The Worker host is compromised | **This is a new risk.** The attacker can start this one service on the second server at any time, without the rule or the approval, because the server cannot see them. They cannot stop it, start another service or run commands, because the endpoint has only the one function. Today they can only read |
| Somebody finds a way out of the endpoint's one function | Windows still refuses to stop or change this service. But the temporary account can use the services that Windows opens to ordinary accounts, and it holds the right to act for a client (`SeImpersonatePrivilege`), which known attacks use to take over a server. Treat a way out as a takeover of that server. The function therefore takes no input, and number 3 gets its own security review |
| The portal or database is compromised | A rule and an approval can be faked. The Worker still connects only to its allowed domains, and only a server with the start endpoint can be told to start this one service |
| The watched server is compromised | It can report starts that did not happen. After 10 starts the rule turns itself off |
| The second server is compromised | It can report a false result. The answer is parsed strictly and leads to nothing else |
| Somebody changes the function on a server | Only administrators of that server can. Registration checks who signed it and has no switch to skip this. The approval covers the script on the Worker, not the function on the server |
| A restored database brings back an old approval | The restore instructions must say: turn the rule off before the Workers start |

## Rejected alternatives

- **An administrator account on the second server.** One compromised Worker would control the whole server.
- **Starting the service over the network without an endpoint.** Since 2017 Windows allows that [only to local
  administrators](https://support.microsoft.com/en-us/topic/block-remote-callers-who-are-not-local-administrators-from-starting-stopping-services-c5f77f8e-09e6-57e6-72d1-2c4423627a24).
  The registry exception weakens the server.
- **Comparing only *running* and *stopped*.** A quick restart between two checks would be missed.
- **Reading the event log.** A Windows computer that was checked had no events for started services.
- **An approval by a person for each start.** That is safe, but then the start is not automatic.
- **An action when the second service is found stopped.** The Worker would work against an administrator who stopped
  it on purpose.

## Pull requests

1. **This design.** Documents only.
2. **Watching.** Dummy service, read endpoint, script, parser, table, administration page, audit. It cannot start
   anything.
3. **Starting.** Start endpoint, script, approval page, limits, audit. It gets its own security review.

Number 2 and number 3 each correct the sentences that they make untrue. For number 3 these are above all the ones in
`security.md` and in ADR 0010 which say that a compromised Worker can only read.

## Testing

**First test, before number 2.** It ran on 2026-12-26 with a temporary service and endpoint on the two servers, which
were removed afterwards. It had to show these points, and
[did](../validation-report.md#first-test-for-starting-a-service-on-a-second-server):

1. The temporary account is not an administrator and can start the service with only the two rights.
2. The right given to the empty group reaches that account.
3. The account can read the state and the creation time of the process.
4. The creation time stays the same between readings and after a clock correction.
5. Windows itself refuses to let that account stop or change the service, or start it without the group's right, and
   the group's right opens no other service. A temporary function in the endpoint tried this, because the endpoint
   alone already hides other commands.

Point 5 first said that Windows refuses to start any other service. The test showed that this is wrong, because
Windows opens some of its own services to ordinary accounts. The corrected wording was accepted on the same day.

If a later test disproves point 1, 2 or 5, the start is not built this way. If it disproves point 3 or 4, neither the
watching nor the start is. An administrator account or a weaker Windows setting is not a way around it.

**Automated tests** cover the parsers, what counts as a start, the approval rules, the limits, two Workers at the same
moment on SQL Server, and which users may open and change the pages.

**In the test domain**, number 2 watches for at least one day, including a nightly run, a quick restart of the
service, a restart of the server and a stopped Worker. Number 3 repeats points 1, 2 and 5 with the Worker's service
account, because the first test connected as a domain administrator. It adds: a normal start, a service that already
runs or is disabled, a server that is off, a Worker that stops in the middle, a start that is too late, the eleventh
start, turning off, and an approval of one's own rule. Two Workers have not run there yet.

## Open points

The design was accepted on 2026-12-26 with these answers. Nothing is open before number 2.

| Question | Answer |
| --- | --- |
| May the automatic start be outside the job list, with its own page and its own audit events? The page shows only the last start | Yes |
| After number 3, a compromised Worker host can start this one dummy service without the rule. Is that acceptable? | Yes, for the dummy service only. Decide again before a real service |
| Are these limits right: no start after more than 10 minutes without a good answer, no retry, a new approval after 10 starts? | Yes. They can change later in a reviewed pull request |
| May the first test run on the two servers? It installs a temporary service, endpoint and local group, moves the clock of the watched server by one minute and back, restarts Windows Remote Management twice for a moment and removes everything again | Yes. It ran on 2026-12-26 |
| The temporary account can also start or stop services that Windows opens to ordinary accounts. Does the design stay? | Yes, with the corrected wording of point 5 |
| Are there two portal accounts: an administrator who saves the rule, and another approver or administrator who approves it? The application compares accounts, not people | Needed for number 3. One person may use both, but only in the test domain |
