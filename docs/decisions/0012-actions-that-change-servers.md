# ADR 0012: Actions that change servers

- Status: Accepted 2026-12-29. Nothing is built. The [first test](#testing) comes before any code and needs its own
  approval. Action 3 also waits for the [open point](#open-points) about how the servers get their updates today.
- Date: 2026-12-28

## Context

Everything that the Worker runs today only reads. The team wants automation: the Worker should do the work, not only
report what is left to do. This design adds three actions for the servers in the server list:

1. Start or restart a service.
2. Restart a server at a planned time and check that it came back.
3. Install security updates for Windows, restart if needed, and collect the inventory again.

[ADR 0011](0011-watch-one-service-and-start-another.md) stays as it is, and its automatic start is built first. That
start has no job, because nobody is there to approve it. ADR 0011 calls this an exception. The actions here use the job
workflow.

## Decision in short

1. **One way for all actions.** A person requests a run for one or more servers. The Worker does a trial run, a second
   person approves, the Worker makes the change and then checks the result.
2. **The server decides what is allowed.** Each action works only on servers where an administrator has registered it,
   and a service only if it is on that server's own list. The Worker's account becomes an administrator nowhere.
3. **At most once.** A change is never repeated automatically. If nobody can tell what happened, the result is
   *Not known*, never *Failed*, *Timed out* or *Cancelled*.
4. **Small steps.** Servers change one at a time until one server of the run has ended as *Done*, *Restarted* or
   *Installed*. After that, at most 5 servers of the run change at the same time, and the first failure stops the run.
5. **Off by default.** An action needs a Worker setting, a registered endpoint on the server and an approval.
6. **Proof first.** Actions 2 and 3 need Windows to let an account without administrator rights start a prepared task
   that runs with full rights. Microsoft's own documents contradict each other on this. A test on real servers comes
   before any code for them.

## How a run works

| Step | What happens |
| --- | --- |
| 1. Request | An operator or administrator chooses the action, for action 1 also the name of one service, up to 50 servers, a time window, the reason, and who acts if a server has a problem. This creates one job for each server |
| 2. Trial run | The Worker asks each server what the action would do there. This changes nothing. A server that does not answer or refuses is shown with the reason and is not part of the approval |
| 3. Approval | When every trial run has ended, one page shows the whole run: action, service, window, reason, and what will happen on each server. One decision covers all of them |
| 4. Change | From the start of the window the Worker asks a server again. It skips the server if it is no longer enabled in the server list or is outside the allowed domains, if there is no answer, if the server refuses now, if another action is running there, or if the action would now do something else than what was approved. Otherwise it saves *requested, result not known* with an audit event. SQL Server accepts this only while the run is approved, not stopped and inside its window. Only then does the Worker send the request, once |
| 5. Check | The Worker checks the result as described for each action, saves it, and goes on to the next server |

**Time window.** It starts at most 14 days after the request and is at most 12 hours long. Without a start time it opens
with the approval and lasts 4 hours. After its end no other server is started, and the approval has no effect any more.
A run that nobody approves ends by itself after 14 days. The database keeps UTC and compares with the SQL Server clock.
The portal shows local time.

**Approval.** The rule for jobs of *Medium* and higher risk applies: nobody approves their own request, and an
administrator is no exception. The packages set the risk, services to *Medium* and the other two to *High*. The approval
counts only for what the page showed. If a server, a trial result or the window has changed since then, it is refused.
Today the core code does not check, when a job starts, that somebody approved it. It will.

**Stopping.** Every operator, approver and administrator can stop a run at any time. After that nothing new is sent. A
change that was already sent is not interrupted. An installation that is running finishes, but no restart follows.

**What stops a run by itself.** The run goes on after *Done*, *Already running*, *Restarted*, *Installed*,
*Installed, restart still needed*, *Nothing to install* and *Skipped*. Every other result stops it, with the same effect
as a person who stops it. The rest needs a new run with a new approval.

**Roles.** No new role. Operators, report readers, approvers and administrators see all runs, because the person who
acts is often not the requester.

## What runs on each server

There is one new endpoint for changes. It uses Just Enough Administration (JEA) like the one in
[ADR 0010](0010-remote-server-inventory-and-patch-reports.md), but is separate from the inventory and watch endpoints,
which stay read-only. It is built the same way: signed module, only the Worker's service account may connect, no
language, no providers, refused on domain controllers and also on cluster nodes. Its temporary account is in the local
Users group and in one new, otherwise empty local group. Registration chooses what this server offers. Without a choice
it offers nothing.

| | Services | Server restart | Updates |
| --- | --- | --- | --- |
| Offered when registered with | A list of service names | A switch | A switch, only together with the restart |
| The group's rights | Read the state, list dependents, start and stop, on each listed service | Read and run the tasks *check* and *restart* | Read and run the task *install* as well |
| Input from the Worker | One name from the list | None | None |

Restart and updates also need the inventory endpoint on that server, because the Worker uses it for the check.

**Services.** The function takes a service name, unlike the functions in ADR 0010 and 0011. The name only selects an
entry from the list that registration wrote on the server. Windows checks the right on the service as a second lock.
Both can be changed only by an administrator of that server. Registration refuses Windows Remote Management, disabled
services, services that share their process, and services that others depend on. It adds one entry for its own group to
the rights of the service, and removal takes away only that entry. The entry is lost when a service is installed again;
the trial run shows this.

**Restart and updates.** The temporary account may neither install updates nor restart the server. So registration
creates fixed scheduled tasks that run as `SYSTEM`. The group may read and start them, and nothing more. They have no
timetable and accept no values. Each runs one signed script and writes a short result, with the time it began, that the
endpoint reads. Only administrators can change the script, the result and their folder. A result that began before the
request does not count, because Windows can report success without starting the task.

These scripts are the security boundary, because `SYSTEM` can do everything. They therefore refuse by themselves, also
when the Worker is taken over:

- a cluster node or a domain controller;
- a restart less than 1 hour after the last one, during an active session, or while Windows installs updates;
- every update that is not a security update for Windows from the server's own update source.

For the same reason registration of this endpoint checks more than today: that its own folder and the installed copy
can be changed only by administrators, and that the installed copy is still signed.

This endpoint is not registered on the servers of the Workers and the database, because a run would cut itself or
another one off. As a second check, the Worker refuses its own server and the database server before the trial run. They
are updated the way they are today.

## The three actions

Every action can also end in two other ways. *Skipped*: nothing was changed there, and the page shows why. *Not known*:
the request was saved and probably sent, but no clear result came in time, so the change may have happened.

### 1. Start or restart a service

*Start* starts a stopped service and leaves a running one alone. *Restart* stops a running service and starts it again.
If the service to restart is stopped by then, the server is skipped, because somebody may have stopped it on purpose.

The proof is that the service runs, and after a restart that its process has a new creation time.

| Result | Meaning |
| --- | --- |
| Done | The service was started or restarted and runs |
| Already running | *Start* had nothing to do |
| Down | The service did not start. Somebody has to act |
| Not changed | Windows refused before anything happened |
| Not known | The service was still stopping or starting when the time ran out, or the connection broke. **It may be down** |

### 2. Restart a server

The trial run shows the last start, whether a restart is pending, and how many people are signed in. An active session
stops the restart. A disconnected one does not, and its unsaved work is lost. The last start comes from the inventory
endpoint, so a server without one is left out.

After the request a broken connection is normal. The Worker asks the inventory endpoint once a minute until the server
answers with a start time at least 30 minutes later than before, for at most 30 minutes. A smaller difference can come
from a clock correction and does not count.

| Result | Meaning |
| --- | --- |
| Restarted | The server answers, has a later start time, and no restart is pending |
| Restarted, restart still pending | It came back, but Windows asks for another restart |
| Not restarted | After 30 minutes the server still answers with the old start time |
| Did not come back | No answer after 30 minutes. Somebody has to look at the server |

"Came back" means that Windows answers. The first version does not check the applications on the server.

### 3. Install updates

The trial run lets the server search its own update source: Windows Update or an internal update server (WSUS). It shows
the KB numbers that are offered, the free disk space and whether Windows installs updates there on its own. A server that
does that, has less than 20 GB free, or already waits for a restart is left out. The waiting restart is done first, with
action 2. The approver sees the exact list for each server.

The task *install* installs only what the last search found, and the Worker starts it only if that is the approved list,
compared by the ID and revision that Windows gives each update. If Microsoft has replaced an update since then, the
server is skipped and needs a new run.

An installation takes minutes to hours, so the Worker starts it and asks for the state once a minute, for at most 3
hours. No installation starts in the last hour of the window, so that the restart normally still fits. If a restart is
needed, it follows as in action 2 and can end the same way, for example as *Did not come back*. It does not start after
the end of the window.

| Result | Meaning |
| --- | --- |
| Installed | Windows lists every approved update as installed, after the restart if one was needed, and no restart is pending. That it is no longer offered is no proof, because a newer update may have replaced it. A new inventory is collected |
| Installed, restart still needed | The window ended, the run was stopped, somebody was signed in, or the last restart was less than 1 hour ago. A new run of action 2 restarts the server |
| Nothing to install | The source offers no security update for Windows |
| Failed | Windows reported an error, or took the update back during the restart. The result shows its code |

The patch report stays the measure for *Current* and *Behind*. A server with the result *Installed* or *Nothing to
install* can still be *Behind*, for example when WSUS has not approved the newest update, or when Microsoft released
another one in the meantime.

**The application cannot undo a restart or an installed update.** An administrator can often remove an update by hand,
but an interrupted installation can leave a server that needs repair by hand. That is why a request names who acts. The
application sends no messages, so this person has to watch the page of the run.

Windows Server 2016 is left out of this action. It needs a second update for the installer itself, and its
[extended support ends on 2027-01-12](https://learn.microsoft.com/en-us/lifecycle/products/windows-server-2016).

## What changes in the application

The job workflow already has a trial run (*DryRun*), an approval, a change and a check. Only automated tests have ever
used the path to a change, and these parts are missing:

- a page to request a run, and pages for the list of runs and for one run;
- the typed result of a trial run. Today an approver sees only that one took place;
- the steps from the trial run to the approval, and from the approval to the queue;
- one decision for a whole run, a time window, the limits and the stop button. Today's approval page decides about
  single jobs, so it must refuse the jobs of a run;
- one trial run or change at a time for each server, enforced by the database;
- the result *Skipped* for a job that a Worker has already taken. Today such a job can only start its change or go back
  to the queue;
- the result *Not known*. Today such a job ends as *Timed out* or *Cancelled*, which hides that something may have
  changed;
- a separate limit for how many changes a Worker runs at the same time, so that a waiting restart does not hold back the
  nightly collection;
- a collection of one chosen server, which action 3 needs at the end. Today a request covers all enabled servers or one
  environment.

Two tables are added: one for the runs, and one with a row for each server and its typed results. Each action is a
reviewed, hash-pinned package like the inventory. Answers go through a strict parser, and raw output is never stored.

If a Worker stops in the middle, or cannot reach the database for about 2 minutes, a task on the server
goes on. The restart of a service runs inside the connection and may end after the stop, so the service can be down. The
result stays *Not known*. A person has to look at the server, or a new run shows its state. If saving *requested* fails,
nothing is sent.

**Settings.** Each action has its own Worker setting, `false` by default. The limits are fixed in code.

**Audit.** Events record the request, the decision, a stop, and for each server the change with the approver and the
result. As for ADR 0011, the portal has no audit page yet, but the page of a run shows who did what and when.

**Retention.** The setting that deletes old collections does not touch action runs.

## Threats

| Threat | Limit |
| --- | --- |
| The Worker host is compromised | **This is the main new risk.** The servers cannot see an approval. On every server where this is registered, and on all of them at once, the attacker can restart the listed services as often as they like or keep them down, restart the server up to once an hour while nobody has an active session, and install the security updates that its source offers. The endpoint does not let them run their own commands, choose another service, or install other software |
| Somebody finds a way out of the endpoint's functions | Treat it as a takeover of that server, as in ADR 0011. The functions take no input except the one name |
| The portal or database is compromised | A request and an approval can be faked. The effect is the same as above, but only for servers inside the Worker's own list of allowed domains |
| A target server is compromised | It can report a false result, and so let its run go on to the other approved servers or stop it. The answer is parsed strictly and cannot add a server or an action |
| The update source is compromised | Treat it as a takeover of every server that installs from it. Windows checks signatures, but known attacks misuse programs that Microsoft signed. With this design, one mistaken approval or a compromised Worker is enough to install such an update |
| One person has two accounts | They could approve their own request. The application compares accounts, not people |
| A restored database brings back approved runs | The restore instructions must say: stop all open runs before the Workers start |

The largest protection is therefore what is registered on each server. A server that must never restart unexpectedly
does not get the restart switch.

## Rejected alternatives

- **The Worker's account as an administrator on the servers.** One compromised Worker would control all of them.
- **An endpoint whose temporary account is an administrator.** Any mistake in a function would give full control.
- **Approving each server.** With 50 servers nobody reads the pages any more.
- **One job for the whole run.** It has one result and one time limit for all servers.
- **A switch for each server in the portal.** The server already decides, and a compromised portal could set the switch.
- **An approval that the server itself can verify.** Only this would stop a compromised Worker. It needs a signing key
  for each approver and is too much for the first version.
- **Another product for updates.** WSUS with deadlines, Configuration Manager or Azure Update Manager install updates,
  and are supported by Microsoft. They are the better choice if one of them already works here. What this design adds is
  the approval of exact updates for named servers, with the audit and the report in one place.

## Not in the first version

- Runs that repeat by themselves, for example every month. One approval would then cover updates that nobody has seen.
  This is the step to full automation and needs its own decision after action 3 has proven itself.
- Checking services and applications after a restart.
- Domain controllers and clusters, including Exchange servers in a database availability group. They need their own order
  of steps. For clusters Windows has
  [Cluster-Aware Updating](https://learn.microsoft.com/en-us/windows-server/failover-clustering/cluster-aware-updating).
- Removing updates, drivers, feature updates, and updates for SQL Server or other products.

## Pull requests

1. **This design.** Documents only.
2. **Services, trial run.** Endpoint, request, trial run, pages for runs. It cannot change anything.
3. **Services, change.** Approval of a run, window, limits, stop, change and check. Own security review.
4. **Server restart.** Tasks, trial run, change and check. Own security review.
5. **Updates.** The same for the installation. Own security review.

Each one is tested in the test domain before the next one starts, and corrects the sentences that it makes untrue. For
number 3 these are above all the ones in `security.md`, `README.md` and ADR 0010 that say the packages only read.

## Testing

**First test, before number 2.** A temporary service, group, endpoint and tasks on two servers, removed afterwards, as
for ADR 0011. The updates that point 6 installs stay. The Worker's own service account must be the caller. It has to
show:

1. With the four rights the temporary account can restart the listed service. It cannot change it, and the group's right
   opens no other service.
2. The function accepts a listed name, and refuses another name, a pattern and a second value.
3. The temporary account can start a `SYSTEM` task because of the group's right. It cannot change the task, its script or
   its result, and cannot pass a value to it. Another ordinary account can do none of this.
4. The task goes on when the connection or the Worker ends. The test also shows what is left of a service restart when
   the connection ends after the stop.
5. A restart through the task works, is refused during an active session and while updates are installed, and gives a
   later start time.
6. The `SYSTEM` script can search the server's own source, tell security updates for Windows from other ones, install
   them, and see after the restart that they are installed.

Point 3 is the one in doubt. One Microsoft document
[describes exactly this](https://learn.microsoft.com/en-us/windows/win32/secauthz/elevated-task-model), another one says
that Windows [refuses it](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-tsch/77f2250d-500a-40ee-be18-c82f7079c4f0).

If a point fails, the actions that need it are not built this way and need a new decision: points 1 and 2 for action 1,
points 3 to 5 for actions 2 and 3, point 6 for action 3.

**Automated tests** cover the parsers, the approval rules, the window, the limits, two Workers at the same moment on SQL
Server, a Worker that stops at each step, and which users may open and use the pages.

**In the test domain**, each action adds: a normal run, a run that is stopped, a server that is off, a server that does
not come back, a Worker that stops in the middle, two Workers, a skipped server, and an approval of one's own request.
The test domain has only Windows Server 2022. Every other version in use is tested before an action is turned on there.

## Open points

The design was accepted on 2026-12-29 with these answers. The first question is still open and has to be answered before
number 5.

| Question | Answer |
| --- | --- |
| How do the servers get their updates today, and does a tool already install them? | **Open.** If WSUS or Configuration Manager already installs them on a schedule, action 3 is not needed, and actions 1 and 2 are enough |
| Is the main new risk acceptable: whoever takes over the Worker's server can restart the registered services and servers, and install updates there, without approval? | Yes for the test domain. Decide again for production, starting with a few servers that may restart at any time |
| Are the limits right: 50 servers in a run, one at a time until one has worked, then 5, a stop at the first failure? For 800 servers each round of updates needs at least 16 runs and 16 approvals. If one server takes an hour, a run of 50 takes about 11 hours. If 1 server in 100 fails, about 4 of 10 such runs stop early | Yes to start with. They can change later in a reviewed pull request |
| May a server restart while somebody has a disconnected session? | Yes. The trial run shows how many there are |
| May the first test run on the two servers in the test domain? It restarts both and installs updates on one | Not approved yet. It needs its own approval, with the exact list of changes |
