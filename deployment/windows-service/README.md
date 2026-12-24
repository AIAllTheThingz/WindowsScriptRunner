# Windows Service deployment

## Status

`WindowsScriptRunner.Worker` is buildable and contains durable registration, heartbeat, queue polling, lease renewal/recovery, and the two reviewed packages, both disabled by default. It runs as a Windows Service, and this folder holds the install and verify scripts. A production installation has not been performed.

The repository now provides:

- `Install-WindowsScriptRunnerWorker.ps1` with `ExpectedMachineGuid`, explicit service identity, publish-root validation, automatic restart actions, publish-folder lockdown, upgrade protection, post-install verification, and `-WhatIf` support; and
- `Verify-WindowsScriptRunnerWorker.ps1` with required `ExpectedServiceAccount` for exact executable, account, automatic-start, folder-permission, and optional running-state checks. Run it elevated.

The installer accepts only the matching virtual service account (`NT SERVICE\WindowsScriptRunner.Worker`) or a pre-provisioned group Managed Service Account (`DOMAIN\name$`). Ordinary user accounts and built-in service identities are rejected; the selected identity must already have its approved rights before installation.

The production rollout still requires:

- a representative Windows Server installation and clean install/upgrade/rollback rehearsal;
- a dedicated service identity with approved least-privilege rights;
- event-log or telemetry-export configuration;
- protected production configuration and secret injection;
- trusted-script and working-directory creation with reviewed permissions; and
- service health and deployment-verification evidence.

Running the Worker interactively is suitable for development validation only. The installer does not start a service unless `-Start` is supplied, and CI installs, upgrades, starts, and removes the service with its virtual account on a disposable runner. A gMSA installation ran once, in a test domain on 2026-12-24: the service started without a separate "Log on as a service" grant.

Server collection needs a gMSA, because the Worker signs in to other servers as its service account. The virtual service account is enough for the local package. Supply settings as environment variables of the service or in the JSON file named by `WindowsScriptRunnerConfig`; see the [deployment runbook](../../docs/phase-9-deployment.md#required-acceptance-record).

See [Worker queue](../../docs/worker-queue.md) and [Worker project](../../src/WindowsScriptRunner.Worker/README.md).
