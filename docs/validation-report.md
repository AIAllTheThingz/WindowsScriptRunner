# Validation report

The newest entries come first, followed by the history by phase. Each entry describes the repository on its own
date and is not updated later. Undated entries are from 2026-07-28. Unless otherwise noted, commands ran from
the repository root.

## Service watch without a real server

Validation date: 2026-12-28, America/Chicago. Source: the change that adds the watching part of
[ADR 0011](decisions/0011-watch-one-service-and-start-another.md#pull-requests), on top of `main` at `b2c26b7`, on a development
computer with Windows 11, SQL Server and PowerShell 7. It was not installed in the test domain, and no real service or endpoint
was used.

| Check | Result |
| --- | --- |
| Release build, format, and model changes without a migration | No warnings or errors; nothing to format; none |
| .NET tests | 1,064 passed, 0 failed, 0 skipped: 586 unit, 151 security, 135 PowerShell, 90 SQL Server, 99 Worker and 3 integration |
| Pester tests | 136 passed, 0 failed. 15 were skipped; they need elevation or a disposable CI machine |
| Portal and two Workers started by hand with a temporary database, and a rule for two invented server names | The rule was saved in the portal. Both Workers ran the reviewed script about once a minute for three minutes, and the page showed *Not reachable*. The rule was one audit event; the checks wrote no job and no event |
| The page in a browser | Shows the rule, the last check and both servers |
| Session configuration of the inventory endpoint, generated before and after the change | The same, byte for byte |

A review of the change found these problems, which were corrected before the numbers above:

- A Worker that never gets an answer could keep a second Worker from ever recording one.
- A check that hangs left its session open on the watched server for up to two hours.
- After SQL Server's clock was set back to before the last certain answer, a start that is too late could count as in time. A smaller
  step back during an outage still cannot be seen.
- Two Workers could end up checking at the same moment every time, so that one answer was always thrown away.
- PowerShell that does not start on the Worker was only logged, and the page kept showing the last result.

Not run: the dummy service, the signed endpoint, Kerberos and an answer from a real server; a start seen by a real Worker; the
migration on the SQL Server of the test domain; the Worker as an installed service with this setting; any Windows Server
version. Windows CI has not run on this change yet.

## First test for starting a service on a second server

Validation date: 2026-12-26, America/Chicago. This is the first test from
[ADR 0011](decisions/0011-watch-one-service-and-start-another.md#testing), on the two new servers of the
[pilot](#pilot-with-10-listed-servers-in-a-test-domain), both Windows Server 2022. It used temporary scripts that are not in the
repository: a service that does nothing, an empty local group, and an endpoint that runs as a temporary account in the local Users
group and that group. No product code was tested.

| Check | Result |
| --- | --- |
| The temporary account | Not an administrator, and the Administrators group is not in its sign-in. It has the Users group, the empty group and the general groups for a service |
| Start without the group's right | Refused by Windows (error 5), before the right was given and after it was taken away |
| Start with only two rights for the empty group, read the state and start | Started, and running less than 0.1 seconds later. A second try reported that it already runs (error 1056) |
| Read the state and the creation time of the process | Works with the rights that a new service has, and also with only the right to read the state |
| Same process, read again and again for about 15 seconds | Same creation time |
| Clock of the watched server one minute ahead, moved back, and synchronized | Same creation time each time; another one after a restart of the service |
| Stop the running service, tried directly and through WMI | Refused: error 5 directly; access denied or a provider error through WMI. The service kept running |
| Permission to change the service or its rights, delete it or end its process | Refused (error 5) |
| Start three other running Windows services; permission to create a service | Refused (error 5) |
| Permission to start or stop each of the other 211 services and 358 drivers, without starting or stopping them | With the group's right, only the test service was added. With or without it, the account may start 73 others, 12 of them drivers, and stop 13 |
| After the removal | Service, group, endpoint and folders are gone; the lists of services, groups, endpoints, modules and profiles are the same as before; the clock is within a thousandth of a second of the domain |

Also seen:

- Windows opens those 73 and 13 itself, to general groups such as Authenticated Users or accounts that run as a service. ADR 0011
  first said that Windows refuses every other service. That sentence was corrected.
- The temporary account holds `SeImpersonatePrivilege`. The inventory endpoint uses the same kind of account, so this very likely
  applies there too; it was not checked there.
- Without the right to read the state, the Windows service query returns no service instead of an error. *No answer* must not be read
  as *stopped*.
- With `-Force`, `Register-PSSessionConfiguration` restarts Windows Remote Management by itself when the access list comes from the
  configuration file, also with `-NoServiceRestart`. This was read in its code. With the access list as a parameter and without
  `-Force` there was one restart for the installation and one for the removal on each server.

Not run: the Worker's service account as the caller (a domain administrator connected), a disabled service, a restart of a server,
readings hours apart, Windows Server versions other than 2022, a signed module, and a collection through the inventory endpoint
after the restarts.

## Pilot with 10 listed servers in a test domain

Validation dates: 2026-12-25 and 2026-12-26, America/Chicago. Source: the Worker from `main` at `f910954` and the portal at
`bf3c2d6`, in the [test domain](#server-collection-in-a-test-domain). This is the pilot of about 10 servers from
[ADR 0010](decisions/0010-remote-server-inventory-and-patch-reports.md). It ran in the test domain, not in production.

The server list had 10 entries: eight servers with the endpoint, two of them new, and two entries that fail on purpose, a domain
controller and an invented name. All servers run Windows Server 2022.

| Check | Result |
| --- | --- |
| Endpoint on the two new servers, from `main` at `13d2454`, with `-AllowUnsignedModule` | Registered on both; only the Worker's service account may connect; the module files are the same as in the repository |
| The two new servers imported from a CSV file | 2 added |
| Collection requested in the portal on 2026-12-25 | 8 collected; the domain controller and the invented name failed as planned; about 30 seconds |
| Nightly run on 2026-12-26 | Started once, at 02:00:33 Central Time; the same 8 collected and the same 2 failed; 16 seconds |
| Patch report after each of the two | 3 Current, 5 Behind, 2 No recent data |
| Worker from its upgrade on 2026-12-25 at 11:32 until 08:15 the next morning | No restart, no warnings or errors from the Worker in the Application log |

Also seen:

- On one new server, Windows refused the registration script as "not digitally signed" when it was started as a separate process. In a
  remote session the same script ran there both before that, with `-WhatIf`, and within half a minute after it. On the other new server
  the separate process worked. The [rehearsal](#rehearsal-of-the-current-version-in-a-test-domain) had the same message; the cause is
  still not known.
- Both new servers are copies of a virtual machine that had not been generalized, so they first had the same machine ID as the Worker's
  host. Sysprep gave them their own before the endpoint was installed.

Not run: data retention with real servers, a night on which the clock changes, more than one Worker, Windows Server versions other
than 2022, a server that waits for a restart, the signed module on the two new servers, the firewalls and Group Policy of a production
network, servers in another forest, and the portal at `f910954`.

## Patch baseline feed on an installed Worker in a test domain

Validation date: 2026-12-25, America/Chicago. Source: `main` at `f910954`, in the
[test domain](#server-collection-in-a-test-domain). The Worker host runs Windows Server 2022 and reaches the internet without a
proxy. The portal stayed at `bf3c2d6`.

| Check | Result |
| --- | --- |
| Worker installer with `-WhatIf` | `WhatIf`; the old Worker kept running |
| Worker upgraded to a new folder, with `UpdateBaselinesFromMicrosoft` set to `true` | `Applied` and verified; same service account |
| First reading of the feed | Saved about 10 seconds after the service started; 262 MB peak memory for the Worker process |
| Baselines in SQL Server | 14393.9784, 17763.9625 and 26100.34034 added; 20348 changed from the hand-set 6016 to 6019; all released 2026-12-10 |
| Audit | One event for each of the four, by `system:patch-baseline-feed`; the changed one holds the old revision and date |
| Baselines page and patch report CSV, signed in as an administrator | The four new baselines; 1 Current, 5 Behind, 2 No recent data |
| Application log for the first 90 seconds | No warnings or errors; the heartbeat was 4 seconds old when read |

Before the reading, the report had 2 Current and 4 Behind. The server that changed has the update of 8 December, but not the
extra security update that Microsoft released on 10 December.

Not run: a second reading by the installed Worker, a failed reading there, a connection through a proxy, a month change, a server with
hotpatches, a collection with this version, going back to the earlier version, and the portal with this version.

## Patch baselines from Microsoft's update feed

Validation date: 2026-12-25, America/Chicago. Source: `main` at `099a5e6` plus the uncommitted feed change, on Windows 11
build `10.0.26200` with SDK `10.0.302` and a local SQL Server. Windows CI has not run on this change yet.

| Check | Result |
| --- | --- |
| Format verification, Release build, and pending model changes | Passed; 0 warnings, no model change |
| .NET tests | 983 passed, 0 failed, 0 skipped: 547 unit, 144 security, 118 PowerShell, 78 SQL Server, 93 Worker, 3 integration |
| One reading of the real feed by the new Worker service class, with the results kept in memory | 7.5 seconds, 198 MB peak memory, 4 baselines: 14393.9784, 17763.9625, 20348.6019 and 26100.34034, all released 2026-12-10 |
| The same rule in a separate script, for four pairs of months from August to December 2026 | One newest revision for each build; the December pair gave the same four results |

Not run: an installed Worker that reads the feed and saves to SQL Server, a connection through a proxy, a month change, a
server with hotpatches, the changed page in a browser, and the Pester tests, because no script changed.

## Upgrade to Central Time and a real nightly run in a test domain

Validation dates: 2026-12-24 and 2026-12-25, America/Chicago. Source: `main` at `bf3c2d6`, in the
[test domain](#server-collection-in-a-test-domain). The servers themselves use Pacific Time.

| Check | Result |
| --- | --- |
| Both installers with `-WhatIf` | `WhatIf` |
| Worker upgraded to a new folder, `NightlyRunUtc` `08:00` replaced by `NightlyRunTime` `02:00` | `Applied` and verified; same service account |
| Portal upgraded to a new folder | `Applied` and verified; `/health/live` and `/health/ready` answer 200, the start page without sign-in 401 |
| Seven portal pages and the CSV download, signed in as an administrator | Central Time in all of them, no UTC time |
| Nightly run on 2026-12-25 | Started once, at 02:00:38 Central Time, and collected within about 30 seconds |
| Results of its 8 listed servers | 6 collected; the domain controller and the invented name failed as planned |
| Patch report after the run | 2 Current, 4 Behind, 2 No recent data |
| Worker from the upgrade until 08:20 the next morning | No restart, no warnings or errors in the Application log |

Not run: a night on which the clock changes, data retention, more than one Worker, going back to the earlier version, and the new
pages in a browser; a script read them.

## Central Time in the schedule and the portal

Validation date: 2026-12-24, America/Chicago. Source: `main` at `c665cd9` plus the change to local time. The nightly start time,
the portal and the CSV download use the `TimeZone` setting; the database keeps UTC.

- Release build without warnings, clean format check, no pending model changes. All 962 .NET tests passed, 0 skipped.
- The schedule tests cover winter, summer, a start before midnight, and both nights on which the clock changes in 2027.
- Nine portal pages and the CSV download show Central Time and no UTC time in the tests with an in-memory portal.
- A Worker with an unknown time zone, or with the replaced `NightlyRunUtc` setting, does not start.

Not run: the Pester tests, because no script changed; the portal in a browser; an installed Worker or portal with this version; and
a real night on which the clock changes.

## Portal in a browser in a test domain

Validation date: 2026-12-24, America/Chicago. Source: the portal from the
[rehearsal below](#rehearsal-of-the-current-version-in-a-test-domain). A person opened its start page in Microsoft Edge on a
domain server, once for each kind of user.

| User | Menu besides Dashboard, Jobs, Collections, Reports and Sign out | Jobs on the dashboard |
| --- | --- | --- |
| No role | Nothing more | None |
| Operator | Workers | Only the 8 they requested |
| Report reader | Workers, Patch report | All 64 |
| Administrator | Workers, Patch report, Approvals, Administration | All 64 |

This agrees with the [authorization matrix](authorization-matrix.md). Edge marked the site as not secure, because the
certificate is a self-signed test certificate.

Not run: the other pages in a browser, the approver role, a certificate from a certificate authority, and other browsers.

## Rehearsal of the current version in a test domain

Validation date: 2026-12-24, America/Chicago. Source: `main` at `786bd0d` plus the two IIS script fixes below, in the
[test domain](#server-collection-in-a-test-domain). All servers run Windows Server 2022. One runs SQL Server 2022, one the Worker,
and one the portal under IIS.

| Check | Result |
| --- | --- |
| Seventh migration with `Invoke-ReviewedMigration.ps1` | `Applied`, backup verified, no rows lost |
| Worker upgraded to a new folder under its gMSA | `Applied` and verified; no warnings after the start |
| Portal installed in IIS with HTTPS, then installed again | Both runs `Applied` and verified after the fixes |
| `/health/live` and `/health/ready` without sign-in | HTTP 200; the start page answers 401 |
| Administrator signs in from another domain server | Kerberos, page shown |
| Collection of 8 listed servers, requested in the portal | 6 collected; the domain controller and the invented name failed as planned |
| Patch report with a baseline between the servers' patch levels | 2 Current, 4 Behind, 2 No recent data, as expected; the CSV download has the same 8 servers |
| Operator, report reader, and a user without a role: 12 pages each, and direct saves without permission | As in the [authorization matrix](authorization-matrix.md); the operator sees only the run they requested, the user without a role sees none |
| Nightly run set about a minute ahead | Started within a minute of its time, with the same 6 servers |
| Signed endpoint module, signer not trusted yet | Refused on all six servers |
| Signed endpoint module, signer trusted | The first attempt reported "not digitally signed" on four servers, cause not fully investigated. After a second run all six have a validly signed module and report `Unchanged`; the next collection got the same 6 servers |

Two problems were found and fixed. Both stopped the portal installer on every default IIS, and the tests with replaced IIS commands
could not show them:

- IIS locks the Windows Authentication section for sites. The installer now sets it for the site in the server's own configuration.
- The scripts looked for the certificate binding under a name that IIS does not use for bindings with a host name. A second
  installation and every verification failed.

Also seen: a form that was open while the application pool restarted cannot be saved (HTTP 400), because the keys that protect
forms are kept in memory. Opening the page again works.

Deployment tests after the fixes, with Pester 5.8.0 in Windows PowerShell 5.1: 84 passed, 0 failed, 14 skipped. The skipped tests need
elevation or a disposable CI machine.

Not run: a nightly run over a real night, data retention, the approver role, a certificate from a certificate authority, a browser,
a restore of the backup, more than one Worker, and Windows Server versions other than 2022.

## Worker event log in a test domain

Validation date: 2026-12-24, America/Chicago. Source: the deployment scripts of `main` at `70b19f9`, used on the Worker host
of the [test domain](#server-collection-in-a-test-domain). It runs Windows Server 2022, and the service runs under a gMSA.
The Worker build that was already installed there stayed in place.

| Check | Result |
| --- | --- |
| State before the upgrade | Service running, event source not registered |
| Installer with `-Upgrade -Start -WhatIf` | `WhatIf`; source still not registered, same process still running |
| Installer with `-Upgrade -Start` | `Applied` and verified; source registered in the Application log, same account and configuration |
| `Information` level set, service restarted | The Worker's registration, queue start and stop messages in the Application log |
| Original configuration restored, service restarted | File identical to the original; no informational Worker messages after the start |

[CI run 51629132651](https://github.com/AIAllTheThingz/WindowsScriptRunner/actions/runs/51629132651) for `main` at `70b19f9` passed on Windows Server 2025:
933 .NET, 29 setup and 98 deployment tests, 0 failed, 0 skipped. It includes the checks that the next entry could not run: the
registration, a warning from an installed service in the Application log, and a source that belongs to another log.

Not run: a warning or an error from the service in the test domain, and the nightly schedule there.

## Worker event log

Validation date: 2026-12-24, America/Chicago. Source: `main` at `dc2ca05` plus the uncommitted event source change, on
Windows 11 build `10.0.26200` with SDK `10.0.302`, in a session without elevation. Windows CI has not run on this change yet.

- The gap was confirmed in the .NET 10 source: `WindowsEventLog` turns itself off after the `SecurityException` that an
  account without administrator rights gets for an unregistered source. A read-only lookup of the source from such an account
  gave that exception.
- `dotnet build --configuration Release --no-incremental`: 0 warnings, 0 errors. `dotnet format --verify-no-changes`: exit 0.
- .NET tests: 738 passed, 0 failed, 0 skipped (522 unit, 134 security, 79 Worker, 3 integration). The PowerShell and SQL Server
  tests were not run, because no .NET code changed.
- Deployment tests with Pester 5.8.0 in Windows PowerShell 5.1: 84 passed, 0 failed, 14 skipped. The skipped tests need
  elevation or a disposable CI machine.

Not run: registering the source, and an entry from an installed service in the Application log. The Worker service test checks both,
but only in CI. A gMSA service and Windows Server 2022 are not covered by it.

## Nightly schedule and data retention

Validation date: 2026-12-24, America/Chicago. Source: `main` at `4add1f6` plus the uncommitted schedule and retention change,
on Windows 11 build `10.0.26200` with SDK `10.0.302` and SQL Server 2019, in a session without elevation. Windows CI has not run
on this change yet.

- `dotnet build --configuration Release`: 0 warnings, 0 errors. `dotnet format --verify-no-changes`: exit 0.
- EF pending-model check: no changes since the last migration. This change adds no migration.
- .NET tests, one process for each project: 933 passed, 0 failed, 0 skipped (522 unit, 134 security, 118 PowerShell,
  77 SQL Server, 79 Worker, 3 integration).
- Setup tests with Pester 6.1.0 in PowerShell 7.7.1: 29 passed.
- Deployment tests with Pester 5.8.0 in Windows PowerShell 5.1: 84 passed, 0 failed, 11 skipped. The skipped tests need
  elevation or a disposable CI machine.
- Retention on a temporary database with 73,600 collections (800 servers, 92 runs): a check that finds nothing old took 4 to
  5 ms after a first call of 432 ms. A batch of 200 took 190 to 452 ms after a first batch of 1,476 ms. The check before a nightly
  run took 26 to 35 ms. No index was added.

Not run: a scheduled run over a real night, two installed Worker services at the same time, the schedule and retention with
real servers in the test domain, the portal's view of nightly runs, and the Worker's messages in the Windows event log of an
installed service.

## Patch report

Validation date: 2026-12-24, America/Chicago. Source: `main` at `b268346` plus the uncommitted patch report change, on
Windows 11 build `10.0.26200` with SDK `10.0.302` and SQL Server 2019, in a session without elevation. Windows CI has not run on
this change yet.

- `dotnet build --configuration Release`: 0 warnings, 0 errors. `dotnet format --verify-no-changes`: exit 0.
- EF pending-model check: no changes since the last migration. The idempotent script contains all seven migrations
  and was applied to an empty database.
- .NET tests, one process for each project: 903 passed, 0 failed, 0 skipped (510 unit, 134 security, 118 PowerShell,
  74 SQL Server, 64 Worker, 3 integration).
- Setup tests with Pester 6.1.0 in PowerShell 7.7.1: 29 passed.
- Deployment tests with Pester 5.8.0 in Windows PowerShell 5.1: 84 passed, 0 failed, 11 skipped. The skipped tests need
  elevation or a disposable CI machine.
- Time to read the last answer of 800 servers from SQL Server: 30 to 64 ms with 30, 90 and 200 collections
  for each server, after a first call of 531 ms. An index on server and collection time did not make it faster, so none was added.
- The portal ran with Windows sign-in on a temporary database with 60 invented servers: adding a baseline, a second
  one for the same build (refused), opening it again, the report, and the CSV download.

Not run: the report with answers from real servers, the portal under IIS and HTTPS, the CSV file in Excel, and migration
`AddPatchBaselines` on the Windows Server 2022 test server.

## Server collection in a test domain

Validation date: 2026-12-24, America/Chicago. Source: `621a0a7` plus the two fixes listed below. The domain has two
domain controllers and six member servers, all Windows Server 2022. One member server ran the Worker, another SQL Server 2022.

| Check | Result |
| --- | --- |
| Endpoint registered on six servers, then registered again | `Registered`, then `Unchanged` |
| Endpoint removed from one server, then removed again | `Removed`, then `NotRegistered`; no module files left |
| Worker service installed under a gMSA with the deployment scripts | Running and verified; read and write rights on the one database were enough |
| Collection from the six servers | 6 collected; every value equals what an administrator reads on the server |
| Time for one server | About 2 seconds, 4 at once |
| Name that does not exist | Not reachable |
| Endpoint registered for another account | Access denied |
| Server without the endpoint: a domain controller and a member server | Access denied, not *endpoint not registered* |
| Module replaced by one that answers `{}` | Invalid answer, nothing stored |
| Domain administrator connects to the endpoint | Refused |

Two problems were found and fixed:

- The first run got an invalid answer from every server. The module called `Set-StrictMode` and
  `Export-ModuleMember`, which the endpoint session does not have, and a remote session ends on any error while a
  module loads. The earlier test ignored such errors; it now fails on them as a remote session does.
- Windows reports a missing endpoint only to accounts that may use WinRM there. The portal now shows
  "Access denied or endpoint not registered".

Not run: a signed module (the lab used `-AllowUnsignedModule`), Windows Server versions other than 2022, a server that
waits for a restart, 16 or more collections at once, a restart of the Worker host, the portal under IIS and
HTTPS, and the `ExpectedMachineGuid` check that the unregister script got after this run. The portal
ran temporarily on the Worker host, without a certificate, and was removed.

## Server collection and documentation review

Validation date: 2026-12-23, America/Chicago. Source: `621a0a7`, the head of the open [PR #28](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/28), which
follows `main` at `3dd657b`.

### Windows CI

[CI run 51504750272](https://github.com/AIAllTheThingz/WindowsScriptRunner/actions/runs/51504750272) on Windows Server 2025 with SQL Server LocalDB passed restore, format
verification, and Release build. [CodeQL run 51504746390](https://github.com/AIAllTheThingz/WindowsScriptRunner/actions/runs/51504746390) passed.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Unit | 483 | 0 | 0 |
| Security | 127 | 0 | 0 |
| PowerShell | 118 | 0 | 0 |
| SQL Server | 72 | 0 | 0 |
| Worker | 64 | 0 | 0 |
| Integration | 3 | 0 | 0 |
| **All .NET tests** | **867** | **0** | **0** |
| Setup script, Pester in PowerShell 7 | 29 | 0 | 0 |
| Deployment scripts, Pester in Windows PowerShell 5.1 | 75 | 0 | 0 |

### Local run

The same source plus the documentation changes of this review was checked on Windows 11 build `10.0.26200` with
SDK `10.0.302`, in a session without elevation:

- `dotnet tool restore`, `dotnet restore`, and `dotnet build --configuration Release`: exit 0, 0 warnings, 0 errors.
- .NET tests, one process for each project: 867 passed, 0 failed, 0 skipped. The SQL Server tests used LocalDB.
- `dotnet format --verify-no-changes`: exit 0. EF pending-model check: exit 0, no changes since the last migration.
- `dotnet ef migrations script --idempotent`: exit 0; the script contains all six migrations.
- Setup tests with Pester 5.8.0 in PowerShell 7: 29 passed.
- Deployment tests with Pester 5.8.0 in 64-bit Windows PowerShell 5.1: 64 passed, 0 failed, 11 skipped. The skipped
  tests need elevation or a disposable CI machine; all of them passed in the CI run above.

### Changes since the previous entry

| Pull request | Evidence recorded there |
| --- | --- |
| [#18](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/18) | The Worker recovered after SQL Server was stopped and after it was frozen; Windows CI added |
| [#19](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/19) | 772 .NET and 23 setup tests passed |
| [#21](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/21) | 773 .NET, 29 setup, and 19 deployment tests passed; live results are in [test setup validation](test-environment-validation.md) |
| [#23](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/23) | 780 .NET tests passed |
| [#25](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/25) | 800 servers imported through the running portal |
| [#26](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/26), [#27](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/27) | Prerequisites script; SQL Server 2022 installed from a remote session on a clean Windows Server 2022 test server |
| [#28](https://github.com/AIAllTheThingz/WindowsScriptRunner/pull/28) | A request for 800 servers saved in about 2 seconds; replacing 800 jobs that no Worker took, about 17 seconds |

On 2026-12-23 the prerequisites script also ran on eight Windows Server 2022 test servers, and all six migrations
were applied to a SQL Server 2022 database there.

### Documentation

Every maintained Markdown page was compared with the source, scripts, configuration, migrations, and pull
requests up to `621a0a7`. All relative links and heading anchors resolve, and every PowerShell example parses.
The generated files under `docs/public-ai-governance/standards-bundle` were not changed.

### Not run

- Registration of the inventory endpoint, a managed service account, and collection from a real server.
- IIS, HTTPS certificates, SPNs, Kerberos in a browser, and a representative production deployment.
- Backup restore, rollback, and upgrade rehearsal.

## PR17 follow-up verification

Validation date: 2026-09-07, America/Chicago.

- Source under review: the PR #17 follow-up working tree based on `965bf93`. The earlier 759-test
  receipt predates the bounded Worker binding fix; the fresh receipt below supersedes it. The earlier
  752-test receipt remains below as historical validation for the preceding baseline.
- With the pinned user-local SDK `10.0.302`, `dotnet tool restore`, `dotnet restore`, and
  `dotnet build --configuration Release` each exited 0; the build reported 0 warnings and 0 errors.
- `dotnet test --configuration Release --no-build` exited 0: 770 passed, 0 failed, 0 skipped
  (Unit 425, Security 117, SQL Server 58, Worker 57, PowerShell 110, Integration 3).
- `dotnet format --verify-no-changes` exited 0 after normalizing line endings in the 24 touched
  C# files reported by the first check to the repository's CRLF convention. The EF pending-model
  check exited 0 and reported no changes to the model since the last migration.
- The initial EF command selected the Web startup project and failed before checking the model.
  The corrected command uses Infrastructure for both project and startup project; no dependency
  was added. The complete validation sequence was repeated after the line-ending correction.
- The default local `MSSQLSERVER` instance was used with
  `WINDOWSSCRIPTRUNNER_TEST_SQLSERVER` unset. Raw command logs are outside the repository under
  `%TEMP%\WindowsScriptRunner-validation-pr17-final2-20260907`; no secrets or connection values were printed.
- Review follow-up: the IIS SSL flag concern was resolved against Microsoft documentation and
  native-provider metadata; package-policy metadata now matches the Worker catalog. The Worker-binding
  correction is covered at submission, SQL discovery before the batch limit, acquisition, and execution
  preflight, including legacy leases. Final scoped Medium security, peer, and Pony Ultra reviews found
  no actionable issues or fixture masking.

## Pre-review full-suite verification

Validation date: 2026-09-07, America/Chicago.

- Environment: Windows 11 Pro build `10.0.26200`; user-local pinned SDK `10.0.302` from
  `C:\Users\mez\.dotnet`; bundled PowerShell 7.6.5; default local `MSSQLSERVER` instance running;
  `WINDOWSSCRIPTRUNNER_TEST_SQLSERVER` was unset.
- MCP note: `dotnet-dev` Stable Contract v1 was used for read-only solution inspection, but its fixed
  system `dotnet` host could not resolve the pinned SDK. The required validation commands therefore
  used the pinned user-local CLI as the documented fallback.
- `dotnet tool restore`: exit 0; `dotnet-ef` 10.0.10 restored.
- `dotnet restore`: exit 0; all projects restored.
- `dotnet build --configuration Release`: exit 0; 0 warnings and 0 errors.
- `dotnet test --configuration Release`: exit 0; 752 passed, 0 failed, 0 skipped: Unit 414,
  Security 113, SQL Server 57, Worker 55, PowerShell 110, Integration 3.
- Final post-fix `dotnet test --configuration Release --no-restore`: exit 0; the same 752 passed,
  0 failed, 0 skipped. Raw final-suite output is in
  `%TEMP%\WindowsScriptRunner-validation-final-20260907\dotnet-test-release-final.log`.
- `dotnet format --verify-no-changes`: exit 0.
- EF pending-model check: exit 0; no changes have been made to the model since the last migration.
- Native 64-bit Windows PowerShell 5.1 deployment regression run used
  `Import-Module Pester -MinimumVersion 5.8.0` before
  `Invoke-Pester .\deployment\tests\DeploymentRegression.Tests.ps1 -Output Detailed`: 19 passed,
  0 failed, 0 skipped, 0 inconclusive, 0 not run; host exit 0. PSScriptAnalyzer 1.25 reported
  0 errors and 0 warnings for current and baseline-changed production PowerShell scripts. Raw
  Pester output is in `%TEMP%\WindowsScriptRunner-Phase9B-Pester-final-20260907-123422.log`.
- PowerShell 7 and native Windows PowerShell 5.1 parser checks both passed.
- Scoped Medium security review findings were resolved: IIS names and DNS handling are bounded,
  terminal line endings are rejected, shared SNI and exact SSL flags are verified, denied Jobs
  POST behavior is covered, and SQL job/audit submission remains atomic.
- Pony Ultra review removed the unnecessary global `$LASTEXITCODE` reset and null branch while
  retaining required guards and the shared package policy; no dependencies or speculative abstractions were
  added.
- The native Pester `Run.Exit=true` host confirmation was a separate receipt from the raw Pester log;
  it confirms the 19-test run independently and is not attributed to the earlier logged wrapper exit.
- Raw command logs were captured outside the repository under
  `%TEMP%\WindowsScriptRunner-validation-20260907`; no secrets or connection values were printed.
- This validates the current source and local test boundary only. IIS, representative Windows Server
  deployment, production configuration, production SQL rollout, and production approval remain
  unvalidated.

## Phase 9A baseline verification

Validation date: 2026-09-06, America/Chicago.

- Command: `dotnet test --configuration Release`.
- Environment: Windows with the pinned .NET SDK `10.0.302`, bundled PowerShell runtime, no `WINDOWSSCRIPTRUNNER_TEST_SQLSERVER` override, and the default SQL Server instance on `localhost`.
- Outcome: exit 0; 742 passed, 0 failed, 0 skipped: Unit 408, Security 110, SQL Server 56, Worker 55, PowerShell 110, Integration 3.
- This entry supersedes the historical raw failure output retained in Git history; the current raw run log was captured outside the repository.

## Prerequisites

### Git

- Command: `git --version`
- Working directory: original workspace root
- Outcome: Git was available.
- Important output: `git version 2.54.0.windows.1`
- Limitations: Version presence only; no remote operation was attempted.
- Status: **Passed**

### .NET SDK

- Command: `dotnet --info`
- Working directory: repository root (also checked before creation from the original workspace)
- Outcome: The pinned stable .NET 10 SDK was selected.
- Important output: SDK `10.0.302`, host `10.0.10`, `global.json` resolved from the repository.
- Limitations: No optional workloads are installed or required.
- Status: **Passed**

### PowerShell

- Command: `pwsh --version`
- Working directory: original workspace root
- Outcome: PowerShell 7 was available.
- Important output: `PowerShell 7.6.4`
- Limitations: No PowerShell scripts were executed.
- Status: **Passed**

## Restore

- Command: `dotnet restore`
- Working directory: repository root
- Outcome: All 13 projects restored; the final run reported all projects up to date.
- Important output: `All projects are up-to-date for restore.`
- Limitations: Uses the configured NuGet sources and local cache.
- Status: **Passed**

## Release build

- Command: `dotnet build --configuration Release`
- Working directory: repository root
- Outcome: All projects compiled.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: This validates compilation, analyzers, and project references; it is not a deployment build.
- Status: **Passed**

Two focused corrections preceded the passing run:

1. A `--no-restore` build failed because Roslyn cannot enforce IDE0005 during build without global XML documentation generation. IDE0005 was changed from warning to suggestion; analyzers and warnings-as-errors remain enabled.
2. The next build found one missing worker-test namespace import. The import was added, the worker-test project was rebuilt successfully, and then the full build passed.

These intermediate build attempts had status **Failed** and were not reported as passing.

## Tests

- Command: `dotnet test --configuration Release`
- Working directory: repository root
- Outcome: Five test projects ran successfully.
- Important output: 16 passed, 0 failed, 0 skipped: Unit 2, Integration 1, Worker 5, Security 6, PowerShell 2.
- Limitations: Integration coverage is intentionally limited to dependency-injection construction without external infrastructure.
- Status: **Passed**

## Formatting

- Command: `dotnet format --verify-no-changes`
- Working directory: repository root
- Outcome: The final verification produced no violations.
- Important output: Exit code 0 with no diagnostics.
- Limitations: The first verification found only CRLF/UTF-8 normalization issues. `dotnet format --no-restore` corrected those mechanical issues before verification was rerun.
- Status: **Passed**

The initial formatting verification had status **Failed**; the final verification passed after the focused normalization.

## Web startup and endpoints

- Command: `dotnet run --project .\src\WindowsScriptRunner.Web\WindowsScriptRunner.Web.csproj`
- Working directory: repository root
- Outcome: The application built and started without an unhandled exception.
- Important output: `Now listening on: http://localhost:5093`; Development environment.
- Limitations: The default `dotnet run` profile is HTTP and logged that it could not determine an HTTPS redirect port. An HTTPS development profile remains configured at `https://localhost:7127`.
- Status: **Passed**

The following actual URLs returned HTTP 200:

- `http://localhost:5093/`
- `http://localhost:5093/Scripts`
- `http://localhost:5093/Jobs`
- `http://localhost:5093/Workers`
- `http://localhost:5093/Audit`
- `http://localhost:5093/Administration`
- `http://localhost:5093/health`

The health body was a minimal 20-byte success response. The exact validation process was stopped afterward. No database connection, PowerShell process launch, or secret appeared in the implementation or startup output.

## Worker startup and shutdown

- Command launched by the temporary validation harness: `dotnet run --project .\src\WindowsScriptRunner.Worker\WindowsScriptRunner.Worker.csproj`
- Working directory: repository root
- Outcome: The worker started, logged its Phase 1 limitation, emitted a heartbeat, received a real console Ctrl+Break cancellation, and stopped with exit code 0.
- Important output: `Windows Script Runner worker started.`, `Job execution is not implemented`, `Worker heartbeat`, `Worker cancellation requested.`, and `Windows Script Runner worker stopped cleanly.`
- Limitations: The validation process used an environment-only interval override of 1 second. Both checked-in configuration files remain at 30 seconds. The transient Python process-control harness was removed after validation.
- Status: **Passed**

An earlier terminal session could not forward Ctrl+C, so that exact process was stopped by its resolved PID and had status **NotRun** for graceful cancellation. The subsequent Ctrl+Break validation completed the required shutdown check successfully.

## Architecture and scope checks

- Commands: `dotnet sln .\WindowsScriptRunner.sln list`, `dotnet list <project> reference`, and targeted `rg`/process inspections
- Working directory: repository root
- Outcome: 13 projects are in the solution; required reference directions are present; tests enforce critical boundaries.
- Important output: Domain and Contracts have no project references; Web has no direct Worker or PowerShell reference; no prohibited package, secret marker, command-execution code, or leftover validation process was found.
- Limitations: Architectural tests inspect compiled direct assembly references and intentionally do not claim runtime security hardening.
- Status: **Passed**

## Failed, blocked, and not-run summary

- Final required checks: no Failed or Blocked items.
- Corrected intermediate checks: two build attempts and the first format verification failed, as documented above.
- A combined background web harness and TTY allocation were blocked by the command host; the exact web command was then validated through a supported managed session.
- Production deployment, database integration, PowerShell execution, authentication, authorization, job processing, and later roadmap phases: **NotRun** because they are outside Phase 1 scope.

# Phase 2 validation

Validation date: 2026-07-28. All times are America/Chicago (`-05:00`). Every command below ran from the repository root.

## Baseline

The repository started clean on `main`, tracking `origin/main`, with all 13 expected projects and the Phase 1 dependency directions intact.

### Baseline restore

- Command: `dotnet restore`
- Start time: `2026-07-28T14:31:17.2210828-05:00`
- End time: `2026-07-28T14:31:19.9592172-05:00`
- Outcome: All projects were up to date.
- Important output: `All projects are up-to-date for restore.`
- Limitations: No external infrastructure was contacted by application code.
- Status: **Passed**

### Baseline Release build

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T14:31:24.0046421-05:00`
- End time: `2026-07-28T14:31:28.7703264-05:00`
- Outcome: Phase 1 compiled with 0 warnings and 0 errors.
- Important output: `Build succeeded.`
- Limitations: Compilation is not deployment validation.
- Status: **Passed**

### Baseline tests

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T14:31:33.5804634-05:00`
- End time: `2026-07-28T14:31:41.5643424-05:00`
- Outcome: All 16 Phase 1 tests passed.
- Important output: 0 failed and 0 skipped.
- Limitations: No database or external integration was exercised.
- Status: **Passed**

## Final prerequisites and restore

### .NET SDK

- Command: `dotnet --info`
- Start time: `2026-07-28T14:44:33.3456373-05:00`
- End time: `2026-07-28T14:44:33.9955330-05:00`
- Outcome: Repository selected stable SDK 10.0.302 and host 10.0.10.
- Important output: `global.json` resolved from the repository.
- Limitations: Optional workloads are not installed or required.
- Status: **Passed**

### Restore

- Command: `dotnet restore`
- Start time: `2026-07-28T14:44:38.3669232-05:00`
- End time: `2026-07-28T14:44:40.1433214-05:00`
- Outcome: All projects restored successfully.
- Important output: `All projects are up-to-date for restore.`
- Limitations: No database packages or migrations exist.
- Status: **Passed**

## Final build and tests

### Release build

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T14:50:09.7918963-05:00`
- End time: `2026-07-28T14:50:14.6868102-05:00`
- Outcome: All 13 projects compiled with strict analyzers.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: Persistence implementations are intentionally absent.
- Status: **Passed**

### Test suite

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T14:47:53.1840583-05:00`
- End time: `2026-07-28T14:48:00.8935813-05:00`
- Outcome: All 81 tests passed.
- Important output: Unit 60, Integration 3, Worker 5, Security 11, PowerShell boundary 2; 0 failed and 0 skipped.
- Limitations: Application handler integration uses handwritten in-memory fakes. No SQL integration is claimed.
- Status: **Passed**

After the exact test run, a final `dotnet test --configuration Release --no-build` confirmation ran from `2026-07-28T14:50:14.6879445-05:00` to `2026-07-28T14:50:18.3881818-05:00` following the last DTO refinement. All 81 tests passed again.

## Formatting

### Apply formatting

- Command: `dotnet format`
- Start time: `2026-07-28T14:43:45.4337656-05:00`
- End time: `2026-07-28T14:44:05.5702922-05:00`
- Outcome: Repository formatting and line-ending policy were applied.
- Important output: Exit code 0.
- Limitations: A second focused formatter run followed later test additions.
- Status: **Passed**

### Verify formatting

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T14:50:26.8699168-05:00`
- End time: `2026-07-28T14:50:46.7289210-05:00`
- Outcome: No formatting changes were required.
- Important output: Exit code 0 with no diagnostics.
- Limitations: Markdown content is reviewed separately.
- Status: **Passed**

## Web startup and endpoints

- Command: `dotnet run --project .\src\WindowsScriptRunner.Web\WindowsScriptRunner.Web.csproj`
- Start time: `2026-07-28T14:44:45.6486607-05:00`
- End time: `2026-07-28T14:45:15.5222035-05:00`
- Outcome: Web started without an unhandled exception; `/`, `/Scripts`, `/Jobs`, `/Workers`, `/Audit`, `/Administration`, and `/health` each returned HTTP 200 at `http://localhost:5093`.
- Important output: `Application started`; health returned a minimal 20-byte body.
- Limitations: The default HTTP profile logged the existing non-fatal inability to infer an HTTPS redirect port. The HTTPS development profile remains configured.
- Status: **Passed**

The exact validation process was stopped. No database connection, PowerShell child process, or sensitive value appeared in logs.

## Worker startup and shutdown

- Command launched by a transient process-control harness: `dotnet run --project .\src\WindowsScriptRunner.Worker\WindowsScriptRunner.Worker.csproj`
- Start time: `2026-07-28T14:45:33.543261-05:00`
- End time: `2026-07-28T14:45:39.416880-05:00`
- Outcome: Worker started, emitted a heartbeat, received Ctrl+Break cancellation, and stopped with exit code 0.
- Important output: startup, Phase 1 no-execution limitation, heartbeat, cancellation, and clean-shutdown messages were observed.
- Limitations: An environment-only 1-second heartbeat override was used. Both checked-in settings remain 30 seconds. The transient Python harness was removed.
- Status: **Passed**

No database connection, PowerShell child process, job claim, or job execution occurred.

## Architecture and scope

- Command/evidence: Security tests plus `dotnet list` and targeted package/source/process inspections
- Start time: Covered by the final test run starting `2026-07-28T14:47:53.1840583-05:00`
- End time: Post-test inspections completed before `2026-07-28T14:48:24.4064826-05:00`
- Outcome: Domain and Contracts have no project references; Contracts does not reference Domain; Web still has no Worker or PowerShell reference; no prohibited package or source process-execution call exists; no validation host remains running.
- Important output: 11 security tests passed; heartbeat configuration is 30 seconds in both checked-in files.
- Limitations: These checks do not claim completed authentication, authorization, SQL security, signing, or process isolation.
- Status: **Passed**

## Corrected intermediate failures

- The first focused Domain build failed with one nullable-flow warning in approval fingerprint normalization. The value was normalized once and the focused Domain rebuild passed.
- The first focused UnitTests build failed because one test file omitted the `WindowsScriptRunner.Domain` enum namespace. The import was added and the focused suite passed.
- These intermediate attempts had status **Failed**. No analyzer was disabled and no failure was suppressed.

## Blocked and not-run items

- Blocked final checks: none.
- SQL Server, Entity Framework Core, migrations, repository implementations, PowerShell execution, report generation, authentication, authorization, approval UI, production job processing, and deployment: **NotRun** because they are outside Phase 2 scope.
- No PowerShell script, database migration, or external service integration was run.

# Phase 2 Review Remediation

Validation date: 2026-07-28. All times are America/Chicago (`-05:00`). Every repository command ran from the repository root.

## Baseline before remediation

- `dotnet restore` ran from `2026-07-28T16:18:39.1484049-05:00` to `2026-07-28T16:18:41.8501430-05:00`; all projects were up to date. **Passed**
- `dotnet build --configuration Release` ran from `2026-07-28T16:18:49.5055942-05:00` to `2026-07-28T16:19:00.3545381-05:00`; build succeeded with 0 warnings and 0 errors. **Passed**
- `dotnet test --configuration Release` ran from `2026-07-28T16:19:06.9298977-05:00` to `2026-07-28T16:19:15.2952466-05:00`; all 81 pre-remediation tests passed: Unit 60, Integration 3, Worker 5, Security 11, and PowerShell boundary 2. **Passed**
- `dotnet format --verify-no-changes` ran from `2026-07-28T16:19:19.6360845-05:00` to `2026-07-28T16:19:40.2013213-05:00`; no formatting changes were required. **Passed**

The baseline verifies the reviewed commit before changes; it does not validate the review remediations.

## Final restore

- Command: `dotnet restore`
- Start time: `2026-07-28T16:29:41.3125465-05:00`
- End time: `2026-07-28T16:29:43.1027816-05:00`
- Outcome: All projects were up to date.
- Important output: `All projects are up-to-date for restore.`
- Limitations: Restore validates dependencies, not runtime behavior.
- Status: **Passed**

## Final Release build

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T16:29:48.5355210-05:00`
- End time: `2026-07-28T16:29:52.6706524-05:00`
- Outcome: All solution projects compiled.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: No deployment or external infrastructure was exercised.
- Status: **Passed**

## Final test suite

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T16:29:57.4725371-05:00`
- End time: `2026-07-28T16:30:05.7569905-05:00`
- Outcome: All 111 tests passed with 0 failures and 0 skips.
- Important output: Unit 79, Integration 3, Worker 7, Security 20, and PowerShell boundary 2.
- Limitations: Integration tests remain in-memory and do not claim SQL, authentication, or PowerShell execution coverage.
- Status: **Passed**

## Formatting

### Apply formatting

- Command: `dotnet format`
- Start time: `2026-07-28T16:30:10.2235112-05:00`
- End time: `2026-07-28T16:30:31.2134019-05:00`
- Outcome: Formatting completed with exit code 0.
- Important output: No diagnostics were emitted.
- Limitations: Markdown is reviewed separately.
- Status: **Passed**

### Verify formatting

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T16:30:36.4510341-05:00`
- End time: `2026-07-28T16:30:58.2452921-05:00`
- Outcome: No formatting changes were required.
- Important output: Exit code 0 with no diagnostics.
- Limitations: None beyond formatter scope.
- Status: **Passed**

## Post-format build and test confirmation

### No-restore build

- Command: `dotnet build --configuration Release --no-restore`
- Start time: `2026-07-28T16:31:03.5020837-05:00`
- End time: `2026-07-28T16:31:07.4336869-05:00`
- Outcome: All projects compiled after formatting.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: No package restore was attempted by design.
- Status: **Passed**

### No-build test

- Command: `dotnet test --configuration Release --no-build`
- Start time: `2026-07-28T16:31:12.4669992-05:00`
- End time: `2026-07-28T16:31:16.5062120-05:00`
- Outcome: All 111 tests passed again with 0 failures and 0 skips.
- Important output: Unit 79, Integration 3, Worker 7, Security 20, and PowerShell boundary 2.
- Limitations: Tests used the immediately preceding Release build.
- Status: **Passed**

## Web startup and endpoints

- Command: `dotnet run --no-launch-profile --project .\src\WindowsScriptRunner.Web\WindowsScriptRunner.Web.csproj`, with validation-only `ASPNETCORE_URLS=http://127.0.0.1:5094`
- Start time: `2026-07-28T16:32:20.0070678-05:00`
- End time: `2026-07-28T16:32:41.9819416-05:00`
- Outcome: Web started and listened on `http://127.0.0.1:5094`. `/`, `/Scripts`, `/Jobs`, `/Workers`, `/Audit`, `/Administration`, and `/health` each returned HTTP 200; health returned 20 bytes.
- Important output: `Application started`; every requested page reported status 200.
- Limitations: The validation host could not deliver Ctrl+C to its non-TTY process, so the exact child process was stopped after the requests; the `dotnet run` wrapper consequently returned exit code 1. The application had already passed startup and endpoint validation. The existing HTTPS redirect warning appeared because no HTTPS port was configured for this validation-only HTTP URL.
- Status: **Passed**

Process and source inspections found no remaining validation host, database provider/access call, PowerShell process-launch call, or `System.Management.Automation` use.

## Worker startup and shutdown

- Command: `dotnet run --no-launch-profile --project .\src\WindowsScriptRunner.Worker\WindowsScriptRunner.Worker.csproj`, launched by a transient in-memory Python process-control command
- Start time: `2026-07-28T16:33:00.726419-05:00`
- End time: `2026-07-28T16:33:06.499905-05:00`
- Outcome: Worker started, emitted a heartbeat, received a real Ctrl+Break cancellation, logged requested cancellation and a clean stop, and exited with code 0.
- Important output: `Worker heartbeat`, `Worker cancellation requested.`, and `Windows Script Runner worker stopped cleanly.`
- Limitations: An environment-only one-second heartbeat interval was used. No file was created by the process-control command, and checked-in configuration remains unchanged.
- Status: **Passed**

No database access, PowerShell child process, job claim, or script execution occurred.

## Architecture and remediation coverage

- Command/evidence: Final Security and Unit test results plus source inspection
- Start time: Covered by the final test run starting `2026-07-28T16:29:57.4725371-05:00`
- End time: Final source/process inspection completed after worker validation.
- Outcome: Source `.csproj` files match exact dependency allowlists; Domain and Contracts have zero project references; Web has no Worker or PowerShell reference. Regression tests cover protected transitions, trusted approval/read-only policy, validation-before-mutation, application success-only auditing/commit, and worker exception propagation/logging/disposal.
- Important output: Security 20 passed and Unit 79 passed.
- Limitations: These tests do not claim Phase 3 persistence reconstruction or production authorization controls.
- Status: **Passed**

## Corrected intermediate failures and blocked harness attempts

- The first focused worker test run had 1 failure and 6 passes because `BackgroundService.StartAsync` does not necessarily surface a background execution fault. The test was corrected to await `ExecuteTask`, and the focused worker suite then passed 7 of 7. The worker implementation was not weakened. Initial status: **Failed**; corrected status: **Passed**.
- A targeted architecture command named a nonexistent `WindowsScriptRunner.ArchitectureTests` project. The architecture tests actually reside in `WindowsScriptRunner.SecurityTests`; that project was run immediately and passed 20 of 20. Mistyped command status: **Failed**; required architecture validation status: **Passed**.
- Direct TTY launch and two alternative Web process-control harnesses were rejected by the command host before any process started. A supported long-running command session was used instead and all endpoints passed. Harness attempts: **Blocked**; Web validation: **Passed**.

## Failed, blocked, and not-run summary

- Required final checks: no Failed or Blocked items.
- Corrected or superseded intermediate items are recorded above and were not represented as passing.
- SQL Server, Entity Framework Core, migrations, repository implementations, PowerShell execution, authentication, authorization, APIs, UI additions, deployment, and all Phase 3 work: **NotRun** because they are outside this focused Phase 2 remediation.
- GitHub Actions: **NotRun** because PR #1 reports no checks; no CI success is claimed.

# Phase 2 Fifth Review Remediation

All commands in this section ran from the repository root on branch `agent/phase-2-domain-application-contracts`. This remediation fixes optional parameter clearing and atomic script-definition detail updates without adding persistence, PowerShell execution, authentication, API, UI, deployment, or Phase 3 behavior.

## Baseline before editing

- Command: `dotnet restore`
- Start time: `2026-07-28T22:22:56.0081628-05:00`
- End time: `2026-07-28T22:22:58.6427169-05:00`
- Outcome: All projects were already restored.
- Status: **Passed**

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T22:22:58.6595759-05:00`
- End time: `2026-07-28T22:23:09.5218543-05:00`
- Outcome: Build succeeded with 0 warnings and 0 errors.
- Status: **Passed**

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T22:23:09.5232281-05:00`
- End time: `2026-07-28T22:23:18.0498613-05:00`
- Outcome: 222 tests passed: Unit 188, Security 22, Integration 3, Worker 7, PowerShell 2; 0 failed and 0 skipped.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T22:23:18.0508756-05:00`
- End time: `2026-07-28T22:23:38.8227851-05:00`
- Outcome: No formatting changes were required.
- Status: **Passed**

## Findings and adjacent mutation audit

- Optional-parameter clearing: null, empty, and whitespace are canonical absence. The pinned `ScriptParameterDefinition` accepts or rejects absence before any type parsing or credential lookup. Accepted absence removes the explicit binding through draft-only `Job.ClearParameterValue`; a clear is intentionally timestamped/audited even when already absent. Required absence without a default fails before mutation, repository update, success audit, commit, or credential lookup. A definition-owned default is never copied into `JobParameter`.
- SecureReference ordering: only a present, pinned-definition-valid canonical non-empty `CredentialReferenceId` reaches repository lookup. Missing and disabled references remain rejected. Clear audit data contains only parameter name, pinned type/sensitivity, binding-existed, and false value/reference-present flags.
- Atomic details: `ScriptDefinition.UpdateDetails` validates timestamp, display name, and description into locals before assigning any property. Description remains optional; null normalizes to empty under the existing contract.
- Additional confirmed same-family defect fixed: direct `Job.SetParameterValue` calls could retain canonical absence as an explicit binding, and `JobParameter` could represent an absent explicit value. `SetParameterValue` now routes absence through aggregate clearing, while `JobParameter` rejects absent explicit bindings.
- Methods reviewed and changed: `ScriptDefinition.UpdateDetails`, `Job.SetParameterValue`; `Job.ClearParameterValue` was added.
- Methods reviewed with no change required: `ScriptDefinition.Enable`, `Disable`, and `AddVersion`; `ScriptVersion.AddParameterDefinition` and `Publish`; `Job.AddTarget`, `RemoveTarget`, `RemoveParameter`, `UpdateDescription`, `SetChangeReference`, `Submit`, every explicit lifecycle operation, `RecordApproval`, `RecordRejection`, `StartExecutionAttempt`, and `RecordTerminalExecutionOutcome`; `JobExecution.Start` and `Complete`; `WorkerNode.RegisterCapability`, `Enable`, `Disable`, and `RecordHeartbeat`; `CredentialReference.Enable` and `Disable`. These methods already validate all potentially throwing inputs before scalar, collection, status, timestamp, or child-state mutation.
- Parameter trust boundary reconfirmed: `JobParameter` contains only `Name` and `SerializedValue`; no public constructor accepts `ScriptParameterType` or sensitivity; set/query handlers use the pinned version; sensitive draft/submitted/terminal values remain redacted; inconsistent bindings fail closed; `ToString` omits values.
- Status: **Passed**

## Focused remediation coverage

- Command: `dotnet test .\tests\WindowsScriptRunner.UnitTests\WindowsScriptRunner.UnitTests.csproj --configuration Release --filter "FullyQualifiedName~Parameter|FullyQualifiedName~SecureReference|FullyQualifiedName~Clear"`
- Initial start/end: `2026-07-28T22:28:49.7418553-05:00` to `2026-07-28T22:29:00.1774481-05:00`
- Initial outcome: 65 tests passed before the explicit definition-default restoration test was added.
- Final start/end: `2026-07-28T22:30:41.8820752-05:00` to `2026-07-28T22:30:50.4489949-05:00`
- Final outcome: 66 tests passed, 0 failed, 0 skipped.
- Important coverage: null/empty/whitespace optional SecureReference clearing; no credential lookup; response/audit omission of prior IDs; all optional parameter types; idempotent clearing; definition-owned defaults; required SecureReference no-mutation rejection; draft-only clearing; canonical present IDs; existing missing/disabled/enabled reference behavior; cancellation propagation; bounded audits.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.UnitTests\WindowsScriptRunner.UnitTests.csproj --configuration Release --filter "FullyQualifiedName~ScriptDefinition|FullyQualifiedName~UpdateDetails|FullyQualifiedName~Atomic"`
- Initial start/end: `2026-07-28T22:29:05.8883814-05:00` to `2026-07-28T22:29:13.4694656-05:00`
- Final start/end: `2026-07-28T22:30:50.4652415-05:00` to `2026-07-28T22:30:58.0881853-05:00`
- Outcome: 13 tests passed on both runs, 0 failed, 0 skipped.
- Important coverage: valid atomic updates; null/empty/whitespace and oversized display names; valid display plus oversized description; optional null description; backward timestamps; preservation of enabled state, versions, risk, creator/creation time, and prior details; valid update after a failed attempt.
- Status: **Passed**

- Security tests: `2026-07-28T22:30:58.0895872-05:00` to `2026-07-28T22:31:06.5486720-05:00`; 22 passed, 0 failed, 0 skipped. **Passed**
- Integration tests: `2026-07-28T22:31:06.5496654-05:00` to `2026-07-28T22:31:13.1210089-05:00`; 3 passed, 0 failed, 0 skipped. **Passed**
- Worker tests: `2026-07-28T22:31:13.1219963-05:00` to `2026-07-28T22:31:20.5484588-05:00`; 7 passed, 0 failed, 0 skipped. **Passed**
- PowerShell boundary tests: `2026-07-28T22:31:20.5493612-05:00` to `2026-07-28T22:31:27.1586246-05:00`; 2 passed, 0 failed, 0 skipped. **Passed**

## Final restore, build, test, and formatting

- Command: `dotnet restore`
- Start/end: `2026-07-28T22:31:38.1434752-05:00` to `2026-07-28T22:31:39.9370352-05:00`
- Outcome: All projects were already restored.
- Status: **Passed**

- Command: `dotnet build --configuration Release`
- Start/end: `2026-07-28T22:31:39.9506730-05:00` to `2026-07-28T22:31:43.9438473-05:00`
- Outcome: Build succeeded with 0 warnings and 0 errors.
- Status: **Passed**

- Command: `dotnet test --configuration Release`
- Start/end: `2026-07-28T22:31:43.9452724-05:00` to `2026-07-28T22:31:51.9733500-05:00`
- Outcome: 267 tests passed: Unit 233, Security 22, Integration 3, Worker 7, PowerShell 2; 0 failed and 0 skipped.
- Status: **Passed**

- Command: `dotnet format`
- Start/end: `2026-07-28T22:31:51.9743815-05:00` to `2026-07-28T22:32:13.0275684-05:00`
- Outcome: Formatting completed successfully.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Start/end: `2026-07-28T22:32:13.0286189-05:00` to `2026-07-28T22:32:34.0153143-05:00`
- Outcome: No formatting changes remained.
- Status: **Passed**

- Command: `dotnet build --configuration Release --no-restore`
- Start/end: `2026-07-28T22:32:34.0162519-05:00` to `2026-07-28T22:32:37.8855862-05:00`
- Outcome: Build succeeded with 0 warnings and 0 errors.
- Status: **Passed**

- Command: `dotnet test --configuration Release --no-build`
- Start/end: `2026-07-28T22:32:37.8865343-05:00` to `2026-07-28T22:32:41.9010234-05:00`
- Outcome: The same 267 tests passed with 0 failed and 0 skipped.
- Status: **Passed**

## Web startup and endpoints

- Command: `dotnet run --project .\src\WindowsScriptRunner.Web\WindowsScriptRunner.Web.csproj`
- Recorded start/end: `2026-07-28T22:36:06.8227011-05:00` to `2026-07-28T22:36:29.8166207-05:00`
- Outcome: `/`, `/Scripts`, `/Jobs`, `/Workers`, `/Audit`, `/Administration`, and `/health` each returned HTTP 200. Startup output contained only normal hosting messages plus the expected HTTPS-port warning; it contained no parameter value, credential value, database access, or PowerShell launch. The verified Web PID was stopped and no port 5093 listener remained.
- Limitations: TTY creation was blocked with Windows `Access is denied`, and this backend cannot deliver Ctrl+C to the non-interactive process. Graceful cancellation was therefore **Blocked**; exact-process cleanup passed. The `dotnet run` wrapper exited nonzero after its verified child was stopped.
- Status: **Passed**

## Worker startup and shutdown

- Command: `dotnet run --project .\src\WindowsScriptRunner.Worker\WindowsScriptRunner.Worker.csproj`, with validation-only `Worker__HeartbeatIntervalSeconds=1`
- Recorded start/end: `2026-07-28T22:36:36.9249245-05:00` to `2026-07-28T22:37:04.5623596-05:00`
- Outcome: Worker logged `Windows Script Runner worker started.`, the phase-neutral `Job execution is not implemented in the current scaffold.`, and repeated heartbeat messages. It did not access a database, launch PowerShell, claim work, or execute a job. The verified Worker PID was stopped and no matching Worker process remained.
- Limitations: The backend cannot deliver Ctrl+C to the non-interactive process. Graceful cancellation was **Blocked**; existing cancellation and unexpected-failure Worker tests passed, and exact-process cleanup passed. The `dotnet run` wrapper exited nonzero after its verified child was stopped.
- Status: **Passed**

## Architecture and source/process validation

- Command: production/source trust-boundary scan, runtime process scan, and `git diff --check`
- Start/end: `2026-07-28T22:37:23.8077230-05:00` to `2026-07-28T22:37:25.1815499-05:00`
- Outcome: No production source match was found for SQL/EF/database implementations, `System.Management.Automation`, or process-launch APIs. No stale `JobParameter.IsSensitive`, `JobParameter.ParameterType`, `GetSafeDisplayValue`, definition-accepting set method, or three-argument `JobParameter` construction was found. The expected pinned lookup/set/clear APIs were present. Port 5093 listeners, Web processes, and Worker processes were all zero. `git diff --check` passed with only normal LF-to-CRLF working-copy warnings.
- Status: **Passed**

## Corrected intermediate failures and blocked items

- The first bundled GitHub thread fetch used the Windows cp1252 default and failed to decode `gh` output. Forcing `PYTHONUTF8=1` corrected the harness issue; the authoritative fetch then confirmed exactly two unresolved current review threads. Initial fetch: **Failed**; corrected fetch: **Passed**.
- The first TTY Web launch was rejected before process creation with `Access is denied`. The non-interactive launch and all routes passed. TTY launch: **Blocked**.
- An auxiliary Web process-inspection expression repeated a no-listener CIM error after the already-verified Web PID had been stopped. It eventually exited, and the dedicated source/process scan confirmed zero listeners/processes. Auxiliary inspection: **Failed**; final cleanup verification: **Passed**.
- A hidden `Start-Process` validation wrapper was rejected by execution policy before launch; no log file or process was created. The timestamped non-interactive validation replaced it. Wrapper: **Blocked**.
- Graceful Ctrl+C delivery for Web and Worker: **Blocked** by the command backend. Exact verified-process cleanup: **Passed**.
- Product code/tests: no failed items remain.
- GitHub Actions: **NotRun** because PR #1 has no attached checks; no CI success is claimed.
- SQL Server, Entity Framework Core, migrations, repository implementations, job polling/claiming, PowerShell execution, authentication, authorization, external vault retrieval, APIs, UI features, deployment automation, and all Phase 3 work: **NotRun** because they are outside this remediation scope.

# Phase 2 Second Review Remediation

Validation date: 2026-07-28. All times are America/Chicago (`-05:00`). Commands ran from the repository root unless otherwise noted.

## Baseline before editing

- Command: `dotnet restore`
- Outcome: All projects were up to date.
- Important output: `All projects are up-to-date for restore.`
- Limitations: Exact start/end timestamps were not printed by the initial shell wrapper for this baseline command.
- Status: **Passed**

- Command: `dotnet build --configuration Release`
- Outcome: All projects compiled before remediation edits.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: Exact start/end timestamps were not printed by the initial shell wrapper for this baseline command.
- Status: **Passed**

- Command: `dotnet test --configuration Release`
- Outcome: The pre-remediation suite passed with 111 tests.
- Important output: Unit 79, Integration 3, Worker 7, Security 20, PowerShell boundary 2; 0 failed and 0 skipped.
- Limitations: Exact start/end timestamps were not printed by the initial shell wrapper for this baseline command.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Outcome: No formatting changes were required before remediation edits.
- Important output: Exit code 0 with no diagnostics.
- Limitations: Exact start/end timestamps were not printed by the initial shell wrapper for this baseline command.
- Status: **Passed**

## Focused test runs

- Command: `dotnet test .\tests\WindowsScriptRunner.UnitTests\WindowsScriptRunner.UnitTests.csproj --configuration Release`
- Outcome: Passed after correcting old approval tests to create Execute-requested jobs for approval-only scenarios.
- Important output: 103 passed, 0 failed, 0 skipped.
- Limitations: The first focused unit run after code changes failed 5 approval tests because their setup still used DryRun requests; that failure was corrected by making the requested phase explicit.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.SecurityTests\WindowsScriptRunner.SecurityTests.csproj --configuration Release`
- Outcome: Passed.
- Important output: 20 passed, 0 failed, 0 skipped.
- Limitations: Architecture/security tests do not claim production authentication, SQL security, or runtime sandboxing.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.WorkerTests\WindowsScriptRunner.WorkerTests.csproj --configuration Release`
- Outcome: Passed.
- Important output: 7 passed, 0 failed, 0 skipped.
- Limitations: Tests validate worker heartbeat/cancellation/failure behavior, not real job processing.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.IntegrationTests\WindowsScriptRunner.IntegrationTests.csproj --configuration Release`
- Outcome: Passed.
- Important output: 3 passed, 0 failed, 0 skipped.
- Limitations: Integration tests remain in-memory and database-free.
- Status: **Passed**

## Final restore

- Command: `dotnet restore`
- Start time: `2026-07-28T17:07:31.6663530-05:00`
- End time: `2026-07-28T17:07:33.4990032-05:00`
- Outcome: All projects were up to date.
- Important output: `All projects are up-to-date for restore.`
- Limitations: Restore validates dependencies, not runtime behavior.
- Status: **Passed**

## Final Release build

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T17:07:39.1208598-05:00`
- End time: `2026-07-28T17:07:43.5606898-05:00`
- Outcome: All solution projects compiled.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: No deployment or external infrastructure was exercised.
- Status: **Passed**

## Final test suite

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T17:07:48.8589145-05:00`
- End time: `2026-07-28T17:07:57.3061697-05:00`
- Outcome: All 135 tests passed with 0 failures and 0 skips.
- Important output: Unit 103, Integration 3, Worker 7, Security 20, and PowerShell boundary 2.
- Limitations: No SQL, authentication, PowerShell execution, or external service integration is claimed.
- Status: **Passed**

## Formatting

- Command: `dotnet format`
- Start time: `2026-07-28T17:08:02.9891935-05:00`
- End time: `2026-07-28T17:08:24.5118019-05:00`
- Outcome: Formatting completed with exit code 0.
- Important output: No diagnostics were emitted.
- Limitations: Markdown prose is reviewed separately.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T17:08:29.6021841-05:00`
- End time: `2026-07-28T17:08:50.6895115-05:00`
- Outcome: No formatting changes were required.
- Important output: Exit code 0 with no diagnostics.
- Limitations: None beyond formatter scope.
- Status: **Passed**

## Post-format build and test confirmation

- Command: `dotnet build --configuration Release --no-restore`
- Start time: `2026-07-28T17:08:57.2979583-05:00`
- End time: `2026-07-28T17:09:00.5356426-05:00`
- Outcome: All projects compiled after formatting.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: No restore was attempted by design.
- Status: **Passed**

- Command: `dotnet test --configuration Release --no-build`
- Start time: `2026-07-28T17:09:05.3577811-05:00`
- End time: `2026-07-28T17:09:08.8121034-05:00`
- Outcome: All 135 tests passed again with 0 failures and 0 skips.
- Important output: Unit 103, Integration 3, Worker 7, Security 20, and PowerShell boundary 2.
- Limitations: Tests used the immediately preceding Release build.
- Status: **Passed**

## Web startup and endpoints

- Command: `dotnet run --no-launch-profile --project .\src\WindowsScriptRunner.Web\WindowsScriptRunner.Web.csproj`, with validation-only `ASPNETCORE_URLS=http://127.0.0.1:5094`
- Outcome: Web started and listened on `http://127.0.0.1:5094`. `/`, `/Scripts`, `/Jobs`, `/Workers`, `/Audit`, `/Administration`, and `/health` each returned HTTP 200; health returned 20 bytes.
- Important output: `Now listening on: http://127.0.0.1:5094`; endpoint checks returned status 200 for every requested path.
- Limitations: The command backend could not deliver Ctrl+C, so the exact listening process was resolved by port and stopped after successful endpoint validation; the `dotnet run` wrapper consequently returned exit code 1. The existing HTTPS redirect warning appeared under the validation-only HTTP URL.
- Status: **Passed**

No database connection, PowerShell child process, or sensitive value appeared in startup output. The validation listener was not left running.

## Worker startup and shutdown

- Command: `dotnet run --no-launch-profile --project .\src\WindowsScriptRunner.Worker\WindowsScriptRunner.Worker.csproj`, launched by an in-memory Python process-control harness
- Start time: `2026-07-28T17:10:15.3782448-05:00`
- End time: `2026-07-28T17:10:21.4509137-05:00`
- Outcome: Worker started, logged the Phase 1 no-execution limitation, emitted a heartbeat, received Ctrl+Break cancellation, logged clean shutdown, and exited with code 0.
- Important output: `Worker heartbeat`, `Worker cancellation requested.`, `Windows Script Runner worker stopped cleanly.`, and `WORKER_EXIT_CODE 0`.
- Limitations: An environment-only one-second heartbeat interval was used. Checked-in configuration remains unchanged.
- Status: **Passed**

No database access, PowerShell child process, job claim, or script execution occurred.

## Architecture and remediation coverage

- Command/evidence: Final Security and Unit test results plus source/process inspection
- Outcome: Source `.csproj` allowlists remain enforced; Domain and Contracts have no project references; Web has no Worker or PowerShell reference; no database or PowerShell process-launch implementation was found. Tests cover case-insensitive identity equality, requested-phase enforcement, secure credential-reference validation, bounded audit metadata, strong ID default-value protection, duplicate script-version IDs, disabled submission, and the prior remediation protections.
- Important output: Security 20 passed and Unit 103 passed.
- Limitations: These tests do not claim Phase 3 persistence, production authentication/authorization, external vault retrieval, script execution, or runtime governance for already-submitted jobs after script disable.
- Status: **Passed**

## Failed, blocked, and not-run summary

- Required final checks: no Failed or Blocked items.
- Corrected intermediate item: one focused unit run failed because existing approval tests still created DryRun-requested jobs; tests were corrected to request Execute for approval scenarios and the unit suite then passed.
- Web process graceful Ctrl+C delivery through the command backend was **Blocked**; endpoint validation passed and the exact process was stopped by resolved listening PID.
- SQL Server, Entity Framework Core, migrations, repository implementations, PowerShell execution, authentication, authorization, APIs, Razor Page feature work, deployment, and all Phase 3 work: **NotRun** because they are outside this remediation scope.
- GitHub Actions: **NotRun** because PR #1 reports no checks; no CI success is claimed.

# Phase 2 Third Review Remediation

Validation date: 2026-07-28. All times are America/Chicago (`-05:00`). Commands ran from the repository root unless otherwise noted.

## Baseline before editing

- Command: `dotnet restore`
- Start time: `2026-07-28T17:31:20.8718920-05:00`
- End time: `2026-07-28T17:31:23.5514117-05:00`
- Outcome: All projects were up to date before third-review remediation edits.
- Important output: `All projects are up-to-date for restore.`
- Limitations: Restore validates dependencies, not runtime behavior.
- Status: **Passed**

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T17:31:27.3168095-05:00`
- End time: `2026-07-28T17:31:38.3608159-05:00`
- Outcome: All projects compiled before third-review remediation edits.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: Compilation is not deployment validation.
- Status: **Passed**

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T17:31:42.8665896-05:00`
- End time: `2026-07-28T17:31:51.4252208-05:00`
- Outcome: The pre-remediation suite passed with 135 tests.
- Important output: Unit 103, Integration 3, Worker 7, Security 20, and PowerShell boundary 2; 0 failed and 0 skipped.
- Limitations: This baseline validates the reviewed commit before the third-review fixes.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T17:31:55.4518574-05:00`
- End time: `2026-07-28T17:32:16.5567515-05:00`
- Outcome: No formatting changes were required before remediation edits.
- Important output: Exit code 0 with no diagnostics.
- Limitations: Markdown prose is reviewed separately.
- Status: **Passed**

## Focused remediation coverage

- Command: `dotnet test .\tests\WindowsScriptRunner.UnitTests\WindowsScriptRunner.UnitTests.csproj --configuration Release --filter "FullyQualifiedName~Execution|FullyQualifiedName~Transition|FullyQualifiedName~ApplicationHandler"`
- Outcome: Passed.
- Important output: 66 passed, 0 failed, 0 skipped.
- Coverage: Active execution attempts cannot be orphaned by direct terminal transitions; terminal execution outcomes complete the active `JobExecution` and parent `Job` together; application handlers reject generic terminalization for active execution attempts.
- Limitations: Focused filter does not include all enum or script-version tests.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.UnitTests\WindowsScriptRunner.UnitTests.csproj --configuration Release --filter "FullyQualifiedName~Script|FullyQualifiedName~Enum|FullyQualifiedName~Identifier"`
- Outcome: Passed.
- Important output: 170 passed, 0 failed, 0 skipped.
- Coverage: Execute-capable script versions require DryRun support before publication and submission; undefined `RiskLevel`, `ExecutionPhase`, `ReportFormat`, `ScriptParameterType`, `ApprovalDecision`, `ExecutionOutcome`, and `JobStatus` values are rejected at domain or application boundaries before mutation.
- Limitations: Focused filter intentionally overlaps broader unit coverage.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.IntegrationTests\WindowsScriptRunner.IntegrationTests.csproj --configuration Release`
- Start time: `2026-07-28T17:42:59.6043867-05:00`
- End time: `2026-07-28T17:43:06.2294612-05:00`
- Outcome: Passed.
- Important output: 3 passed, 0 failed, 0 skipped.
- Limitations: Integration tests remain in-memory and database-free.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.WorkerTests\WindowsScriptRunner.WorkerTests.csproj --configuration Release`
- Start time: `2026-07-28T17:43:12.1664832-05:00`
- End time: `2026-07-28T17:43:19.5653910-05:00`
- Outcome: Passed.
- Important output: 7 passed, 0 failed, 0 skipped.
- Limitations: Tests validate worker heartbeat/cancellation/failure behavior, not real job processing.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.SecurityTests\WindowsScriptRunner.SecurityTests.csproj --configuration Release`
- Start time: `2026-07-28T17:43:23.9164122-05:00`
- End time: `2026-07-28T17:43:32.1571718-05:00`
- Outcome: Passed.
- Important output: 20 passed, 0 failed, 0 skipped.
- Limitations: Architecture/security tests do not claim production authentication, SQL security, or runtime sandboxing.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.PowerShellTests\WindowsScriptRunner.PowerShellTests.csproj --configuration Release`
- Start time: `2026-07-28T17:43:36.3882439-05:00`
- End time: `2026-07-28T17:43:42.9758210-05:00`
- Outcome: Passed.
- Important output: 2 passed, 0 failed, 0 skipped.
- Limitations: No script execution is implemented or claimed.
- Status: **Passed**

## Final restore, build, test, and formatting

- Command: `dotnet restore`
- Start time: `2026-07-28T17:43:49.1042827-05:00`
- End time: `2026-07-28T17:43:50.9314859-05:00`
- Outcome: All projects were up to date.
- Important output: `All projects are up-to-date for restore.`
- Limitations: Restore validates dependencies, not runtime behavior.
- Status: **Passed**

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T17:43:54.6499405-05:00`
- End time: `2026-07-28T17:43:58.6363462-05:00`
- Outcome: All solution projects compiled.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: No deployment or external infrastructure was exercised.
- Status: **Passed**

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T17:44:02.6817605-05:00`
- End time: `2026-07-28T17:44:10.6732324-05:00`
- Outcome: All 202 tests passed with 0 failures and 0 skips.
- Important output: Unit 170, Integration 3, Worker 7, Security 20, and PowerShell boundary 2.
- Limitations: No SQL, authentication, PowerShell execution, or external service integration is claimed.
- Status: **Passed**

- Command: `dotnet format`
- Outcome: Formatting completed with exit code 0 after line-ending normalization.
- Important output: No diagnostics were emitted.
- Limitations: Markdown prose is reviewed separately.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T17:45:08.3911219-05:00`
- End time: `2026-07-28T17:45:30.0774449-05:00`
- Outcome: No formatting changes were required after normalization.
- Important output: Exit code 0 with no diagnostics.
- Limitations: None beyond formatter scope.
- Status: **Passed**

## Post-format and post-Razor-label confirmation

- Command: `dotnet build --configuration Release --no-restore`
- Start time: `2026-07-28T17:48:13.0118652-05:00`
- End time: `2026-07-28T17:48:16.3949988-05:00`
- Outcome: All projects compiled after formatting and the phase-label wording update.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: No restore was attempted by design.
- Status: **Passed**

- Command: `dotnet test --configuration Release --no-build`
- Start time: `2026-07-28T17:48:20.1430710-05:00`
- End time: `2026-07-28T17:48:23.6155306-05:00`
- Outcome: All 202 tests passed again with 0 failures and 0 skips.
- Important output: Unit 170, Integration 3, Worker 7, Security 20, and PowerShell boundary 2.
- Limitations: Tests used the immediately preceding Release build.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T17:48:28.2379159-05:00`
- End time: `2026-07-28T17:48:49.7126089-05:00`
- Outcome: No formatting changes were required.
- Important output: Exit code 0 with no diagnostics.
- Limitations: None beyond formatter scope.
- Status: **Passed**

## Web startup and endpoints

- Command: `dotnet run --no-launch-profile --project .\src\WindowsScriptRunner.Web\WindowsScriptRunner.Web.csproj`, with validation-only `ASPNETCORE_URLS=http://127.0.0.1:5094`
- Outcome: Web started and listened on `http://127.0.0.1:5094`. `/health` returned HTTP 200 with `{"status":"Healthy"}` and `/` returned HTTP 200 with 4,996 bytes.
- Important output: `Now listening on: http://127.0.0.1:5094`; health returned 20 bytes.
- Limitations: Direct TTY launch was rejected by the command host before the app started. The command backend could not deliver Ctrl+C to the non-interactive process, so the exact listener PID was resolved by port and stopped after successful endpoint validation; the `dotnet run` wrapper consequently returned exit code 1. The expected HTTPS redirect warning appeared under the validation-only HTTP URL. One first landing-page request command used reserved PowerShell variable `$HOME`, so only the health request succeeded in that command; the landing-page request was immediately rerun with a safe variable and passed.
- Status: **Passed**

No database connection, PowerShell child process, or sensitive value appeared in startup output. The validation listener was not left running.

## Worker startup and shutdown

- Command: `dotnet run --no-launch-profile --project .\src\WindowsScriptRunner.Worker\WindowsScriptRunner.Worker.csproj`, with validation-only `Worker__HeartbeatIntervalSeconds=1`
- Outcome: Worker started, logged the phase-neutral no-execution limitation, and emitted repeated heartbeat messages.
- Important output: `Windows Script Runner worker started.`, `Job execution is not implemented in the current scaffold.`, and `Worker heartbeat`.
- Limitations: The command backend could not deliver Ctrl+C to the non-interactive process. The worker validation process was stopped and a follow-up process check confirmed no Worker validation process remained. One first stop command used an overly broad command-line match and exited nonzero after matching its own shell process; a narrower follow-up check confirmed no actual Worker executable or dotnet run wrapper remained.
- Status: **Passed**

No database access, PowerShell child process, job claim, or script execution occurred.

## Architecture and remediation coverage

- Command/evidence: Final Security and Unit test results plus source/process inspection.
- Start time: Source/process inspection started `2026-07-28T17:48:04.8130298-05:00`
- End time: Source/process inspection ended `2026-07-28T17:48:07.1929143-05:00`
- Outcome: Source `.csproj` allowlists remain enforced; Domain and Contracts have no project references; Web has no Worker or PowerShell reference; no database or PowerShell process-launch implementation was found. Tests cover active execution attempt terminalization, Execute-with-DryRun enforcement, defined-enum guards, requested-phase enforcement, trusted policy capture, secure credential-reference validation, bounded audit metadata, strong ID protections, and the prior remediation protections.
- Important output: Security 20 passed, Unit 170 passed, no web validation listener remained, and no worker validation process remained. The only source scan matches for SQL-client names are the explicit denylist strings in security tests; the `System.Management.Automation` match is historical validation-report prose.
- Limitations: These tests do not claim Phase 3 persistence, production authentication/authorization, external vault retrieval, script execution, or runtime governance for already-submitted jobs after script disable.
- Status: **Passed**

## Corrected intermediate failures and blocked harness attempts

- The first intermediate build after making `JobExecution.Start` and `JobExecution.Complete` internal failed because an existing unit test still called `Complete` directly. The test was corrected to exercise completion through `Job.RecordTerminalExecutionOutcome`. Initial status: **Failed**; corrected status: **Passed**.
- A second intermediate build failed because that converted test call initially omitted the acting user argument. The argument was added and the subsequent build passed. Initial status: **Failed**; corrected status: **Passed**.
- The first `dotnet format --verify-no-changes` after edits failed on line-ending diagnostics introduced by the patched blocks. `dotnet format` normalized the files, and verify then passed. Initial status: **Failed**; corrected status: **Passed**.
- Direct TTY Web launch and Ctrl+C delivery for non-interactive Web/Worker validation processes were **Blocked** by the command backend; startup and endpoint/heartbeat validation passed, and exact process cleanup was confirmed.

## Failed, blocked, and not-run summary

- Required final checks: no Failed items remain.
- Blocked harness capabilities are recorded above and were worked around without weakening product code.
- SQL Server, Entity Framework Core, migrations, repository implementations, PowerShell execution, authentication, authorization, APIs, Razor Page feature work beyond stale phase-label wording, deployment, and all Phase 3 work: **NotRun** because they are outside this remediation scope.
- GitHub Actions: **NotRun** because PR #1 reports no checks; no CI success is claimed.

# Phase 2 Fourth Review Remediation

Validation date: 2026-07-28. All times are America/Chicago (`-05:00`). Commands ran from the repository root unless otherwise noted.

## Baseline before editing

- Command: `dotnet restore`
- Start time: `2026-07-28T20:55:10.7054013-05:00`
- End time: `2026-07-28T20:55:13.4485771-05:00`
- Outcome: All projects were up to date before fourth-review remediation edits.
- Important output: `All projects are up-to-date for restore.`
- Limitations: Restore validates dependencies, not runtime behavior.
- Status: **Passed**

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T20:55:20.2367213-05:00`
- End time: `2026-07-28T20:55:31.6495797-05:00`
- Outcome: All projects compiled before fourth-review remediation edits.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: Compilation is not deployment validation.
- Status: **Passed**

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T20:55:38.5276316-05:00`
- End time: `2026-07-28T20:55:47.3676488-05:00`
- Outcome: The pre-remediation suite passed with 202 tests.
- Important output: Unit 170, Integration 3, Worker 7, Security 20, and PowerShell boundary 2; 0 failed and 0 skipped.
- Limitations: This baseline validates the reviewed commit before the fourth-review fixes.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T20:55:52.2703171-05:00`
- End time: `2026-07-28T20:56:13.9573019-05:00`
- Outcome: No formatting changes were required before remediation edits.
- Important output: Exit code 0 with no diagnostics.
- Limitations: Markdown prose is reviewed separately.
- Status: **Passed**

## Focused remediation coverage

- Command: `dotnet test .\tests\WindowsScriptRunner.UnitTests\WindowsScriptRunner.UnitTests.csproj --configuration Release --filter "FullyQualifiedName~Parameter|FullyQualifiedName~GetJob|FullyQualifiedName~ApplicationHandler"`
- Outcome: Passed.
- Important output: 73 passed, 0 failed, 0 skipped.
- Coverage: Tests cover binding-only `JobParameter` storage, absence of public security-metadata constructors, pinned-definition write validation/audit classification, the reviewed metadata-spoofing exploit, draft/submitted/terminal redaction, non-sensitive display, SecureReference redaction, fail-closed unknown/invalid parameter bindings, no-mutation invalid writes, and cancellation propagation to job/script repositories.
- Limitations: Exact start/end timestamps were not printed for this focused command; the complete final suite below has timestamped evidence.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.SecurityTests\WindowsScriptRunner.SecurityTests.csproj --configuration Release`
- Outcome: Passed.
- Important output: 22 passed, 0 failed, 0 skipped.
- Coverage: Reflection checks verify `JobParameter` has no public constructor accepting sensitivity or parameter type and `GetJobHandler` depends on the trusted script repository.
- Limitations: Exact start/end timestamps were not printed for this focused command; the complete final suite below has timestamped evidence.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.IntegrationTests\WindowsScriptRunner.IntegrationTests.csproj --configuration Release`
- Outcome: Passed.
- Important output: 3 passed, 0 failed, 0 skipped.
- Limitations: Integration tests remain in-memory and database-free.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.WorkerTests\WindowsScriptRunner.WorkerTests.csproj --configuration Release`
- Outcome: Passed.
- Important output: 7 passed, 0 failed, 0 skipped.
- Limitations: Tests validate worker heartbeat/cancellation/failure behavior, not real job processing.
- Status: **Passed**

- Command: `dotnet test .\tests\WindowsScriptRunner.PowerShellTests\WindowsScriptRunner.PowerShellTests.csproj --configuration Release`
- Outcome: Passed.
- Important output: 2 passed, 0 failed, 0 skipped.
- Limitations: No script execution is implemented or claimed.
- Status: **Passed**

## Final restore, build, test, and formatting

- Command: `dotnet restore`
- Start time: `2026-07-28T21:03:47.2382151-05:00`
- End time: `2026-07-28T21:03:49.0509678-05:00`
- Outcome: All projects were up to date.
- Important output: `All projects are up-to-date for restore.`
- Limitations: Restore validates dependencies, not runtime behavior.
- Status: **Passed**

- Command: `dotnet build --configuration Release`
- Start time: `2026-07-28T21:03:53.7273957-05:00`
- End time: `2026-07-28T21:03:57.8077375-05:00`
- Outcome: All solution projects compiled.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: No deployment or external infrastructure was exercised.
- Status: **Passed**

- Command: `dotnet test --configuration Release`
- Start time: `2026-07-28T21:04:02.4559456-05:00`
- End time: `2026-07-28T21:04:10.7381238-05:00`
- Outcome: All 222 tests passed with 0 failures and 0 skips.
- Important output: Unit 188, Security 22, Integration 3, Worker 7, and PowerShell boundary 2.
- Limitations: No SQL, authentication, PowerShell execution, or external service integration is claimed.
- Status: **Passed**

- Command: `dotnet format`
- Start time: `2026-07-28T21:04:16.0446208-05:00`
- End time: `2026-07-28T21:04:37.7319198-05:00`
- Outcome: Formatting completed with exit code 0.
- Important output: No diagnostics were emitted.
- Limitations: Markdown prose is reviewed separately.
- Status: **Passed**

- Command: `dotnet format --verify-no-changes`
- Start time: `2026-07-28T21:04:41.9048222-05:00`
- End time: `2026-07-28T21:05:03.6183075-05:00`
- Outcome: No formatting changes were required.
- Important output: Exit code 0 with no diagnostics.
- Limitations: None beyond formatter scope.
- Status: **Passed**

- Command: `dotnet build --configuration Release --no-restore`
- Start time: `2026-07-28T21:05:11.3644131-05:00`
- End time: `2026-07-28T21:05:15.2157164-05:00`
- Outcome: All projects compiled after formatting.
- Important output: `Build succeeded. 0 Warning(s), 0 Error(s).`
- Limitations: No restore was attempted by design.
- Status: **Passed**

- Command: `dotnet test --configuration Release --no-build`
- Start time: `2026-07-28T21:05:20.3589619-05:00`
- End time: `2026-07-28T21:05:24.4034382-05:00`
- Outcome: All 222 tests passed again with 0 failures and 0 skips.
- Important output: Unit 188, Security 22, Integration 3, Worker 7, and PowerShell boundary 2.
- Limitations: Tests used the immediately preceding Release build.
- Status: **Passed**

## Web startup and endpoints

- Command: `dotnet run --project .\src\WindowsScriptRunner.Web\WindowsScriptRunner.Web.csproj`
- Outcome: Web started and listened on `http://localhost:5093` through launch settings. `/`, `/Scripts`, `/Jobs`, `/Workers`, `/Audit`, `/Administration`, and `/health` each returned HTTP 200.
- Important output: `/` returned 4,997 bytes; `/Scripts` 4,694 bytes; `/Jobs` 4,687 bytes; `/Workers` 4,695 bytes; `/Audit` 4,674 bytes; `/Administration` 4,694 bytes; `/health` 20 bytes.
- Limitations: The command backend could not deliver Ctrl+C to the non-interactive process. The listener disappeared between PID resolution and stop, causing one stale-PID stop attempt to fail after endpoint validation; a follow-up check confirmed no listener remained on port 5093. The expected HTTPS redirect warning appeared under the validation HTTP URL.
- Status: **Passed**

No database connection, PowerShell child process, parameter value, credential-reference value, or sensitive value appeared in startup output. The validation listener was not left running.

## Worker startup and shutdown

- Command: `dotnet run --project .\src\WindowsScriptRunner.Worker\WindowsScriptRunner.Worker.csproj`, with validation-only `Worker__HeartbeatIntervalSeconds=1`
- Outcome: Worker started, logged the phase-neutral no-execution limitation, and emitted repeated heartbeat messages.
- Important output: `Windows Script Runner worker started.`, `Job execution is not implemented in the current scaffold.`, and `Worker heartbeat`.
- Limitations: The command backend could not deliver Ctrl+C to the non-interactive process. The exact Worker executable PID was stopped after successful heartbeat validation, so the wrapper exited nonzero; a follow-up process check confirmed no Worker validation process remained.
- Status: **Passed**

No database access, PowerShell child process, job claim, or script execution occurred.

## Architecture and remediation coverage

- Command/evidence: Final Security and Unit test results plus source/process inspection.
- Start time: Source/process inspection started `2026-07-28T21:07:05.9092490-05:00`
- End time: Source/process inspection ended `2026-07-28T21:07:08.7723520-05:00`
- Outcome: Source `.csproj` allowlists remain enforced; Domain and Contracts have no project references; Web has no Worker or PowerShell reference; no database or PowerShell process-launch implementation was found. `JobParameter` no longer stores `ParameterType` or `IsSensitive`, `GetJobHandler` loads the pinned script version for response classification, and no production code references stale `JobParameter.IsSensitive`, `JobParameter.ParameterType`, or `GetSafeDisplayValue` patterns.
- Important output: Unit 188 passed, Security 22 passed, no web validation listener remained, and no worker validation process remained. The only source scan matches for SQL-client names are explicit denylist strings in security tests; the `System.Management.Automation` matches are historical validation-report prose.
- Limitations: These tests do not claim Phase 3 persistence, production authentication/authorization, external vault retrieval, script execution, or runtime governance for already-submitted jobs after script disable.
- Status: **Passed**

## Corrected intermediate failures and blocked harness attempts

- No product-code or test failures occurred during focused or full validation after the trust-boundary redesign.
- Ctrl+C delivery for non-interactive Web/Worker validation processes was **Blocked** by the command backend; endpoint and heartbeat validation passed, and process cleanup was confirmed.
- One Web cleanup attempt failed because the resolved listener PID no longer existed by the time `Stop-Process` ran. A follow-up port check confirmed no listener remained. Initial cleanup status: **Failed**; final cleanup status: **Passed**.

## Failed, blocked, and not-run summary

- Required final checks: no Failed items remain.
- Blocked harness capabilities are recorded above and were worked around without weakening product code.
- SQL Server, Entity Framework Core, migrations, repository implementations, PowerShell execution, authentication, authorization, APIs, Razor Page feature work, deployment, and all Phase 3 work: **NotRun** because they are outside this remediation scope.
- GitHub Actions: **NotRun** because PR #1 reports no checks; no CI success is claimed.

# Phase 3 SQL Server Persistence

Validation date: 2026-07-29. Times are America/Chicago (`-05:00`). Commands ran from the repository root unless noted.

## Starting gate and baseline

- Phase 2 merge commit `bc7489517097f038fd7b048cfd3df11fdc230c36` was an ancestor of updated `main`; the ancestry command exited 0.
- PR #1 was merged, no Phase 2 PR remained open, `main` matched `origin/main`, and the starting worktree was clean.
- Phase 3 branch: `agent/phase-3-sql-server-persistence`, created from merge commit `bc74895`.
- Baseline `dotnet restore`: `2026-07-29T12:38:58-05:00` to `2026-07-29T12:39:01-05:00`, exit 0, Passed.
- Baseline `dotnet build --configuration Release`: `2026-07-29T12:39:01-05:00` to `2026-07-29T12:39:12-05:00`, exit 0, 0 warnings and 0 errors, Passed.
- Baseline `dotnet test --configuration Release`: `2026-07-29T12:39:12-05:00` to `2026-07-29T12:39:21-05:00`, exit 0, 310 passed, 0 failed, 0 skipped. Counts: Unit 276, Security 22, Integration 3, Worker 7, PowerShell boundary 2.
- Baseline `dotnet format --verify-no-changes`: `2026-07-29T12:39:21-05:00` to `2026-07-29T12:39:43-05:00`, exit 0, Passed.

## Packages and tooling

- EF Core, EF Core Design, EF Core SQL Server, EF health checks, and repository-local `dotnet-ef`: 10.0.10.
- `Microsoft.Data.SqlClient`: 6.1.1, directly referenced only where SQL error classification or real SQL test setup uses its APIs.
- Microsoft configuration, dependency injection, hosting, logging, and options packages added at 10.0.10 through central package management.
- `.config/dotnet-tools.json` is the repository-local tool manifest. No global tool was installed.
- Source boundary tests prove EF/SQL provider packages remain in Infrastructure, Domain and Contracts have no EF attributes, Application/Web/Worker have no `DbContext`, Web/Worker have no direct SqlClient package, and Worker/Infrastructure/PowerShell references remain isolated.

## Schema and persistence design

- `WindowsScriptRunnerDbContext` uses SQL Server, default schema `wsr`, and migration history `wsr.__EFMigrationsHistory`.
- Separate internal persistence entities and explicit Fluent API mappings cover 16 tables: `ScriptDefinitions`, `ScriptVersions`, `ScriptVersionPhases`, `ScriptVersionReportFormats`, `ScriptParameterDefinitions`, `ScriptParameterAllowedValues`, `Jobs`, `JobTargets`, `JobParameters`, `JobExecutions`, `JobApprovals`, `WorkerNodes`, `WorkerCapabilities`, `CredentialReferences`, `AuditEvents`, and `AuditEventProperties`.
- All strong IDs use `uniqueidentifier`; timestamps use `datetimeoffset(7)` and are normalized to UTC on write; SHA-256 metadata uses fixed-length storage; enums use checked stable strings.
- Mutable roots `ScriptDefinitions`, `Jobs`, `WorkerNodes`, and `CredentialReferences` use SQL Server `rowversion`.
- Aggregate-owned children cascade. A composite Job-to-version relationship guarantees the pinned version belongs to the pinned script; Job-to-script, Job-to-version, and execution-to-worker relationships use `NO ACTION`.
- Unique, check, and filtered indexes cover normalized identities, semantic versions, parameter/target/capability/property names, credential provider/hash pairs, job access patterns, audit access patterns, and one active execution per job.
- SQL triggers enforce published Execute-with-DryRun and allowed-values-only-for-Enum rules that cross table boundaries.
- No production seed data, raw credential column, Phase 4 queue table, polling index, lease, claim, or scheduling construct was added.

## Migration generation and inspection

- Migration: `20260729175606_InitialSqlServerPersistence` / `InitialSqlServerPersistence`.
- The generated migration, designer, and model snapshot were inspected for schema, keys, delete behavior, indexes, filter, rowversion, constraints, enum storage, lengths, nullability, triggers, and migration history.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes ... --no-build`: `2026-07-29T13:40:09.7330855-05:00` to `2026-07-29T13:40:14.6204033-05:00`, exit 0, `No changes have been made to the model since the last migration.`
- Repository policy ignores generated `artifacts/`, so the idempotent deployment SQL is intentionally not committed. The SQL tests generate the idempotent script from the migration assembly, verify it contains no server or credentials, and apply it twice.

## Real SQL Server runtime and test databases

- Runtime: legacy installed SQL Server development instance, accessed with Windows integrated authentication.
- `sqlcmd` was available. Docker client was present, but the Docker daemon was unavailable; Testcontainers was not needed because the legacy SQL development runtime was available.
- Each SQL test creates a GUID-named disposable database, applies the real migration, uses isolated contexts/scopes, and deletes the database afterward.
- SQLite and EF InMemory were not used as SQL Server evidence.

## SQL Server integration results

- Explicit command: `dotnet test .\tests\WindowsScriptRunner.SqlServerTests\WindowsScriptRunner.SqlServerTests.csproj --configuration Release --no-build`
- Start: `2026-07-29T13:39:50.0962250-05:00`
- End: `2026-07-29T13:40:00.3671648-05:00`
- Exit: 0
- Result: 19 passed, 0 failed, 0 skipped.
- Migration tests: 2 passed. Empty-database apply, second apply no-op, `wsr` history, table/index/filter/rowversion/FK/trigger metadata, rollback to zero, generated idempotent SQL applied twice, and migration restore all passed.
- Repository and mapping tests: 7 SQL tests plus 7 focused unit mapping tests passed. They cover complete script graphs, exact strong IDs and fields, graph updates without duplicate rows, complete terminal jobs, secure-reference redaction, draft/submitted/approved/executing/terminal states, Validation-only/DryRun-only/ReadOnly completion, optional parameter row removal, Worker, CredentialReference duplicate/collision handling, and append-only audit staging.
- Transaction tests: aggregate plus audit atomic commit and forced audit-constraint rollback both passed. The rollback left neither the aggregate update nor failed audit data.
- Concurrency tests: stale Job, ScriptDefinition, and WorkerNode writes produced bounded `ApplicationConflictException`; winning state remained, and a stale Job audit did not commit.
- Constraint test: one real-SQL test executed 17 rejection scenarios covering case-only duplicate names, semantic versions, parameter/target/binding/execution/capability/property duplicates, one active execution, incomplete execution output, normalized Worker name, invalid enum, timestamp order, partial policy, Enum-only allowed values, and Execute-with-DryRun publication.
- Cancellation, query behavior, composition, and health tests passed. Representative aggregate SQL was bounded, parameterized, and split; readiness was healthy when migrated, unhealthy when migrations were pending, and unhealthy when the database was unavailable.

## Final build, test, and formatting

- `dotnet tool restore`: `2026-07-29T13:37:31.3882708-05:00` to `2026-07-29T13:37:31.9148944-05:00`, exit 0, dotnet-ef 10.0.10 restored.
- `dotnet restore`: `2026-07-29T13:37:37.9751320-05:00` to `2026-07-29T13:37:39.8481196-05:00`, exit 0, all projects up to date.
- `dotnet build --configuration Release`: `2026-07-29T13:37:44.4571597-05:00` to `2026-07-29T13:37:49.2328916-05:00`, exit 0, 0 warnings and 0 errors.
- `dotnet test --configuration Release`: `2026-07-29T13:37:55.7914356-05:00` to `2026-07-29T13:38:10.6788120-05:00`, exit 0, 349 passed, 0 failed, 0 skipped. Counts: Unit 283, Security 35, SQL Server 19, Integration 3, Worker 7, PowerShell boundary 2.
- `dotnet format`: `2026-07-29T13:38:16.6917400-05:00` to `2026-07-29T13:38:41.9290103-05:00`, exit 0.
- `dotnet format --verify-no-changes`: `2026-07-29T13:38:47.9571098-05:00` to `2026-07-29T13:39:13.2315808-05:00`, exit 0.
- `dotnet build --configuration Release --no-restore`: `2026-07-29T13:39:21.1724388-05:00` to `2026-07-29T13:39:25.0247762-05:00`, exit 0, 0 warnings and 0 errors.
- `dotnet test --configuration Release --no-build`: `2026-07-29T13:39:30.4900528-05:00` to `2026-07-29T13:39:41.5073024-05:00`, exit 0, the same 349 passed with 0 failed and 0 skipped.
- Review-remediation revalidation on `2026-07-29T16:36:17-05:00`: Release build passed with 0 warnings and 0 errors; the full suite passed 362 tests (Unit 286, Security 35, SQL Server 29, Integration 3, Worker 7, PowerShell boundary 2); formatting verification passed; and EF reported no pending model changes.

## Web, Worker, and health validation

- A migrated disposable SQL Server database was configured with `ApplyMigrationsOnStartup=false`.
- Web ran from its project content root in Production on validation-only HTTP port 5096. `/`, `/Scripts`, `/Jobs`, `/Workers`, `/Audit`, `/Administration`, `/health`, `/health/live`, and `/health/ready` each returned HTTP 200.
- Migration history remained exactly one after Web startup, proving startup did not reapply a migration.
- After the exact disposable database was dropped, `/health/ready` returned 503 while `/health/live` remained 200.
- Web had zero child processes and zero PowerShell children. Logs contained generic SQL command/health output without connection strings, parameter values, credentials, or the database name.
- Worker ran from its project content root in Production with a one-second validation heartbeat. It resolved Infrastructure, logged the existing no-execution limitation, and emitted heartbeats.
- Worker migration history remained exactly one. It had zero child processes and zero PowerShell children; no polling, claiming, script execution, or database command appeared.
- Existing seven Worker cancellation, pacing, clean-stop, option-validation, and unexpected-failure tests passed in the final suite.
- The exact Web and Worker executable PIDs were resolved and stopped. Port 5096 had no listener, no Worker process remained, and both named disposable databases were dropped.

## Source and security inspection

- Production `SaveChangesAsync` exists only in `SqlUnitOfWork`; repositories and `SqlAuditWriter` never save.
- Sensitive-data logging is explicitly false. `UseSqlServer`, SqlClient APIs, and `DbContext` occur only in Infrastructure production source.
- Production source contains no `EnsureCreated`, `EnsureDeleted`, `HasData`, embedded SQL credentials, direct Web/Worker SQL package, or Phase 4 process-launch implementation.
- The only credential-marker scan matches are intentional domain/security denylist strings and test assertions. The vendor `wwwroot` match is unrelated minified JavaScript.
- No connection string, password, generated database log, environment-specific server, or SQL artifact is staged for commit.

## Corrected intermediate failures and blocked harness attempts

- The first migration command using Web as startup project failed because Web correctly does not reference EF Design. The Infrastructure design-time factory was used instead; migration generation and all migration tests passed.
- Generated migration formatting initially failed the repository file-scoped namespace rule. `dotnet format` corrected it before final validation.
- Initial migration tests exposed a metadata collation conflict and trigger DDL placement inside the idempotent wrapper. The metadata query and trigger creation form were corrected, then migration tests passed.
- A query-shape test initially asserted a provider-generated parameter name. It was corrected to assert parameter presence and absence of literal IDs; it passed.
- A strengthened idempotent-script assertion caught one stale locally generated artifact after a `--no-build` command. The artifact was regenerated for inspection, and the committed test was improved to generate and validate idempotent SQL directly from the migration assembly. Final migration tests passed from repository sources alone.
- One new credential-collision test first failed compilation on xUnit analyzer rule xUnit2029. The assertion form was corrected; the focused and full suites passed.
- One new source-security test initially matched intentional credential-marker rejection strings in Domain. Its scope was corrected to production persistence/composition source while retaining repository-wide creation-shortcut checks; all 35 security tests passed.
- The command host rejected one combined Web launch/cleanup script before it executed. The validation was split into exact create, launch, probe, stop, and drop commands and passed.
- Direct Ctrl+C delivery was unavailable for the non-interactive live processes. Exact executable paths/PIDs were verified and stopped; wrapper exit code 1 after forced stop is a harness artifact, and final cleanup checks passed.

## Failed, blocked, and NotRun summary

- Failed required final items: none.
- Blocked required items: none.
- Blocked optional environment: Docker daemon/Testcontainers. Real SQL Server validation was not blocked because the legacy SQL development runtime was available and all 19 SQL tests executed.
- NotRun by Phase 3 scope: Phase 4 polling/claiming/leasing/scheduling, PowerShell execution, script discovery/manifest loading, reporting, REST APIs, new Razor features, authentication, authorization, external secret retrieval, notifications, deployment automation, containers, Kubernetes, and production installation.
- NotRun environment claims: production SQL Server deployment, external SQL authentication, and production rollback. SQL migration rollback and idempotent application were validated.

# Phase 4 Worker Foundation and Queue Processing

Validation date: 2026-07-29. Times are America/Chicago (`-05:00`). Commands ran from the repository root.

## Starting gate and baseline

- Phase 3 merge commit `5a1e6de` was fetched to `main`, was an ancestor of the Phase 4 branch, and matched the required merged PR #2 state.
- PR #2 was merged; no open PR, issue, unresolved review thread, local/remote Phase 4 branch, or dirty starting file blocked Phase 4.
- Phase 4 branch: `agent/phase-4-worker-queue-processing`.
- Baseline tool restore: `2026-07-29T17:14:49-05:00`, exit 0, dotnet-ef 10.0.10.
- Baseline restore: `2026-07-29T17:14:49-05:00` to `17:14:52-05:00`, exit 0.
- Baseline Release build: `2026-07-29T17:14:52-05:00` to `17:15:06-05:00`, exit 0, 0 warnings/errors.
- Baseline full test: `2026-07-29T17:15:06-05:00` to `17:15:24-05:00`, exit 0, 362 passed: Unit 286, Security 35, SQL Server 29, Integration 3, Worker 7, PowerShell boundary 2.
- Baseline format verification: `2026-07-29T17:15:24-05:00` to `17:15:48-05:00`, exit 0.
- Baseline EF pending-model check: `2026-07-29T17:15:48-05:00` to `17:15:57-05:00`, exit 0, none pending.

## Domain lease model and Application contracts

- Added `JobWorkKind` (`DryRun`, `Execute`), strong `JobLeaseId`, fenced `JobLeaseCredentials`, aggregate-owned `JobLease`, timestamp/ownership invariants, renewal, safe release, and state-specific expiration recovery.
- DryRun acquisition remains `DryRunQueued`; Execute acquisition moves to `Claimed`. Active expiration records timed-out state/outcome. Completion removes the lease.
- Worker-controlled transitions require current lease ID, worker ID, and fencing token. Stale operations fail before mutation.
- `WorkerNode` now atomically synchronizes complete capability sets and computes liveness from enabled state plus heartbeat freshness.
- Added safe candidate/claimed-work DTOs; worker registration/heartbeat; acquisition, renewal, release, inspection, recovery, and lease-aware lifecycle handlers; and fencing/candidate source abstractions.
- Registration/capability changes and lease lifecycle events are bounded audits. Routine heartbeat and renewal are intentionally not audited.

## Persistence, migration, and query behavior

- Migration `20260729224310_AddWorkerQueueLeases` creates `wsr.JobLeaseFencingSequence`, `wsr.JobLeases`, rowversion, checks, ownership relationships, unique lease ID, and expiration/worker/work-kind indexes.
- Migration normalizes legacy `DryRunRunning`, `Claimed`, `Executing`, and `PostValidation` states before enforcing the lease requirement and records bounded migration audits.
- Queue discovery is a bounded parameterized projection, filters exact status/work kind plus lease absence, orders by `UpdatedUtc`, `CreatedUtc`, `JobId`, and returns no parameters or credential references.
- SQL fencing uses a fixed `SELECT NEXT VALUE FOR [wsr].[JobLeaseFencingSequence]` command through the current context connection/transaction.
- Real SQL migration tests cover apply, idempotency, rollback to Phase 3, Phase 4 reapply, table/sequence/check/index/FK metadata, and no pending model change.

## Worker behavior

- Startup owns a stable configured node identity, synchronizes capabilities, rejects disabled/name-mismatched identities, records the first heartbeat, and commits once.
- Persistent heartbeat uses a fresh scope; failure immediately pauses claims, retries with bounded backoff, and becomes fatal after the liveness window. Normal heartbeats write no audit.
- `JobWorkHandlerRegistry` rejects duplicates and determines the only supported candidate kinds. Production registers zero handlers.
- Queue polling is non-overlapping, bounded by available slots and candidate batch, tracks all dispatch tasks, observes exceptions/cancellation, and uses separate empty/persistence exponential backoffs with injected jitter.
- Renewal reuses lease ID/worker/fencing credentials through fresh scopes and cancels handlers on lease loss or when safe renewal can no longer be assured.
- Shutdown stops acquisition, cancels handlers, continues renewal during the configured drain, safely releases only unstarted work, and leaves active work for expiration recovery after timeout.
- Expired recovery uses bounded discovery and fresh scopes, ignores expected stale races, and atomically writes expired/recovered audits.
- Built-in metrics cover queue polls/claims/conflicts/empty polls, dispatch outcomes, lease renewal/loss/recovery, heartbeat outcomes, active dispatches, and available slots.

## Focused and real SQL results

- Domain/Application focused Unit tests passed, including acquisition, renewal, release, stale fencing, recovery, capability synchronization, registration, heartbeat, and cancellation.
- Worker focused suite: 37 passed, 0 failed, 0 skipped. Coverage includes empty/persistence backoff separation and reset, jitter bounds, handler registry, zero-handler behavior, supported-kind filtering, concurrency, completion slot release, observed exception/cancellation, renewal, immediate post-backoff renewal retry, lost-lease cancellation, invariant release, shutdown drain/completion/timeout, liveness-bounded heartbeat failure, development-only ephemeral identity, malformed capability validation, dispatch-task fault containment, and validated backoff bounds.
- Security focused suite: 42 passed, 0 failed, 0 skipped. Source/reflection tests cover PowerShell/process absence, safe descriptors, non-secret leases, fenced commands, persistence boundaries, and zero production handler implementations.
- SQL Server focused suite: 43 passed, 0 failed, 0 skipped against the legacy SQL development runtime. Multi-worker coverage includes two-worker/one-job and four-worker/30-job races with unique ownership/fencing. SQL Server UTC coordination and expired-lease discovery use the shared database clock. Renewal/recovery and duplicate-recovery races each produce one valid winner, concurrent renewal and execution start both commit without a false job rowversion conflict, and terminal outcome retries safely after renewal commits first. Active DryRun/Execute/PostValidation recovery and stale completion rejection passed.
- Query interception proves bounded `TOP`, parameters, exact filters, deterministic ordering, lease absence, safe projection, and bounded command count.

## Final build, test, formatting, and model validation

- `dotnet tool restore`: `2026-07-29T18:10:53.5021690-05:00` to `18:10:54.0544942-05:00`, exit 0, dotnet-ef 10.0.10 restored.
- `dotnet restore`: `2026-07-29T18:10:59.1265510-05:00` to `18:11:00.9805573-05:00`, exit 0.
- `dotnet build --configuration Release`: `2026-07-29T18:11:08.7731545-05:00` to `18:11:13.2695465-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release`: `2026-07-29T18:11:18.3354210-05:00` to `18:11:37.2215913-05:00`, exit 0, 431 passed, 0 failed, 0 skipped: Unit 312, Security 42, SQL Server 40, Worker 32, Integration 3, PowerShell boundary 2.
- `dotnet format`: `2026-07-29T18:11:42.7776216-05:00` to `18:12:08.7482721-05:00`, exit 0.
- `dotnet format --verify-no-changes`: `2026-07-29T18:12:17.8645441-05:00` to `18:12:43.6955101-05:00`, exit 0.
- `dotnet build --configuration Release --no-restore`: `2026-07-29T18:12:49.1365159-05:00` to `18:12:53.0936227-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-29T18:12:58.5896094-05:00` to `18:13:14.1668063-05:00`, exit 0, the same 431 tests passed.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes ...`: `2026-07-29T18:13:19.6617271-05:00` to `18:13:27.9592647-05:00`, exit 0, no pending changes.
- Final post-inspection revalidation after recovery-actor and option-bound hardening: Release no-restore build `2026-07-29T18:20:46.5640560-05:00` to `18:20:50.9969892-05:00`, exit 0, 0 warnings/errors; no-build full test `2026-07-29T18:20:51.0122599-05:00` to `18:21:06.0397188-05:00`, exit 0, 432 passed (Unit 312, Security 42, SQL Server 40, Worker 33, Integration 3, PowerShell boundary 2); formatter and verification exit 0; EF still reports no pending model changes.
- Post-review revalidation after the bounded PR feedback fixes: tool restore, restore, Release build, formatter, formatting verification, and Release no-restore build exited 0 with 0 warnings/errors; both full no-build runs passed 435 tests (Unit 312, Security 42, SQL Server 40, Worker 36, Integration 3, PowerShell boundary 2); the real SQL rollback regression passed with a persisted `FENCINGTOKEN` audit property; EF reported no pending model changes.
- Final review closeout revalidation: tool restore, restore, Release build, formatter, formatting verification, and Release no-restore build exited 0 with 0 warnings/errors; both full no-build runs passed 437 tests (Unit 312, Security 42, SQL Server 41, Worker 37, Integration 3, PowerShell boundary 2); focused regressions proved SQL-authoritative worker coordination time, immediate post-backoff renewal retry, and heartbeat failure bounded by the liveness window; EF reported no pending model changes.
- Post-review leased-execution clock closeout: formatting verification and the Release no-restore build exited 0 with 0 warnings/errors; the full no-build run passed 438 tests (Unit 313, Security 42, SQL Server 41, Worker 37, Integration 3, PowerShell boundary 2); a focused skew regression proved execution start and terminal outcome use the SQL-authoritative worker coordination clock.
- Post-review lease-renewal concurrency closeout: formatting verification and the Release no-restore build exited 0 with 0 warnings/errors, EF reported no pending model changes, and the focused real-SQL race plus full no-build run passed 439 tests (Unit 313, Security 42, SQL Server 42, Worker 37, Integration 3, PowerShell boundary 2); renewal and execution start committed concurrently without a false job rowversion conflict.
- Current-head Codex review closeout: formatting verification and the Release no-restore build exited 0 with 0 warnings/errors, EF reported no pending model changes, focused regressions proved SQL-authoritative queue-entry timing despite application-host skew and bounded terminal-resolution retry after renewal wins the lease-row race, and the full no-build run passed 441 tests (Unit 314, Security 42, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 2).

## Runtime validation

- A GUID-scoped disposable SQL Server database was migrated through both migrations with startup migration disabled.
- Web ran in Production on `http://127.0.0.1:5097`. `/`, `/Scripts`, `/Jobs`, `/Workers`, `/Audit`, `/Administration`, `/health`, `/health/live`, and `/health/ready` returned HTTP 200.
- Migration history remained two. With the exact disposable database offline, readiness returned 503 while liveness remained 200; readiness recovered to 200 after SQL returned.
- Worker ran in Production with stable ID `44444444-4444-4444-8444-444444444444`, test name, and OS capability. Registration persisted once, the heartbeat advanced, the queue logged zero supported work kinds, the pre-seeded `DryRunQueued` job remained unchanged, and `JobLeases` remained empty.
- Web and Worker each had zero child processes and zero PowerShell children. Provider logs parameterized values as `?`; no parameter, credential, connection string, or authentication value appeared.
- A focused test-hosted Worker run passed four fake-handler scenarios proving zero-handler/no-claim, acquisition/fencing, renewal with the same token, fake invocation, explicit lifecycle completion, and safe invariant release. No production executor participated.
- The command backend could not deliver Ctrl+C to non-interactive runtime processes. Their exact executable paths/PIDs were verified and stopped, producing wrapper exit 1 as a harness artifact. Unit/Worker hosted-service tests validate clean cancellation and drain where cancellation delivery is controllable.
- Port 5097 had no listener, no validation Web/Worker process remained, and the exact disposable database was dropped.

## Security inspection

- Production source scan found no `Process.Start`, `System.Diagnostics.Process`, or `System.Management.Automation`.
- Production source contains no `IJobWorkHandler` implementation or registration.
- `SaveChangesAsync` occurs only in `SqlUnitOfWork`; README mentions are documentation only.
- Security tests prove candidate and claimed descriptors contain no parameter/credential fields; lease state contains no secret material; all worker-controlled commands carry fenced credentials; DbContext/provider APIs remain Infrastructure-only; repositories do not save; and lease audits do not read job parameters.
- `git diff --check` passed. No connection string, raw credential, fake executor, generated SQL artifact, or runtime log is committed.

## Corrected, failed, blocked, and NotRun work

- Corrected: EF's composable raw-query shape could not wrap `NEXT VALUE FOR`; fencing was changed to a fixed scalar command on the context connection.
- Corrected: migration metadata tests initially exposed SQL collation and `sql_variant` conversion assumptions; queries were made explicit and then passed.
- Corrected: a four-worker SQL stress run exposed deadlock victim 1205. It is now translated as bounded persistence unavailability, and queue acquisition uses the dedicated persistence backoff; the full SQL suite passed.
- Corrected: initial `System.Diagnostics.Metrics` tag calls were overload-ambiguous; explicit key/value tags compile with 0 warnings.
- Corrected: one adapted legacy test briefly expected the wrong exception boundary; the exact Domain/Application expectations were restored and all 312 Unit tests passed.
- Failed required final items: none.
- Blocked required items: none.
- Blocked harness capabilities: hidden `Start-Process` launch and Ctrl+C delivery for non-interactive runtime processes. Foreground sessions, exact PID verification, endpoint/database evidence, forced cleanup, and hosted-service cancellation tests covered the required outcomes without changing product behavior.
- NotRun: production SQL Server deployment/rollback, production authentication/authorization, external secret retrieval, PowerShell execution, script process isolation, paid telemetry, deployment automation, containers, and Phase 5. No production execution evidence is claimed.

# Phase 5 PowerShell Execution Boundary

Validation date: 2026-07-29. Times are America/Chicago (`-05:00`). Commands ran from `<repo-root>`.

## Starting gate and baseline

- Starting commit: `a18f7ee57376cbe4a48be27085dd9b6576fcd4e1`, the Phase 4 review-fix merge on `main`.
- Phase 4 PRs #3 and #4 were merged into `main`. Their 15 total review threads had zero unresolved threads. No open PR, open issue, dirty file, or existing Phase 5 branch blocked the start.
- Phase 5 branch: `agent/phase-5-powershell-execution-boundary`.
- Baseline tool restore: `2026-07-29T22:42:46.6801751-05:00` to `22:42:47.2200310-05:00`, exit 0, dotnet-ef 10.0.10.
- Baseline restore: `2026-07-29T22:42:47.2348416-05:00` to `22:42:49.1537823-05:00`, exit 0.
- Baseline Release build: `2026-07-29T22:42:49.1548838-05:00` to `22:42:53.6405676-05:00`, exit 0, 0 warnings/errors.
- Baseline full test: `2026-07-29T22:42:53.6412917-05:00` to `22:43:13.7718070-05:00`, exit 0, 441 passed, 0 failed, 0 skipped: Unit 314, Security 42, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 2.
- Baseline format verification: `2026-07-29T22:43:13.7726875-05:00` to `22:43:39.8253891-05:00`, exit 0.
- Baseline pending-model check: `2026-07-29T22:43:39.8261089-05:00` to `22:43:47.9790202-05:00`, exit 0, no pending model changes.

## Runtime and trust validation

- Discovery order validated: configured absolute path, `WINDOWSSCRIPTRUNNER_PWSH_PATH`, PATH inspected through file APIs, then `%ProgramFiles%\PowerShell` stable locations. Duplicate candidates are removed case-insensitively, stable runtimes are preferred to previews, compatible stable versions are ordered highest first, and a successful selection is cached.
- Selected executable: `C:\Program Files\WindowsApps\Microsoft.PowerShell_7.6.4.0_x64__8wekyb3d8bbwe\pwsh.exe`.
- Fixed-probe metadata: version 7.6.4, PSEdition Core, platform Win32NT, architecture X64. PATH inspection produced both WindowsApps candidates; deterministic path ordering selected the package installation path shown above.
- The real-runtime integration test was executed, not skipped. Missing/relative/configured legacy executable, below-minimum version, Desktop edition, malformed JSON, disallowed preview, and non-64-bit metadata tests passed. Preview opt-in passed separately.
- Controlled fixture: `<repo-root>\tests\WindowsScriptRunner.PowerShellTests\Fixtures\ControlledExecutionFixture.ps1`.
- The test copies the fixture beneath a unique allowed root, computes SHA-256, creates the internal trusted artifact, and hashes again immediately before launch. Valid hash, post-trust tampering, outside-root sibling prefix, traversal, UNC, device, alternate-stream, and actual NTFS junction-component tests passed.
- The production assembly has no public trusted-artifact constructor or resolver and exposes no raw script-path, command-line, command-text, or script-text execution method.

## Execution behavior

- Literal argument tests passed for plain text, spaces, double/single quotes, semicolons, ampersands, pipes, backticks, `$()`, `${}`, wildcards, redirection, Unicode, newlines, empty string, and the injection marker. The Base64-decoded fixture value matched exactly and no marker executed.
- Parameter allowlist, case-insensitive duplicate, NUL, oversized value, excessive count, and sensitive-classification rejection tests passed before working-directory creation.
- Concurrent UTF-8 stream tests passed with 512 stdout and 512 stderr markers, exact byte counts, Unicode preservation, exit 0, and nonzero exit 1. Nonzero exits 1 and 37 returned exactly without throwing.
- Timeout returned `TimedOut`, no fabricated exit code, finalized streams, terminated the tracked PID, remained bounded, and removed the execution directory.
- In-flight cancellation used `SpawnChild`, waited for parent and child marker files, cancelled after startup, terminated both tracked PIDs, drained streams, deleted the directory, and threw `OperationCanceledException`.
- The timeout process-tree scenario captured parent and fixed-command child PIDs and verified both exited. Post-test inspection found no tracked fixture PID alive. Existing unrelated PowerShell sessions were not changed.
- Stdout, stderr, and combined overflow scenarios returned `OutputLimitExceeded`, set truncation, kept captured UTF-8 content within configured stream/combined bounds, terminated the tracked root, and removed the working directory.
- Parent values for `WSR_PRIVATE_SENTINEL`, `OPENAI_API_KEY`, and `ConnectionStrings__WindowsScriptRunner` were absent in the fixture. Required `SystemRoot` and `TEMP` remained available. Sentinel values were neither returned nor logged.
- Two working-directory executions reported distinct `<working-root>\<execution-id>` directories, not the script directory or repository, and both directories were deleted after completion. Trust failure, timeout, overflow, and cancellation cleanup tests also passed.
- Captured logs contained execution ID, artifact, runtime version, duration, exit code, termination reason, byte counts, and truncation status. They omitted parameter values, stdout/stderr, fixture path/content, complete command line, environment values, connection strings, and credential identifiers.

## Focused validation

- PowerShell focused suite: 81 passed, 0 failed, 0 skipped against the actual runtime.
- PowerShell/Process/TrustedScript Unit filter: 4 passed, 0 failed, 0 skipped.
- Security focused suite: 48 passed, 0 failed, 0 skipped.
- Worker regression suite: 37 passed, 0 failed, 0 skipped. Production registration contains neither an executable work handler nor a PowerShell service.
- SQL Server regression suite: 43 passed, 0 failed, 0 skipped against the legacy SQL development runtime.
- Source inspection found process APIs and Job Object interop only in `WindowsScriptRunner.PowerShell`; no production `System.Management.Automation`, PowerShell SDK, `powershell.exe`, command shell, `Invoke-Expression`, unsafe `Arguments`, shell execution, caller-controlled `-Command`, or execution-policy bypass.
- Web and Worker have no PowerShell reference or registration. No production `IJobWorkHandler`, persistence migration, table, or model change was added.

## Final build, test, formatting, and model validation

- `dotnet tool restore`: `2026-07-29T23:23:00.0034043-05:00` to `23:23:00.5260266-05:00`, exit 0.
- `dotnet restore`: `2026-07-29T23:23:00.5273690-05:00` to `23:23:02.3627572-05:00`, exit 0.
- `dotnet build --configuration Release`: `2026-07-29T23:23:02.3638824-05:00` to `23:23:06.5964292-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release`: `2026-07-29T23:23:06.5972920-05:00` to `23:23:38.1525373-05:00`, exit 0, 530 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 81.
- `dotnet format`: `2026-07-29T23:23:38.1533349-05:00` to `23:24:05.4504895-05:00`, exit 0.
- `dotnet format --verify-no-changes`: `2026-07-29T23:24:05.4512453-05:00` to `23:24:32.3863914-05:00`, exit 0.
- `dotnet build --configuration Release --no-restore`: `2026-07-29T23:24:32.3871193-05:00` to `23:24:35.7217455-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-29T23:24:35.7224085-05:00` to `23:25:04.7804403-05:00`, exit 0, the same 530 tests passed.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes ...`: `2026-07-29T23:25:04.7811357-05:00` to `23:25:12.3927279-05:00`, exit 0, no pending model changes.

## Corrected, failed, blocked, NotRun, and limitations

- Corrected: the first validation wrapper captured its own pipeline output and returned a harness exit 1; every exact baseline command was rerun with visible timestamps and passed.
- Corrected: the first focused build exposed source-generated Job Object interop safe-handle return requirements. The raw handle is now wrapped immediately in `SafeJobHandle`; the focused build then passed with zero warnings.
- Corrected: the initial real-process run had a timeout shorter than the fixture PID flush and an empty-string negative log assertion. The test timing/assertion was corrected without changing boundary behavior; all focused PowerShell tests passed.
- Corrected: the environment did not grant symbolic-link creation privilege. A privilege-independent NTFS junction fixture was added through test-only native setup, and the actual reparse-component rejection passed. An initial recursive cleanup attempt traversed the junction; cleanup now deletes the junction itself first and left no test directory.
- Corrected: the prescribed Unit filter initially matched no existing test name. Four public PowerShell contract tests were added to the Unit project, and the exact filter passed.
- Failed required final items: none.
- Blocked required items: none.
- NotRun: production queue-to-PowerShell dispatch, production trusted-artifact resolution, arbitrary script selection/upload, script manifests/packages, credential retrieval/injection, remoting, report parsing/persistence, production SQL deployment, authentication/authorization, and Phase 6 behavior. These are outside Phase 5.
- Remaining limitations: Job Objects govern lifetime rather than filesystem, registry, network, language, token, or privilege access. Process startup precedes Job Object assignment, and the SHA-256 file handle closes before process startup, leaving small documented races. Command-line values are OS-visible, so secrets are prohibited. The boundary is validated only against the controlled fixture and is not an operating-system sandbox.

## PR #5 review corrections

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- Clarified that PATH inspection produced both WindowsApps runtime candidates and deterministic path ordering selected the package installation path.
- Synchronized bounded-capture disposal with in-flight storage. If process-tree termination fails, redirected readers are closed and both pump tasks are observed without concealing the termination exception.
- Wrapped working-root attribute inspection failures in `PowerShellExecutionException`.
- Rejected leading-hyphen values after real-runtime verification showed that `-Verbose` is interpreted as a common parameter in `-File` mode.
- Published the immutable cached runtime through `Volatile.Read` and `Volatile.Write`; concurrent callers share one probed instance.
- Rejected equal or nested trusted-script and working roots in either direction.
- Tightened the injection-marker assertion and made PID marker reads wait for non-empty content.
- Added focused regressions for capture disposal, termination failure, concurrent runtime caching, nested roots, and leading-hyphen values.
- Focused PowerShell tests: 87 passed, 0 failed, 0 skipped against the actual runtime.
- Filtered PowerShell Unit tests: 4 passed, 0 failed, 0 skipped.
- Security tests: 48 passed, 0 failed, 0 skipped.
- `dotnet tool restore`: `2026-07-30T08:42:05.8636964-05:00` to `08:42:06.4945626-05:00`, exit 0.
- `dotnet restore`: `2026-07-30T08:42:06.4959968-05:00` to `08:42:09.3779583-05:00`, exit 0.
- `dotnet build --configuration Release`: `2026-07-30T08:42:09.3790950-05:00` to `08:42:14.8293917-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release`: `2026-07-30T08:42:14.8302978-05:00` to `08:42:49.6932093-05:00`, exit 0, 536 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 87.
- `dotnet format`: `2026-07-30T08:42:49.6941322-05:00` to `08:43:19.2486690-05:00`, exit 0.
- `dotnet format --verify-no-changes`: `2026-07-30T08:43:19.2494101-05:00` to `08:43:48.0107491-05:00`, exit 0.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T08:43:48.0115846-05:00` to `08:43:51.8276819-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T08:43:51.8284079-05:00` to `08:44:24.2637894-05:00`, exit 0, the same 536 tests passed.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes ...`: `2026-07-30T08:44:24.2647168-05:00` to `08:44:33.4747390-05:00`, exit 0, no pending model changes.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## PR #5 lifecycle and reservation corrections

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- Kept timeout, cancellation, and output-limit enforcement active after the root process exits until both redirected output pumps reach end-of-stream. A real `SpawnChild` regression verifies that a descendant holding inherited pipe handles is terminated at timeout instead of delaying completion.
- Rechecked output-limit state after the pumps finish. Five consecutive short-lived real-process executions exceeding a one-byte stdout limit returned `OutputLimitExceeded`, a null exit code, and truncated output.
- Added an atomic per-execution reservation file created with exclusive create semantics. The reservation persists until cleanup, prevents duplicate execution IDs from sharing a directory, and is removed with the directory.
- Focused regressions: 3 passed, 0 failed, 0 skipped.
- PowerShell focused suite: 90 passed, 0 failed, 0 skipped against the actual runtime.
- `dotnet tool restore`: `2026-07-30T09:13:14.6976596-05:00` to `09:13:15.2499436-05:00`, exit 0, dotnet-ef 10.0.10.
- `dotnet restore`: `2026-07-30T09:13:20.3469001-05:00` to `09:13:22.3450569-05:00`, exit 0.
- `dotnet build --configuration Release`: `2026-07-30T09:13:28.5945295-05:00` to `09:13:32.8254757-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release`: `2026-07-30T09:13:40.3423507-05:00` to `09:14:17.2697070-05:00`, exit 0, 539 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 90.
- `dotnet format`: `2026-07-30T09:14:27.2131920-05:00` to `09:14:54.0223289-05:00`, exit 0.
- `dotnet format --verify-no-changes`: `2026-07-30T09:14:59.0957773-05:00` to `09:15:25.6423054-05:00`, exit 0.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T09:15:31.4630746-05:00` to `09:15:34.7977644-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T09:15:39.7673781-05:00` to `09:16:13.9489827-05:00`, exit 0, the same 539 tests passed.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes ... --no-build`: `2026-07-30T09:16:21.4074661-05:00` to `09:16:26.3402788-05:00`, exit 0, no pending model changes.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## PR #5 fallback, probe, and directory-claim corrections

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- The full-tree fallback now invokes `Process.Kill(entireProcessTree: true)` after root exit. A real `SpawnChild` test disables Job Object containment, lets the root exit, and verifies timeout still terminates the descendant and completes within six seconds.
- Execution and runtime probing share one lifecycle gate that keeps timeout, output-limit, and cancellation signals active until root exit and both redirected pumps complete.
- Execution directories use native exclusive-create semantics. An open, delete-protected internal claim prevents replacement until cleanup; existing directories, competing claims, and reparse points are rejected.
- Added five focused regressions for fallback descendant termination, pipe-aware lifecycle completion, directory replacement prevention, an existing competing directory, and a competing reparse point.
- Corrected during focused validation: a directory handle alone did not prevent `Directory.Delete` on this Windows runtime. The claim now includes a held delete-protected file inside the directory; the focused replacement test and full suite then passed.
- PowerShell focused suite: 95 passed, 0 failed, 0 skipped against the actual runtime.
- Security focused suite: 48 passed, 0 failed, 0 skipped. Native interop remains confined to `ExecutionWorkingDirectory.cs` and `ProcessTreeController.cs`.
- `dotnet tool restore`: `2026-07-30T10:55:21.4557819-05:00` to `10:55:21.9950988-05:00`, exit 0, dotnet-ef 10.0.10.
- `dotnet restore`: `2026-07-30T10:55:28.2450613-05:00` to `10:55:30.7950149-05:00`, exit 0.
- `dotnet build --configuration Release`: `2026-07-30T10:55:35.3804217-05:00` to `10:55:40.8270463-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release`: `2026-07-30T10:55:45.4215043-05:00` to `10:56:23.8762157-05:00`, exit 0, 544 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 95.
- `dotnet format`: `2026-07-30T10:56:30.1577068-05:00` to `10:56:57.3094122-05:00`, exit 0.
- `dotnet format --verify-no-changes`: `2026-07-30T10:57:01.7347922-05:00` to `10:57:28.6309122-05:00`, exit 0.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T10:57:39.6832211-05:00` to `10:57:43.1164020-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T10:57:48.2977774-05:00` to `10:58:23.3479140-05:00`, exit 0, the same 544 tests passed.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes ... --no-build`: `2026-07-30T10:58:29.0385313-05:00` to `10:58:33.9105859-05:00`, exit 0, no pending model changes.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## PR #5 probe, logging, long-path, and lifecycle corrections

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- Automatic discovery skips only incompatible runtime-validation results; a probe process-tree termination failure now aborts discovery and is propagated.
- Runtime-selection and candidate-rejection logs omit executable paths while retaining validated PowerShell version metadata.
- Working-directory claim disposal is best-effort and cannot prevent the existing cleanup retries. Native directory creation and claim opening use extended-length paths.
- The shared process lifecycle observes the root-exit task on every race path and propagates its fault when root exit wins.
- Focused regressions: 4 passed, 0 failed, 0 skipped.
- PowerShell focused suite: 99 passed, 0 failed, 0 skipped against the actual runtime.
- Security focused suite: 48 passed, 0 failed, 0 skipped.
- `dotnet tool restore`: `2026-07-30T12:44:03.7595842-05:00` to `12:44:04.3005272-05:00`, exit 0, dotnet-ef 10.0.10.
- `dotnet restore`: `2026-07-30T12:44:04.3149604-05:00` to `12:44:07.0372272-05:00`, exit 0.
- `dotnet build --configuration Release`: `2026-07-30T12:44:07.0385145-05:00` to `12:44:16.6527702-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release`: `2026-07-30T12:44:22.1570100-05:00` to `12:45:01.0026232-05:00`, exit 0, 548 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 99.
- `dotnet format`: `2026-07-30T12:45:09.2550200-05:00` to `12:45:36.4228063-05:00`, exit 0.
- `dotnet format --verify-no-changes`: `2026-07-30T12:45:36.4360604-05:00` to `12:46:03.7845414-05:00`, exit 0.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T12:46:12.7211928-05:00` to `12:46:16.1054957-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T12:46:16.1223301-05:00` to `12:46:51.6731019-05:00`, exit 0, the same 548 tests passed.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes ... --no-build`: `2026-07-30T12:46:57.2981838-05:00` to `12:47:02.3138508-05:00`, exit 0, no pending model changes.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## PR #5 output-truncation correction

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- When either captured stream disables global output storage, every stream with subsequently discarded bytes is now marked truncated.
- Focused discarded-stream regression: 1 passed, 0 failed, 0 skipped.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T13:00:22.0050222-05:00` to `13:00:29.5955870-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T13:00:29.6125477-05:00` to `13:01:05.2572006-05:00`, exit 0, 549 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 100.
- `dotnet format --verify-no-changes --no-restore`: `2026-07-30T13:01:20.9470457-05:00` to `13:01:46.0395025-05:00`, exit 0.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## PR #5 fallback normal-exit correction

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- Normal completion now invokes fallback tree termination when Job Object containment is unavailable. A detached fixed-command child that closes the root's redirected pipes is terminated while the root's exact exit code and `Exited` outcome are preserved.
- Focused regressions: 2 passed, 0 failed, 0 skipped. They cover detached-descendant cleanup after normal root exit and normal fallback completion with no descendants.
- Corrected during focused validation: redirecting the child's assigned streams, then explicitly closing its assigned handles, did not close every inherited pipe handle and the intended normal-exit regression timed out. The final fixture uses a fixed `Start-Process` child without inherited redirected pipes; both focused regressions then passed.
- `dotnet format`: `2026-07-30T14:02:04.6599416-05:00` to `14:02:32.4983750-05:00`, exit 0.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T14:02:32.5161081-05:00` to `14:02:43.0529196-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T14:02:43.0542573-05:00` to `14:03:23.2494458-05:00`, exit 0, 551 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 102.
- `dotnet format --verify-no-changes --no-restore`: `2026-07-30T14:04:05.0742490-05:00` to `14:04:32.7660788-05:00`, exit 0.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## PR #5 fallback probe correction

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- Successful runtime probing now invokes fallback tree termination before parsing or accepting the candidate when Job Object containment is unavailable.
- Focused successful-probe fallback regression: 1 passed, 0 failed, 0 skipped.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T14:17:40.7831246-05:00` to `14:17:49.2911384-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T14:17:49.3045448-05:00` to `14:18:29.1442555-05:00`, exit 0, 552 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 103.
- `dotnet format --verify-no-changes --no-restore`: `2026-07-30T14:18:57.2315636-05:00` to `14:19:24.9578560-05:00`, exit 0.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## PR #5 authoritative override correction

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- A present `WINDOWSSCRIPTRUNNER_PWSH_PATH` override now returns before lower-priority PATH or `%ProgramFiles%\PowerShell` candidate construction, so unavailable standard-install directories cannot block the authoritative probe.
- Focused authoritative-override short-circuit regression: 1 passed, 0 failed, 0 skipped.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T14:29:17.1231055-05:00` to `14:29:25.3805442-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T14:29:25.3983295-05:00` to `14:30:06.0307342-05:00`, exit 0, 553 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 104.
- `dotnet format --verify-no-changes --no-restore`: `2026-07-30T14:30:25.4108148-05:00` to `14:30:54.3266631-05:00`, exit 0.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## PR #5 standard-location isolation correction

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- Automatic discovery now treats `IOException` and `UnauthorizedAccessException` while enumerating `%ProgramFiles%\PowerShell` as that lower-priority source being unavailable, allowing already constructed PATH candidates to proceed.
- Focused standard-location failure-isolation regression: 1 passed, 0 failed, 0 skipped.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T15:04:41.3352382-05:00` to `15:04:51.4022473-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T15:04:51.4194014-05:00` to `15:05:30.2625816-05:00`, exit 0, 554 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 105.
- `dotnet format --verify-no-changes --no-restore`: `2026-07-30T15:05:55.1703692-05:00` to `15:06:21.7275571-05:00`, exit 0.
- No migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior was added.

## Post-merge UTF-8 truncation correction

Validation date: 2026-07-30. Times are America/Chicago (`-05:00`).

- Bounded stdout and stderr snapshots decode only their longest complete UTF-8 prefix. Incomplete or invalid trailing bytes are removed and reflected in the stream's truncation flag while raw byte counts remain unchanged.
- Focused UTF-8 regressions: 3 passed, 0 failed, 0 skipped. They cover a multibyte character split at stdout and stderr limits and preservation of the last complete multibyte character.
- `dotnet build --configuration Release --no-restore`: `2026-07-30T15:19:36.2410606-05:00` to `15:19:41.8750083-05:00`, exit 0, 0 warnings/errors.
- `dotnet test --configuration Release --no-build`: `2026-07-30T15:19:41.8903724-05:00` to `15:20:22.6570094-05:00`, exit 0, 557 passed, 0 failed, 0 skipped: Unit 318, Security 48, SQL Server 43, Worker 37, Integration 3, PowerShell boundary 108.
- `dotnet format --verify-no-changes --no-restore`: `2026-07-30T15:20:47.2067059-05:00` to `15:21:15.3164133-05:00`, exit 0.
- This final pre-Phase 6 correction added no migration, production queue wiring, handler, arbitrary script surface, credential path, or Phase 6 behavior.

## Phase 6 first automation package

Validation date: 2026-07-30, America/Chicago.

- Added exactly one reviewed production artifact: `windows.local-host-inventory` version `1.0.0`, ReadOnly, local-only, parameterless, and DryRun-only.
- The source, Worker build-output, and temporary Worker publish-output artifact SHA-256 is `b85b29bbfc04dfb9c85f3fcc391e58c1ea0ef8aeeddcb5b796d8968b3729c368`.
- The catalog compile-pins stable definition/version IDs, identity, relative path, hash, empty parameter allowlist, supported phase/format, minimum PowerShell version, and timeout. Startup validation and the immediate pre-launch Phase 5 validation both fail closed.
- Production queue routing is constrained to the exact `(DryRun, ScriptVersionId)` route. SQL tests prove unsupported versions are excluded before acquisition.
- Handler tests cover success, nonzero exit, timeout, output overflow, trust failure, runtime/startup failure, caller cancellation, lease loss, and terminal persistence conflict. Successful and controlled-failure paths resolve the fenced lease; stale or uncertain ownership cannot mutate terminal state.
- The real-package PowerShell integration test validates one bounded JSON object with the exact reviewed schema. The SQL Server end-to-end test covers queue discovery, fenced acquisition, production handler resolution, actual PowerShell execution, `Completed` state, and terminal lease removal.
- Logs and audit assertions confirm that raw stdout, stderr, serialized values, and machine inventory are not persisted. Phase 6 creates no report or execution-output row.
- `dotnet tool restore`: exit 0; dotnet-ef `10.0.10` restored.
- `dotnet restore`: exit 0; all projects up to date.
- `dotnet build --configuration Release`: exit 0; 0 warnings and 0 errors.
- `dotnet test --configuration Release`: exit 0; 590 passed, 0 failed, 0 skipped: Unit 332, PowerShell 109, Security 54, Worker 48, SQL Server 44, Integration 3.
- `dotnet format`: exit 0.
- `dotnet format --verify-no-changes`: exit 0.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes --project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --startup-project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --configuration Release --no-build`: exit 0; no pending model changes.
- No EF Core model or schema change was required, so Phase 6 adds no migration.

## Phase 6 pull-request review remediation

Validation date: 2026-07-30, America/Chicago.

- Startup validation now rejects a configured PowerShell maximum timeout below the reviewed package's pinned 60-second timeout.
- Concurrent package registration now retries in a fresh service scope after an insert conflict, reloads the committed package, and accepts only an exact match.
- Reviewed artifact paths reject every rooted form before trusted-root combination.
- Documentation now distinguishes the final pre-Phase 6 validation from the Phase 6 production-routing behavior.
- `dotnet build --configuration Release --no-restore`: exit 0; 0 warnings and 0 errors.
- `dotnet test --configuration Release --no-build`: exit 0; 592 passed, 0 failed, 0 skipped: Unit 333, PowerShell 110, Security 54, Worker 48, SQL Server 44, Integration 3.
- `dotnet format --verify-no-changes --no-restore`: exit 0.

## Phase 7 typed durable inventory reporting

Validation date: 2026-07-30, America/Chicago.

- Source-control preflight fetched all remotes. Phase 6 commit `c21f758fd68eee7298cdb49081c8feebc474984f` was not an ancestor of `origin/main`, so `codex/phase-7-durable-reporting` was created from `origin/codex/phase-6-first-automation-package`. Phase 7 therefore depends on that unmerged branch.
- Reporting now strictly validates only `windows.local-host-inventory` `1.0.0` schema `1.0`: successful exited code zero, untruncated streams, whitespace-only stderr, consistent execution window, at most 8 KiB/8,192 characters of strict UTF-8, exact duplicate-free JSON, bounded safe typed values, supported architecture, invariant versions with PowerShell `>= 7.4.0`, and an offset-bearing collection timestamp within five seconds of process start/completion.
- Application owns one package-specific atomic completion command. It revalidates the exact pinned Phase 6 IDs/path/hash/runtime/timeout/phase/format, current DryRun lease ID/worker/fencing/work kind/expiration, job state, and execution ID using SQL coordination time.
- Deterministic report identity and canonical SHA-256 make exact post-commit retries idempotent. Wrong job/version/worker/lease/fencing/execution/schema/content/digest fails closed and never overwrites.
- `20260730221709_AddDurableLocalHostInventoryReports` creates only `wsr.JobReports` and `wsr.LocalHostInventoryReports`. SQL checks, restrictive provenance foreign keys, one-to-one typed detail, and unique job/package/schema, lease, and PowerShell execution indexes independently protect the model. No seed or raw-output/JSON column exists.
- SQL Server tests migrated a clean database, upgraded the exact Phase 6 migration, reapplied latest migrations, rolled Phase 7 back to Phase 6 and reapplied it, rolled to zero and restored an idempotent script, enforced constraints/uniqueness, exercised concurrent duplicates and transaction rollback, and failed closed on a missing typed detail row.
- The real SQL Server plus real PowerShell end-to-end test covers reviewed registration, job queueing, route discovery, fenced lease acquisition, actual package execution, strict parsing, typed persistence, completed job state, lease removal, safe typed retrieval, and absence of inventory values from logs/audit.
- Raw stdout, stderr, arbitrary JSON, rejected values, and inventory values are not persisted or logged. Audit metadata is limited to report identity/type/schema/format, script version, worker, and created status.
- Web has no Reporting reference, endpoint, Razor Page, download, or anonymous report surface. Phase 8 is identity, authentication, authorization, and approval workflow.

Required commands:

- `dotnet tool restore`: exit 0; dotnet-ef `10.0.10` restored.
- `dotnet restore`: exit 0; all projects up to date.
- `dotnet build --configuration Release`: exit 0; 0 warnings and 0 errors.
- `dotnet test --configuration Release`: exit 0; 649 passed, 0 failed, 0 skipped: Unit 379, PowerShell 109, Security 57, Worker 51, SQL Server 50, Integration 3.
- `dotnet format`: exit 0.
- `dotnet format --verify-no-changes`: exit 0.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes --project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --startup-project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --configuration Release --no-build`: exit 0; no pending model changes.
- Post-format `dotnet build --configuration Release --no-restore` and `dotnet test --configuration Release --no-build`: exit 0; 0 warnings/errors and the same 649 tests passed.

Known limitations and residual risks:

- Only the reviewed Local Host Inventory package/schema is supported; there is no generic reporting, upload, CSV, HTML, text, arbitrary JSON, or report mutation path.
- PowerShell execution remains at least once. Phase 7 guarantees at most one accepted durable report, not exactly-once process execution.
- Web report presentation is intentionally unavailable until authentication and authorization are implemented.
- SQL/database deployment, production backup rehearsal, IIS/Windows Service installation, and production migration rollout were not performed.
- Phase 5 process-containment, filesystem TOCTOU, and lack-of-OS-sandbox limitations remain unchanged.

No deployment, push, or pull request was performed.

## Phase 7 documentation consolidation

Validation date: 2026-07-30, America/Chicago.

- Audited all 39 first-party Markdown files; the vendored jquery-validation license was intentionally left unchanged.
- Replaced the root README with a current implementation, validation, operational-default, limitation, and documentation overview.
- Added a documentation index and a Web project README.
- Reconciled both roadmaps: Phases 1–5 are merged, Phase 6 is pushed for review, Phase 7 is pushed on its dependent branch, Phase 8 is the authenticated portal and approval boundary, and Phase 9 owns production deployment.
- Updated every project README plus the deployment placeholders for the actual Worker, PowerShell, SQL, IIS, and Windows Service state.
- Reconciled architecture, Application contracts, Domain/report model, lifecycle, queue, leases, PowerShell, persistence, schema, migrations, security, and affected ADR follow-up status with the Phase 7 implementation.
- Local Markdown-link validation passed with no broken relative links.
- Targeted stale-claim validation found no remaining statement that queueing, PowerShell execution, or Phase 7 report persistence is unimplemented.
- `git diff --check`: exit 0.
- `dotnet build --configuration Release --no-restore`: exit 0; 0 warnings and 0 errors.
- `dotnet format --verify-no-changes --no-restore`: exit 0.
- The test suite was not rerun because this consolidation changes documentation only. The validated Phase 7 baseline immediately above remains 649 passed, 0 failed, and 0 skipped.

No deployment, commit, push, or pull request was performed as part of the documentation consolidation.

## Phase 7 pull-request review remediation

Validation date: 2026-07-30, America/Chicago.

- Corrected deterministic report IDs to use the UUID version 8 marker at the byte required by .NET `Guid` ordering and added a regression assertion.
- Exact replay is now recognized before mutable script-definition enablement is checked, so a retry after an uncertain successful commit remains idempotent even if the definition is subsequently disabled.
- Persistence now recomputes the canonical report digest from rehydrated typed content and provenance. A valid-looking but altered digest or typed inventory value fails closed.
- Updated Domain documentation to distinguish exact idempotent replay from conflicting duplicate completion.
- `dotnet build --configuration Release --no-restore`: exit 0; 0 warnings and 0 errors.
- `dotnet test --configuration Release --no-build`: exit 0; 652 passed, 0 failed, 0 skipped: Unit 380, PowerShell 109, Security 57, Worker 51, SQL Server 52, Integration 3.
- `dotnet format --verify-no-changes --no-restore`: exit 0.

## Phase 6-to-Phase 7 reviewed-baseline integration

Validation date: 2026-07-30, America/Chicago.

- Phase 6 PR #8 passed review with every conversation resolved and merged into `main` as `98688d615992d5bfcaafac689271761a7460cabb`.
- Phase 7 integrated that reviewed `main` baseline while preserving its typed report parser and the corrected scoped package registrar.
- Current-status documentation records the dependency-safe merge order: Phase 6 through PR #8, followed by Phase 7 through PR #7.
- `dotnet build --configuration Release --no-restore`: exit 0; 0 warnings and 0 errors.
- `dotnet test --configuration Release --no-build`: exit 0; 654 passed, 0 failed, 0 skipped: Unit 381, PowerShell 110, Security 57, Worker 51, SQL Server 52, Integration 3.
- `dotnet format --verify-no-changes --no-restore`: exit 0.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes --project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --startup-project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --configuration Release --no-build`: exit 0; no pending model changes.

## Phase 8 protected portal, Windows identity, and approval evidence

Initial validation date: 2026-07-31. Times are America/Chicago (`-05:00`). The initial local validation preceded the review-branch commit and pull request; deployment and production rollout remain out of scope.

- Web now registers Application and Infrastructure, Windows Negotiate, SID group policy authorization, and resource authorization without adding a Worker, Automation, PowerShell, Reporting, remoting, credential, secret-retrieval, arbitrary-upload, or arbitrary-execution reference/path.
- Stable `sid:<canonical-sid>` mapping fails closed for malformed, ambiguous, missing, or built-in-group user SIDs. Valid token groups are canonicalized as SIDs; configuration rejects duplicate/broad/service groups. Test-only synthetic authentication is isolated to the security-test project.
- Protected Razor Pages cover safe sign-out/access-denied behavior, an Administrator-only Administration page, job detail, bounded typed Local Host Inventory list/lookup/detail, and antiforgery-protected approval/rejection review. The report view model intentionally omits raw stdout/stderr, arbitrary JSON, provenance/lease/fencing/execution/digest fields, working files, and secure references.
- Application calculates the `windows-script-runner-approval-v2` SHA-256 fingerprint from current trusted job/script/policy/target/parameter data and immutable accepted DryRun evidence. The evidence binds the DryRun work kind, source, worker/lease/fencing provenance when leased, and execution-window timestamps; Execute attempts cannot substitute for it. Decision handlers obtain the authenticated actor from `ICurrentUser`, recompute evidence, compare it in constant time, then preserve Domain separation-of-duties and the existing audit/unit-of-work boundary.
- Focused Web test-host coverage passed 8/8. It covers anonymous challenge, rendered access-denied behavior, policy/resource matrix, list/lookup/detail filtering, safe rendered report surface, antiforgery, forged form fields, authenticated actor, POST-Redirect-GET, replay safety, and self-approval conflict. Focused identity/resource/Web coverage passed 47/47, including the real current Windows token group fallback.
- A full-suite run initially exposed three stale Unit assertions that expected the pre-Phase-8 `DomainValidationException` from an Application approval handler. The implementation intentionally wraps Domain decision failures as `ApplicationConflictException` for the Web boundary. The test-only correction now asserts the Application conflict and its Domain validation inner exception while retaining the no-update/no-audit/no-commit checks. Focused regression: 3/3 passed.
- Follow-up PR review remediation makes the unprivileged report list query only the authenticated requester's reports before applying its 100-result bound; report-reader, approver, and administrator mappings retain the bounded all-report view. The accepted-DryRun-evidence constraint now fails closed for SQL `UNKNOWN`, partial, and empty-identifier states. The upgrade migration cancels every legacy Execute state after DryRun completion but before an execution attempt (`DryRunCompleted`, `AwaitingApproval`, `Approved`, `ExecutionQueued`, and `Claimed`), removes a legacy claimed lease, and writes system audit events instead of fabricating evidence. Domain requires the same trusted evidence and canonical requester before queueing, leasing, or starting Execute work. Web-only actor/fingerprint handlers register only in the Web composition root, leaving the Worker container independent of `ICurrentUser`. Draft creation now takes `RequestedBy` exclusively from trusted `ICurrentUser`, and Domain refuses a non-canonical requester before Execute approval or rejection; a two-requester portal test proves report-list isolation and the authenticated navigation remains discoverable. Completed legacy records with a non-SID requester remain group-reader-only because Phase 8 refuses unsafe name-to-SID ownership inference; controlled offline reconciliation is deferred. Empty portal identifiers return 404 before strong-ID construction, malformed report lookup identifiers return 400 before any list query, and the report-list index matches the `(ReportType ASC, CreatedUtc DESC, Id ASC)` query ordering. The approval view renders the bounded pinned script identity/version/SHA-256, captured risk, requested phase, and accepted DryRun window before it presents decision buttons, without rendering paths, raw output, secrets, or worker/lease/fencing provenance. SQL, Application, Worker, and Web tests cover the scoped query, upgrade, execution guard, identity boundary, review context, composition boundary, empty/malformed ID handling, index direction, and 403/404 portal paths. The database-migration and approval-fingerprint documents now describe the required evidence migration and v2 canonical evidence precisely.

Required commands, final run:

- `dotnet tool restore`: exit 0; dotnet-ef `10.0.10` restored.
- `dotnet restore`: exit 0; all projects up to date.
- `dotnet build --configuration Release`: exit 0; 0 warnings and 0 errors.
- `dotnet test --configuration Release`: exit 0; 739 passed, 0 failed, 0 skipped: Unit 408, Security 110, SQL Server 56, Worker 52, PowerShell boundary 110, Integration 3.
- `dotnet format`: exit 0; formatting applied before the final verification.
- `dotnet format --verify-no-changes`: exit 0.
- `dotnet tool run dotnet-ef migrations has-pending-model-changes --project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --startup-project .\src\WindowsScriptRunner.Infrastructure\WindowsScriptRunner.Infrastructure.csproj --configuration Release --no-build`: exit 0; no pending model changes.
- Local Markdown-link validation and `git diff --check`: exit 0.

The review remediation adds EF migration `20260731165153_AddTrustedDryRunApprovalEvidence`, which persists accepted DryRun evidence and creates the bounded report-list index. Residual risks intentionally deferred include audited offline reconciliation of pre-Phase-8 non-SID requester ownership, IIS/HTTPS configuration, Windows service installation, SPN/Kerberos/browser-zone/delegation validation, service identities, production SQL rollout and rollback, backup/restore rehearsal, secret integration, observability, operational runbooks, and production hosting verification. Existing Phase 5 process-containment, filesystem TOCTOU, lack-of-OS-sandbox, and at-least-once execution limitations remain unchanged.
