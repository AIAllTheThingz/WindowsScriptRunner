# Inventory endpoint

## Status

Built for step 4 of the [roadmap](../../docs/roadmap.md). On 2026-12-24 it passed in a test domain on six
Windows Server 2022 servers, with Kerberos, a managed service account and Just Enough Administration (JEA). See
the [validation report](../../docs/validation-report.md#server-collection-in-a-test-domain). A signed module passed there on the same day, with a
self-signed test certificate. Its [pilot](../../docs/validation-report.md#pilot-with-10-listed-servers-in-a-test-domain) passed
there on 2026-12-26: 8 servers were collected, and 2 more list entries failed as planned. Other Windows versions and
a server that waits for a restart are **NotRun**. In production, start with about 10 servers before wider use.

The same scripts register a second endpoint, which [watches the dummy service](#watch-the-dummy-service). It is
**NotRun** on a real server.

## What it installs

`Register-WsrInventoryEndpoint.ps1` copies the module `WindowsScriptRunner.Inventory` to
`%ProgramFiles%\WindowsPowerShell\Modules` and registers one endpoint with the same name:

- only the collector account may connect;
- the session has no language and no providers, and offers one function without parameters,
  `Get-WsrServerInventory`;
- the function runs as a temporary account in the local Users group, not Administrators; and
- domain controllers are refused.

The function returns one JSON document of at most 8 KiB with the server name, Windows name and edition, build
and update revision, last update date, last start time and whether a restart is pending.

## Before you start

1. Create a group managed service account for the Worker. Only the Worker hosts may retrieve its password.
   Mark it as sensitive so that it cannot be delegated, and add it to no administrators group. A new domain
   first needs a KDS root key, which `Install-ServerPrerequisites.ps1 -Role DomainController` creates; accounts
   can be created about 10 hours later. Restart a Worker host after you allow it to retrieve the password.
2. Install the Worker service under that account. See [Windows Service](../windows-service/README.md).
3. Sign `WindowsScriptRunner.Inventory.psd1` and `.psm1` with your organization's code-signing certificate, and
   note its thumbprint. `-AllowUnsignedModule` exists for a test lab only.
4. Allow inbound WinRM (TCP 5985) from the Worker hosts only. Kerberos encrypts the traffic.
5. As an extra layer, block outgoing NTLM and file sharing (TCP 445) from the Worker hosts where they do not need it.

## Register and unregister

Copy the `deployment` folder to a folder on the server that only administrators can change, because the scripts
run from it as an administrator. Then run, in an elevated 64-bit Windows PowerShell 5.1:

```powershell
.\jea\Register-WsrInventoryEndpoint.ps1 -CollectorAccount 'CONTOSO\wsr-worker$' -ExpectedDomain contoso.com -SignerThumbprint <thumbprint>
```

Both scripts support `-WhatIf`, ask before they change anything, and can be run again safely. A change
restarts the Windows Remote Management service, which ends open remote sessions on that server.

Unregistering also requires the `MachineGuid` that you recorded for that server, and stops on any other server:

```powershell
.\jea\Unregister-WsrInventoryEndpoint.ps1 -ExpectedMachineGuid <guid>
```

## Turn on collection

Install the package on the Worker host with `Install-ReviewedAutomationArtifact.ps1 -Package RemoteServerInventory`,
then set these values in the Worker's protected configuration:

| Setting | Value |
| --- | --- |
| `Automation:RemoteServerInventory:Enabled` | `true` |
| `Automation:RemoteServerInventory:RegisterOnStartup` | `true` for the first start |
| `Automation:RemoteServerInventory:AllowedDomainSuffixes` | The DNS domains the Worker may connect to, for example `contoso.com` |
| `PowerShellExecution:AllowedScriptRoot` | `<InstallRoot>\automation`, where the installer placed the package |
| `PowerShellExecution:WorkingRoot` | A separate local folder that the Worker's account may write to |
| `Worker:QueueProcessingEnabled` | `true`, which is the default |
| `Worker:MaxConcurrentJobs` | How many servers to collect at once; the default is 1 |

The Worker does not start if collection is enabled without a domain. Every Worker that enables the package may
collect from every listed server, so all of them need the same access.

## Fill the server list

An administrator opens **Administration**, then the server list, and adds servers one at a time or imports a
CSV file. Export the file from Excel as "CSV UTF-8". The first row must be the column names:

```text
Name,Environment,Owner,Enabled
web01.contoso.com,Production,Web team,TRUE
sql01.contoso.com,Test,Database team,FALSE
```

- `Name` is the full DNS name. Short names, IP addresses and ports are refused, and a server may appear once.
- `Environment` has at most 50 characters and `Owner` at most 200.
- `Enabled` is `TRUE` or `FALSE`. Only enabled servers are collected.
- One file holds at most 2,000 servers and 1 MB. A value cannot contain a line break.

New servers are added and listed ones are updated. Servers missing from the file stay as they are; disable a
server to stop collecting from it. If any row has a problem, nothing is saved and the page lists the rows to correct.

## Collect and read the results

An operator or administrator opens **Collections**, starts a request, and chooses all enabled servers or one
environment. The run page shows each server. Report readers, approvers and administrators see every run;
others see only their own.

| Result | Meaning | What to check |
| --- | --- | --- |
| Collected | The inventory was saved | |
| Not reachable | No connection to TCP 5985 within 10 seconds | Name, DNS, firewall, and whether the server is on |
| Access denied or endpoint not registered | The server refused the Worker. Windows gives the same answer when the endpoint is missing, unless the account is an administrator | Whether `Register-WsrInventoryEndpoint.ps1` ran on that server and with which `CollectorAccount`; then the service account, its group and clock difference |
| Inventory endpoint not registered | The endpoint is missing. Seen only when the Worker's account may use WinRM on that server in other ways, which it should not | Run `Register-WsrInventoryEndpoint.ps1` on that server, and check the account's rights there |
| Invalid answer | The answer was refused; nothing from it is stored | Module version on the server; treat an unexpected answer as suspicious |
| Blocked | The server is outside `AllowedDomainSuffixes`, or was disabled after the request | Worker configuration and the server list |
| TimedOut | No result within 60 seconds, or the Worker stopped during the job | Server load and the Worker log |

A server whose last collection is still open is skipped. If no Worker takes a job within 24 hours, the next
request cancels and replaces it. Collected values are Windows name and edition, build and revision, last update
date, last start and pending restart.

## Collect every night and delete old results

Both are off by default, and deletion has not run with real servers yet. In production, turn them on only after
collection works on the first servers there. Set these values in the protected configuration of every Worker that has
the package enabled, use the same values on each, and restart the Worker service:

| Setting | Value |
| --- | --- |
| `Automation:RemoteServerInventory:NightlyRunTime` | Local start time, for example `02:00`. Empty turns the nightly run off |
| `TimeZone` | The time zone of that start time, as a Windows time zone ID. The default is `Central Standard Time`, which includes daylight time |
| `Automation:RemoteServerInventory:RetentionDays` | How many days to keep finished collections, for example `90`. `0` keeps them all |

The nightly run covers all enabled servers and starts once a night, however many Workers there are. It keeps its
local time all year. In the night when the clock goes forward, a start time that does not exist moves one hour later; in
the night when it goes back, a time that comes twice means the second one. If no Worker is running at that time, the
run can start up to 4 hours late; after that, the night is skipped. A local date has at most one nightly run, so a later
start time that you set after that date's run has started applies from the next date. Nightly runs appear in **Collections** with the requester
`system:server-collection-schedule`, for report readers, approvers and administrators.

`NightlyRunTime` replaced `NightlyRunUtc`. A Worker whose configuration still sets the old one does not start: remove it and
set the local time. The portal shows its times in the `TimeZone` of its own configuration, so use the same value there.

Deletion removes finished collections and their jobs, at most 200 a minute for each Worker, and cannot be undone without a database
backup. The latest successful result and the latest attempt of each server always stay, so the patch report does not
change. An old run then shows only the servers that still have a result in it. Servers, baselines and audit
events are never deleted.

Each start and each deletion is an audit event. If a nightly run is missing, the Worker's log has the reason, such as
no enabled servers or a package that is not registered. An installed service logs to the Windows Application log
under the source `WindowsScriptRunner.Worker`, but only warnings and errors, and these reasons are neither. To see them,
set `Logging:EventLog:LogLevel:WindowsScriptRunner.Worker` to `Information` in the protected configuration and restart
the Worker service. The [Worker installer](../windows-service/README.md#event-log) registers the source.

## Watch the dummy service

The Worker can ask one server about once a minute whether the service `WsrDummy` runs, and record each new start. This is
the watching part of [ADR 0011](../../docs/decisions/0011-watch-one-service-and-start-another.md). It is for a test domain,
off by default, and starts nothing. The service does nothing; its name is fixed in reviewed code. Collection must
[already be turned on](#turn-on-collection), because the watch uses the same package setting, domains and account.

1. Apply the migration `AddServiceWatch` and update the Worker and the portal.
2. On the watched server, install the service with
   [`Install-WsrDummyService.ps1`](../../PSScripts/Install-WsrDummyService.ps1). It stays stopped and starts only by hand.
3. Sign `WindowsScriptRunner.ServiceWatch.psd1` and `.psm1`, and register the endpoint in an elevated 64-bit Windows
   PowerShell 5.1. This endpoint refuses `-AllowUnsignedModule`, also in a test lab:

   ```powershell
   .\jea\Register-WsrInventoryEndpoint.ps1 -Endpoint ServiceWatch -CollectorAccount 'CONTOSO\wsr-worker$' -ExpectedDomain contoso.com -SignerThumbprint <thumbprint>
   ```

   The endpoint offers one function without parameters, `Get-WsrWatchedService`. It returns the state of the service and the
   time when its process was created. It has the same limits as the inventory endpoint, and the two do not depend on each other.
4. On every Worker host, run [`Install-ReviewedAutomationArtifact.ps1 -Package ServiceWatch`](../powershell/README.md) with the
   same `InstallRoot` and `ServiceAccount` as for `RemoteServerInventory`.
5. Set `Automation:RemoteServerInventory:WatchService` to `true` in the protected configuration of every Worker, and restart
   the Worker service. A Worker with this setting does not start when the script is missing or changed.
6. An administrator opens **Administration**, then **Service watch**, and chooses the watched server and a second server.
   Both must be enabled in the [server list](#fill-the-server-list). The second one is only saved for now. The page then shows the last check, the last certain answer and the last new start.

| Last check | Meaning |
| --- | --- |
| Running, Stopped | The server said so for certain |
| Not certain | The service is not installed, or it was just starting or stopping |
| Not reachable, Access denied, Invalid answer, Endpoint not registered | As in the table [above](#collect-and-read-the-results), but the connection has 5 seconds, and the endpoint is registered with `-Endpoint ServiceWatch` as in step 3 |
| Not asked | The server is disabled in the server list or outside `AllowedDomainSuffixes` |
| Failed | The check failed for another reason or took longer than 30 seconds |

A start counts when the process has another creation time than the last one that was saved. The first certain answer
after the rule is saved or changed is only the starting point. A start that comes more than 10 minutes after the last certain
answer is recorded as *too late*. A service that starts and stops again between two checks is not seen. Each new start is an
audit event by `system:service-watch`; a check without one writes no event. Each check leaves entries in the Security log
of the watched server.

To stop watching, set `WatchService` to `false` in the protected configuration of every Worker and restart the Worker
service. To remove everything from the server, unregister the endpoint
first and then remove the service:

```powershell
.\jea\Unregister-WsrInventoryEndpoint.ps1 -ExpectedMachineGuid <guid> -Endpoint ServiceWatch
```

```powershell
.\Install-WsrDummyService.ps1 -Remove
```

## Set the patch baselines

A baseline is the lowest acceptable revision of a Windows build and its release date. There are two ways to set it.

**From Microsoft's update feed.** Off by default. Set `Automation:RemoteServerInventory:UpdateBaselinesFromMicrosoft` to
`true` in the Worker's protected configuration and restart the Worker service. The Worker then reads the feed when it
starts and once a day.

- The Worker host needs outgoing HTTPS (TCP 443) to `api.msrc.microsoft.com`. It downloads about 50 MB a day and sends only
  the month. If the host reaches the internet through a proxy, set the `HTTPS_PROXY` environment variable for the service.
  A proxy has not been tested.
- The baseline is the newest security update of each Windows Server build from 2016 on, including one that Microsoft
  releases outside Patch Tuesday. Servers without it are *Behind* from the next reading on.
- A server that gets hotpatches instead of the full monthly update is *Behind* until it installs a full update.
- A baseline that you change by hand is replaced within a day if the feed lists its build.
- If a reading fails, the baselines stay as they are, the Worker writes a warning to the Windows Application log, and
  it tries again in an hour. Check the date in the **Last changed** column if the report looks too good.

**By hand.** After each Patch Tuesday an administrator opens **Administration**, then the patch baselines, and enters the
values for each Windows build.

## Read the patch report

**Patch report** shows every enabled server:

| Result | Meaning |
| --- | --- |
| Current | At or above the baseline |
| Behind | Below the baseline, with the days since that update was released |
| Unknown build | No baseline for this Windows build |
| No recent data | The last successful answer is older than 7 days, or there is none |

A server that waits for a restart keeps its old revision until it restarts, so the report shows that beside the
result. The report covers Windows updates only, not SQL Server or other products.
