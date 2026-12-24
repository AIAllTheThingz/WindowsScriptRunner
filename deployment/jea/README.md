# Inventory endpoint

## Status

Built for step 4 of the [roadmap](../../docs/roadmap.md). It has not been registered on a server yet, so the
Kerberos, managed service account and Just Enough Administration (JEA) behavior is **NotRun**. Keep
collection off until it passes in a test domain, then in a pilot of about 10 servers.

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
   Mark it as sensitive so that it cannot be delegated, and add it to no administrators group.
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

```powershell
.\jea\Unregister-WsrInventoryEndpoint.ps1
```

## Turn on collection

Install the package on the Worker host with `Install-ReviewedAutomationArtifact.ps1 -Package RemoteServerInventory`,
then set these values in the Worker's protected configuration:

| Setting | Value |
| --- | --- |
| `Automation:RemoteServerInventory:Enabled` | `true` |
| `Automation:RemoteServerInventory:RegisterOnStartup` | `true` for the first start |
| `Automation:RemoteServerInventory:AllowedDomainSuffixes` | The DNS domains the Worker may connect to, for example `contoso.com` |
| `Worker:MaxConcurrentJobs` | How many servers to collect at once; the default is 1 |

The Worker does not start if collection is enabled without a domain. Every Worker that enables the package may
collect from every listed server, so all of them need the same access.
