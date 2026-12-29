# Documentation

These pages describe the repository as it exists now: the portal, the Worker, the two reviewed inventory packages, the service watch, the deployment tooling, and the remaining production-readiness work. Pages that keep evidence from an earlier date are listed under [validation evidence](#validation-evidence).

## Start here

- [Roadmap](roadmap.md) — authoritative project status, execution order, and exit gates
- [Handoff](../HANDOFF.md) — completed work, open work, and the current validation baseline
- [Development setup](development-setup.md) — prerequisites, one-command test environment, and validation commands
- [Architecture](architecture.md) — project boundaries and runtime flow
- [Security](security.md) — trust boundaries, protected data, and residual risks
- [Windows authentication](windows-authentication.md) — Negotiate, SID mapping, configuration, and safe sign-out
- [Authorization matrix](authorization-matrix.md) — policy, resource, and route decisions
- [Approval workflow](approval-workflow.md) — authenticated review, decision, PRG, and separation of duties
- [Approval fingerprints](approval-fingerprints.md) — canonical trusted review evidence and decision-time verification

## Deployment and operation

- [Server prerequisites](../PSScripts/Install-ServerPrerequisites.ps1) — prepares a server for its role
- [Dummy service](../PSScripts/Install-WsrDummyService.ps1) — installs or removes the service that the Worker can watch in a test domain
- [Phase 9 deployment runbook](phase-9-deployment.md) — release layout, deployment order, and remaining production boundary
- [Deployment tooling](../deployment/README.md) — overview, status, and tests
- [IIS](../deployment/iis/README.md), [Windows Service](../deployment/windows-service/README.md), [SQL Server](../deployment/sql/README.md), and [PowerShell artifacts](../deployment/powershell/README.md)
- [Inventory endpoint](../deployment/jea/README.md) — prepare servers, turn on collection, import servers, read results, and watch the dummy service

## Domain and application

- [Domain model](domain-model.md)
- [Job lifecycle](job-lifecycle.md)
- [Application contracts](application-contracts.md)

## Persistence and reporting

- [SQL Server persistence](sql-server-persistence.md)
- [Database schema](database-schema.md)
- [Database migrations](database-migrations.md)

## Worker and execution

- [Worker queue](worker-queue.md)
- [Worker leases](worker-leases.md)
- [PowerShell execution boundary](powershell-execution-boundary.md)

## Architecture decisions

1. [Strongly typed identifiers](decisions/0001-strongly-typed-identifiers.md)
2. [Job state machine](decisions/0002-job-state-machine.md)
3. [Published script-version immutability](decisions/0003-published-script-version-immutability.md)
4. [SQL Server persistence](decisions/0004-sql-server-persistence.md)
5. [Worker queue leasing](decisions/0005-worker-queue-leasing.md)
6. [PowerShell child-process boundary](decisions/0006-powershell-child-process-boundary.md)
7. [First production automation package](decisions/0007-first-production-automation-package.md)
8. [Typed durable inventory reporting](decisions/0008-typed-durable-inventory-reporting.md)
9. [Windows SID identity and trusted approval evidence](decisions/0009-windows-sid-identity-and-trusted-approval-evidence.md)
10. [Server inventory and patch-level reports from remote servers](decisions/0010-remote-server-inventory-and-patch-reports.md)
11. [Watch a service on one server and start it on a second one](decisions/0011-watch-one-service-and-start-another.md)
12. [Actions that change servers](decisions/0012-actions-that-change-servers.md)

## Projects

[Domain](../src/WindowsScriptRunner.Domain/README.md), [Application](../src/WindowsScriptRunner.Application/README.md), [Contracts](../src/WindowsScriptRunner.Contracts/README.md), [Infrastructure](../src/WindowsScriptRunner.Infrastructure/README.md), [Reporting](../src/WindowsScriptRunner.Reporting/README.md), [PowerShell](../src/WindowsScriptRunner.PowerShell/README.md), [Automation](../src/WindowsScriptRunner.Automation/README.md), [Worker](../src/WindowsScriptRunner.Worker/README.md), and [Web](../src/WindowsScriptRunner.Web/README.md)

## Validation evidence

These pages record what was checked on a given date. Older entries are kept as they were written.

- [Validation report](validation-report.md) — newest entry first, then the history by phase
- [Test setup validation](test-environment-validation.md) — live checks of the one-command test environment
- [Local refactor validation](local-refactor-validation.md)
- [Governance adoption record](public-ai-governance/ADOPTION_RECORD.md)

## Deployment status

The `deployment` directory contains operator-run tooling for IIS, the Windows Service, reviewed SQL migrations, hash-pinned PowerShell artifacts, and the read-only endpoints on collected and watched servers. The scripts are building blocks. Representative-host deployment, environment-specific configuration, operational validation, backup/restore and rollback rehearsal, and production approval remain outstanding.
