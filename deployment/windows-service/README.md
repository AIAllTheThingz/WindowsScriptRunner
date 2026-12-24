# Windows Service deployment

## Status

`WindowsScriptRunner.Worker` is buildable and contains durable registration, heartbeat, queue polling, lease renewal/recovery, and the two reviewed packages, both disabled by default. It runs as a Windows Service, and this folder holds the install and verify scripts. A production installation has not been performed.

The repository now provides:

- `Install-WindowsScriptRunnerWorker.ps1` with `ExpectedMachineGuid`, explicit service identity, publish-root validation, automatic restart actions, publish-folder lockdown, [event source](#event-log) registration, upgrade protection, post-install verification, and `-WhatIf` support; and
- `Verify-WindowsScriptRunnerWorker.ps1` with required `ExpectedServiceAccount` for exact executable, account, automatic-start, folder-permission, and optional running-state checks. Run it elevated.

The installer accepts only the matching virtual service account (`NT SERVICE\WindowsScriptRunner.Worker`) or a pre-provisioned group Managed Service Account (`DOMAIN\name$`). Ordinary user accounts and built-in service identities are rejected; the selected identity must already have its approved rights before installation.

The production rollout still requires:

- a representative Windows Server installation and clean install/upgrade/rollback rehearsal;
- a dedicated service identity with approved least-privilege rights;
- alerts on the Worker's event log entries, or a telemetry export;
- protected production configuration and secret injection;
- trusted-script and working-directory creation with reviewed permissions; and
- service health and deployment-verification evidence.

Running the Worker interactively is suitable for development validation only. The installer does not start a service unless `-Start` is supplied, and CI installs, upgrades, starts, and removes the service with its virtual account on a disposable runner, and checks that one of the Worker's warnings reaches the Application log. A gMSA installation ran once, in a test domain on 2026-12-24: the service started without a separate "Log on as a service" grant. An upgrade there on the same day registered the event source, and the Worker's messages reached the Application log.

Server collection needs a gMSA, because the Worker signs in to other servers as its service account. The virtual service account is enough for the local package. Supply settings as environment variables of the service or in the JSON file named by `WindowsScriptRunnerConfig`; see the [deployment runbook](../../docs/phase-9-deployment.md#required-acceptance-record).

## Event log

The installer registers the source `WindowsScriptRunner.Worker` in the Windows Application log, because the service account may not do that itself. Without the source, the Worker's event logging turns itself off after one error under the source `Application`, and all other messages are lost. For a Worker that was installed without the source, run the installer again with `-Upgrade`. If the name already belongs to another log, the installer stops before it changes the service.

The Worker records warnings and errors there, including the heartbeat errors to [alert on](../../docs/worker-queue.md#startup-and-liveness). To record normal activity too, set `Logging:EventLog:LogLevel:WindowsScriptRunner.Worker` to `Information` in the protected configuration and restart the service. This is off by default because it logs every job, and one message a minute for up to 4 hours when a nightly run is due but no server is enabled.

There is no uninstall script. Keep the source when you remove the service: Event Viewer needs it to show the old entries correctly.

See [Worker queue](../../docs/worker-queue.md) and [Worker project](../../src/WindowsScriptRunner.Worker/README.md).
