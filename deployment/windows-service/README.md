# Windows Service deployment

## Status

`WindowsScriptRunner.Worker` is buildable and contains durable registration, heartbeat, queue polling, lease renewal/recovery, and the disabled-by-default reviewed automation composition. Phase 9 adds Windows Service hosting integration and explicit install/verify scripts. A production installation has not been performed.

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

Running the Worker interactively is suitable for development validation only. The installer does not start a service unless `-Start` is supplied, and CI installs, upgrades, starts, and removes the service with its virtual account on a disposable runner. A gMSA installation has not been exercised.

See [Worker queue](../../docs/worker-queue.md) and [Worker project](../../src/WindowsScriptRunner.Worker/README.md).
