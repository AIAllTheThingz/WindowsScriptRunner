# Repository-maintenance automation

No repository-maintenance scripts are currently provided in this directory.

Production automation artifacts do not belong here. The two reviewed artifacts, `windows.local-host-inventory` and `windows.remote-server-inventory`, both version `1.0.0`, are owned by `src/WindowsScriptRunner.Automation/Artifacts` so their source, build-copy rules, and handlers remain in one reviewed project. Operator scripts live in `deployment` and `PSScripts`.

Future maintenance scripts must be development or release tooling only. They must not become an alternate application execution path or bypass the Automation and PowerShell trust boundaries.
