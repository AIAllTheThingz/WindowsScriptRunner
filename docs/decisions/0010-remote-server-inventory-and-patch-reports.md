# ADR 0010: Server inventory and patch-level reports from remote servers

- Status: Accepted 2026-12-21. All four parts are built. In a test domain, collection passed on 2026-12-24, the nightly schedule on 2026-12-25 and the pilot on 2026-12-26; data retention has not run there. On the one server watched under [ADR 0011](0011-watch-one-service-and-start-another.md), the gMSA can also call the read-only function `Get-WsrWatchedService` through a separate endpoint; this document describes only the inventory endpoint.
- Date: 2026-12-21

## Context

The team needs an inventory of about 800 Windows servers and a report of which ones are behind on
patches. When this was written, the only package read the Worker's own host, and `security.md` promised that no
remoting, credential retrieval or secret injection exists. This design adds one read-only remote
collection and nothing else.

## Decision in short

1. The Worker service signs in to servers as its own **group managed service account (gMSA)**. The
   application never stores, reads, prompts for or passes on a password.
2. Each server exposes one **Just Enough Administration (JEA) endpoint** with one read-only function.
   The gMSA can call that function and nothing else, and is not an administrator there.
3. Each server is collected by **its own job**, grouped into a collection run. The existing queue,
   leases, retries, audit and typed reports are reused.
4. Patch level is the server's **Windows build and update revision** compared with a baseline that an
   administrator approves each month.

## Credentials

| Question | Answer |
| --- | --- |
| What identity connects? | The Worker's gMSA. The Worker installer already accepts one. |
| Who knows the password? | Nobody. Active Directory creates and rotates it, and only the Worker hosts may use it. |
| What does our database hold? | No credential. `CredentialReference` stays unused by this feature. |
| How does it sign in? | Kerberos only, to a fully qualified name. No NTLM, CredSSP, TrustedHosts, IP addresses or delegation. The gMSA is marked as not delegable. |
| What can it do on a server? | Call `Get-WsrServerInventory` through the JEA endpoint. It is in no administrators group. |
| What if the Worker host is compromised? | The attacker can read the same inventory facts from the listed servers. They cannot run commands on them. |
| What if the portal or database is compromised? | They cannot send the Worker to any host: the Worker checks every name against domain suffixes in its own protected configuration. |

Rejected alternatives:

- **A domain account with a stored password.** It needs a vault, injection and rotation, and leaks more.
- **A gMSA that is a local administrator on every server.** It is simpler to deploy, but one
  compromised Worker would then control all 800 servers.
- **An agent on every server.** It is more software to install, patch and secure.

Servers outside the Worker's Active Directory trust, such as a DMZ or workgroup, are **not supported
in the first version**. The later answer is a second Worker with its own gMSA in that domain, not a
stored password.

## What runs on each server

- One signed module and one JEA session configuration, deployed by Group Policy or the existing
  configuration tool. This repository supplies the files, a register script and an unregister script.
- Only the gMSA may connect. The session has no language, no providers and one visible function.
- It runs as a temporary virtual account placed in the local **Users** group, not Administrators
  (`RunAsVirtualAccountGroups`). If a fact cannot be read that way, it is dropped rather than
  raising the privilege.
- Domain controllers are excluded from the first version, because a misconfigured JEA virtual account
  is a Domain Admin there.
- It needs WinRM on port 5985 from the Worker hosts only. Kerberos encrypts the traffic.

The function takes no parameters and returns one JSON document of at most 8 KiB: computer name, OS
name and edition, build and update revision (UBR), last installed update date, last start time and
whether a restart is pending. It collects no users, software, processes or network details.

## What changes in the application

**Server list.** A new `Servers` table: fully qualified name, environment, owner, enabled flag.
Administrators add servers by hand or import a CSV file; every change is audited. Reading from
Active Directory can come later.

**Collection.** A new reviewed, hash-pinned package, `windows.remote-server-inventory`, stays
ReadOnly and DryRun-only. Its script gets one allowlisted argument, the server name, and calls the
JEA endpoint. An operator requests a run for all enabled servers or for one environment. That creates
one job per server in a single transaction, all with the same `CollectionRunId`.

- One unreachable server fails alone and is reported as *unreachable*, separately from *access denied*,
  *invalid answer* and *endpoint not registered*. The test domain showed that Windows answers *access denied*
  for a missing endpoint, unless the account may use WinRM there.
- Each server gets a 60-second limit. At 16 jobs at once and an assumed 10 seconds each, 800 servers
  take about 9 minutes. In the test domain one server took about 2 seconds; 16 at once is not measured yet.
- A server cannot have two open collection jobs.

**Untrusted answers.** A server may be compromised, so its answer goes through the same strict parser
rules as today: size limit, exact fields, no duplicates, bounded text. The answered name must match
the requested server.

**Patch report.** A new `PatchBaselines` table holds, per Windows build, the lowest acceptable
revision and its release date. The Worker or an administrator updates it. Each server is shown as:

| Result | Meaning |
| --- | --- |
| Current | Revision is at or above the baseline |
| Behind | Revision is below the baseline; shows how many days since that baseline was released |
| Unknown build | No baseline exists for this build |
| No recent data | The last successful answer is older than 7 days, or there is none |

The report shows totals, filters by result, environment and owner, and offers a CSV download with
formula-injection protection. A pending restart is shown beside the result, because the revision does
not change until the restart.

This works for Windows Server 2016 and later, where updates are cumulative. Older versions appear as
*Unknown build*. The report shows the Windows patch level only, not SQL Server or other products.

**Automatic baselines.** Added on 2026-12-25, because entering the baselines by hand each month was not acceptable. When a
Worker setting is on, the Worker reads Microsoft's public security update feed (`api.msrc.microsoft.com`) once a day and
sets the baseline of each Windows Server build in it. This is the application's only internet connection. It is off by default.

- The baseline is the newest security update of the build in this month's and last month's documents, also when
  Microsoft released it outside Patch Tuesday. Its release date is the day on which most of its fixes were published.
- Builds that the feed does not list keep their baseline. A change by hand to a listed build is replaced within a day.
- Hotpatches are not used as a baseline. A server that gets hotpatches instead of the full monthly update is therefore
  shown as *Behind* until it installs a full update.
- If the feed cannot be read or has an unexpected form, no baseline changes, the Worker logs a warning and tries again
  in an hour.
- Rejected: using the highest revision found on the team's own servers. It needs no internet, but shows every server as
  *Current* when nobody has installed the update.

**Nightly schedule.** A Worker setting holds the local start time; empty, the default, means no nightly
run. The approved time is 02:00 Central Time, for all enabled servers. The Worker checks once a minute with the SQL
Server clock and uses the same request as an operator, so servers with an open collection are left out. The start time was
in UTC until 2026-12-24. It changed because the team works in Central Time and the run moved by an hour twice a year.

- A night has one run, whatever the number of Workers. The run identifier is made from the local date, and the audit event
  of a run has the same identifier. Its primary key refuses a second run in the transaction that would
  create the jobs. No table or migration was added for this.
- A run may start up to 4 hours late, for example after a Worker was down. Later than that, the night is skipped.
  Turning the schedule on at midday therefore starts nothing until the next night.
- The requester and the audit actor are `system:server-collection-schedule`.
- The database keeps UTC, because Workers compare stored times. Only the start time, the portal and the CSV download are local.

**Data retention.** A second Worker setting holds the number of days; 0, the default, keeps everything. The
approved value is 90. Each Worker deletes at most 200 collections with their jobs a minute, counted in whole
UTC days from the time the job finished.

- These always stay: open jobs, the latest successful collection of each server, which the patch report reads, the
  latest attempt of each server, servers, baselines, audit events, and all Local Host Inventory data.
- Each batch is one transaction with one audit event that holds counts only. If two Workers pick the same batch, one
  changes nothing and tries again a minute later.
- An old run then shows only the servers whose latest result it still holds.

**Access.** The existing groups apply: administrators manage servers and baselines, operators start
collections, and report readers, approvers and administrators see results. Only the last three see nightly runs.

## Pull requests

1. Server list: table, administration page, CSV import, audit.
2. Collection: JEA files, package, strict parser, typed report, run request and progress page.
3. Patch report: baselines, report page, CSV download.
4. Nightly schedule and data retention.

Each one keeps the Windows checks green. Number 2 updates `security.md`, because it changes a promise
made there, and gets its own security review.

## Testing

- Parser, access rules, server-name checks, baseline comparison and the 800-server run are covered by
  automated tests that need no remote server.
- Real Kerberos, gMSA and JEA behavior needs a small Active Directory lab: a domain controller, one
  Worker host and two member servers. The development computer is not in a domain, so it cannot prove
  this. It is tested there first, then in a pilot of about 10 servers. Collection stays off by default.

## Open points

The credential approach, a gMSA with a JEA endpoint on each server, is approved. The other points were answered on
2026-12-25. Still open: which forests trust the Worker's forest. The pilot used the test
domain instead of production servers and [passed on 2026-12-26](../validation-report.md#pilot-with-10-listed-servers-in-a-test-domain).

| Question | Answer |
| --- | --- |
| Are all 800 servers in one Active Directory forest, or in trusted ones? Any DMZ or workgroup servers? | No, there are several forests, one of them a DMZ. The pilot covers the Worker's forest only. A forest that trusts it should work with the same Worker, which is not tested. Others need their own installation, because any Worker that shares a database may take any server's job |
| Can Group Policy or another tool put the JEA files on every server? | Yes |
| Are any servers older than Windows Server 2016? | Yes. They are left out of the server list. Their security updates have ended, so there is no baseline to compare with |
| Is entering the baseline by hand each month acceptable? | No. The Worker can read the baselines from Microsoft's update feed; see *Automatic baselines* |
| Is there a test domain, or should one be built? | Yes, since 2026-12-23. Collection passed there on 2026-12-24 |
