# IIS deployment

## Status

Phase 9 has added an explicit HTTPS IIS install and verification script. A production installation has not been performed.

`WindowsScriptRunner.Web` is buildable and publishable. The repository now provides:

- `Install-WindowsScriptRunnerWeb.ps1`, which requires a published `web.config`, an existing LocalMachine certificate thumbprint, an HTTPS host name, and an elevated session; and
- `Verify-WindowsScriptRunnerWeb.ps1`, which checks site, application-pool, certificate thumbprint and validity, SNI binding, Windows authentication, publish-folder permissions, and optional readiness state with a bounded `ReadinessTimeoutSeconds`.

The installer requires `ExpectedMachineGuid`; both commands must run in native 64-bit Windows PowerShell 5.1
with `WebAdministration`. Preflight verifies the ASP.NET Core module, Windows Authentication module,
and installed ASP.NET Core 10 runtime. Installation enables IIS Windows Authentication; operators
must explicitly verify the application's intended anonymous health responses and protected route
responses after deployment.

The installer locks down the publish folder so that only administrators can change it. On 2026-12-24 the installer and the verifier ran against a real IIS for the first time, on Windows Server 2022 in a test domain. That run found and fixed two defects; see the [validation report](../../docs/validation-report.md#rehearsal-of-the-current-version-in-a-test-domain).

## Settings and database access

The portal reads its protected JSON file from the path in `WindowsScriptRunnerConfig`. Set that variable for the application pool only, after the installer has created the pool, and restart the pool:

```powershell
& "$env:windir\System32\inetsrv\appcmd.exe" set config -section:system.applicationHost/applicationPools "/+[name='WindowsScriptRunner'].environmentVariables.[name='WindowsScriptRunnerConfig',value='<absolute path>.json']" /commit:apphost
Restart-WebAppPool WindowsScriptRunner
```

Only administrators and `IIS AppPool\WindowsScriptRunner` may read the file. The pool signs in to a SQL Server on another host as the web server's computer account, `DOMAIN\SERVER$`, so give that account read and write rights on the database.

When the pool restarts, also after 20 minutes without use, a form that was still open cannot be saved and gives HTTP 400. Open the page again. The keys that protect forms are kept in memory only.

## Still required

The production rollout still requires:

- a representative Windows Server test with the .NET Hosting Bundle;
- certificate provisioning and renewal ownership;
- service-account identity and filesystem permission sign-off;
- protected production configuration injection;
- protected report and approval/rejection route validation, including authorization behavior;
- health-probe, Negotiate, SPN/Kerberos, and browser-zone validation; and
- installation, upgrade, rollback, and verification evidence.

The Web project provides the dashboard, job, Worker, server list, and collection pages, authorized typed report views, and approval/rejection actions, plus `/health`, `/health/live`, and `/health/ready` endpoints. Production rollout must validate both the route behavior and the authorization outcomes for the configured Windows groups.

Do not treat `dotnet publish` output or a script dry run as a production IIS installation. The HTTPS script requires an existing valid certificate with a private key and the verification script can probe readiness, but this repository change does not claim representative-host validation.
