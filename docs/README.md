# Documentation

This directory documents the implementation merged through Phase 8, the merged Phase 9 deployment-tooling foundation, and the remaining production-readiness work. Historical phase evidence remains in `validation-report.md`; current-state documents describe the repository as it exists now.

## Start here

- [Roadmap](roadmap.md) — authoritative project status, execution order, and exit gates
- [Phase 9 deployment runbook](phase-9-deployment.md) — release layout, deployment order, and remaining production boundary
- [Development setup](development-setup.md) — prerequisites, validation, local database, Web, and Worker startup
- [Architecture](architecture.md) — project boundaries and runtime flow
- [Security](security.md) — trust boundaries, protected data, and residual risks
- [Windows authentication](windows-authentication.md) — Negotiate, SID mapping, configuration, and safe sign-out
- [Authorization matrix](authorization-matrix.md) — policy, resource, and route decisions
- [Approval workflow](approval-workflow.md) — authenticated review, decision, PRG, and separation of duties
- [Approval fingerprints](approval-fingerprints.md) — canonical trusted review evidence and decision-time verification
- [Validation report](validation-report.md) — chronological command and test evidence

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

## Deployment status

The `deployment` directory contains operator-run IIS, Windows Service, reviewed SQL migration, and hash-pinned PowerShell artifact installation tooling. Those scripts are building blocks; representative-host deployment, environment-specific configuration, operational validation, backup/restore and rollback rehearsal, and production approval remain outstanding.
