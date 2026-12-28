# Repository-maintenance automation

No repository-maintenance scripts are currently provided in this directory.

Production automation artifacts do not belong here. The three reviewed artifacts, `windows.local-host-inventory`, `windows.remote-server-inventory` and `windows.service-watch`, all version `1.0.0`, are owned by `src/WindowsScriptRunner.Automation/Artifacts` so their source, build-copy rules, and callers remain in one reviewed project. Operator scripts live in `deployment` and `PSScripts`.

Future maintenance scripts must be development or release tooling only. They must not become an alternate application execution path or bypass the Automation and PowerShell trust boundaries.
