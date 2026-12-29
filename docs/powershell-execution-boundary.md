# PowerShell execution boundary

## Scope

The secure process-lifetime boundary for PowerShell 7 on Windows is reused by exactly three production artifacts, `windows.local-host-inventory`, `windows.remote-server-inventory` and `windows.service-watch`, all `1.0.0`, while retaining the controlled integration fixture. The boundary does not select arbitrary scripts, accept command text, retrieve credentials, perform remoting, or persist reports itself; the scripts of the remote package and the service watch do their own remoting. After successful execution, separate Reporting and Application layers validate and persist only the reviewed typed result.

Out-of-process execution keeps PowerShell engine types and runspaces out of the application and gives the boundary operating-system process handles, separate pipes, exit codes, time limits, and tree termination. Windows PowerShell 5.1 is rejected: only a compatible PowerShell Core `pwsh.exe` is accepted.

## Runtime discovery and probe

Candidates are considered in this order:

1. `PowerShellExecution:ExecutablePath`
2. `WINDOWSSCRIPTRUNNER_PWSH_PATH`
3. `pwsh.exe` files found by directly inspecting PATH entries
4. stable installations beneath `%ProgramFiles%\PowerShell`

Paths are canonicalized and deduplicated case-insensitively. Explicit and environment overrides are authoritative, and lower-priority PATH and standard-location candidates are not enumerated when an override is present. During automatic discovery, an inaccessible or transiently unavailable standard-install directory is treated as an unavailable source so PATH candidates can still be probed. Otherwise compatible stable candidates are ordered by highest version and then path for deterministic selection; stable builds are preferred to previews. The default minimum is 7.4.0. Previews are disabled unless configured, and 64-bit is required by default.

The probe uses only `-NoLogo -NoProfile -NonInteractive -Command <constant probe>`. The command is compile-time controlled and contains no caller data. Its bounded JSON result supplies version, PSEdition, platform, OS, and process architecture. `PSEdition=Core` and the Windows platform are mandatory. Probe completion requires root exit and end-of-stream from both redirected pipes, so the configured probe timeout remains active if a candidate leaves a descendant holding inherited handles. When Job Object attachment falls back, normal probe completion requests full-tree termination before the candidate is accepted so detached descendants cannot survive discovery. The first successful runtime is cached so scripts do not cause repeated probes.

## Trusted artifact and arguments

`TrustedPowerShellScript` exposes artifact name, canonical path, expected SHA-256, and allowed parameter names, but its constructor remains internal. Phase 6 gives only the reviewed Automation assembly access to a PowerShell-owned reviewed-artifact factory. Automation supplies compile-pinned metadata; the factory combines only that pinned relative path with the configured trusted root and validates the result before returning a trusted script. Requests, SQL, environment variables, and mutable configuration cannot supply the expected hash, path, or allowlist.

Immediately before launch the validator requires a fully qualified canonical local `.ps1` path beneath the allowed root. Root containment includes a trailing separator and uses Windows case-insensitive comparison. UNC/device paths, traversal, sibling-prefix escapes, alternate data streams, missing files, directories, wrong extensions, and any symbolic-link/junction/reparse component are rejected. SHA-256 is recomputed and compared in constant time. Closing the hash handle before process startup leaves a small filesystem time-of-check/time-of-use window.

Arguments are named only. Names must match `[A-Za-z_][A-Za-z0-9_]{0,99}`, belong to the artifact allowlist, and be unique case-insensitively. Count and value length are bounded. Null, NUL-containing, leading-hyphen, and sensitive-classified values fail before script startup. A leading hyphen is rejected because PowerShell can reinterpret values such as `-Verbose` as common parameters in `-File` mode. Command-line parameters are OS-inspectable, so Phase 5 accepts no secrets.

Startup uses `ProcessStartInfo.ArgumentList`:

```text
-NoLogo
-NoProfile
-NonInteractive
-File
<trusted canonical path>
-<allowed name>
<literal value>
```

No command-line string, shell, `Invoke-Expression`, encoded caller command, stop-parsing token, `powershell.exe`, or execution-policy bypass is used. The fixture runs under the host's real execution policy.

## Isolation and lifecycle

The configured trusted-script and working roots cannot be equal or nested within each other. Each execution atomically reserves its ID and uses Windows exclusive-create semantics for `<working-root>\<execution-id>`. An existing directory, competing creator, or reparse point is rejected, and an internal open claim prevents replacement until cleanup. The child starts there with `UseShellExecute=false`, redirected UTF-8 stdout/stderr, no redirected stdin, no console window, and the trusted runtime path. The claim, reservation, and directory are removed after success, nonzero exit, startup/trust failure, timeout, output overflow, or cancellation. Output and script copies are not retained.

The inherited environment is cleared. Only the fixed Windows runtime allowlist is copied, then `POWERSHELL_TELEMETRY_OPTOUT=1` and `POWERSHELL_UPDATECHECK=Off` are set. Arbitrary parent variables, API keys, connection strings, cloud credentials, and test sentinels do not cross the boundary.

Stdout and stderr are drained concurrently from process start with fixed-size buffers. Separate and combined byte limits bound stored content. Snapshots decode only the longest complete UTF-8 prefix in each stored stream, so a byte limit cannot produce a replacement character or text whose encoded size exceeds the limit. Root-process exit is not treated as normal completion until both redirected pipes reach end-of-stream, so the timeout remains active while descendants can still hold inherited pipe handles. A limit breach marks truncation, stops further storage while continuing to drain, terminates the tree, and returns `OutputLimitExceeded`; the limit state is checked again after the pumps finish so a short-lived process cannot be misclassified as a normal exit. Output text never enters automatic logs.

A normal process exit returns its exact exit code, including nonzero codes. Timeout returns `TimedOut` and does not masquerade as caller cancellation. In-flight caller cancellation stops capture, terminates and drains the tree, cleans the directory, and throws `OperationCanceledException`.

The boundary attempts a Windows Job Object with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` immediately after startup. Timeout, cancellation, overflow, and disposal kill descendants. `Process.Kill(entireProcessTree: true)` is the fallback and retry path and is invoked after fallback root exit, including normal completion, so descendants are terminated whether they retain or close inherited pipes. Termination has a bounded grace period and fails critically if no tree-termination mechanism can be requested or the root remains. Because the process is not created suspended, a small startup-to-assignment race remains. A Job Object is lifetime containment, not a filesystem, registry, network, language, token, or privilege sandbox.

## Controlled fixture

The single fixture uses strict mode and fixed parameters. Its allowlisted modes are:

- `Echo` — Base64-encodes the exact UTF-8 message without evaluating it.
- `Streams` — writes deterministic Unicode markers concurrently to both streams and can return a bounded nonzero code.
- `ExitCode` — returns the requested bounded code.
- `Sleep` — emits its PID and waits for timeout tests.
- `SpawnChild` — starts one fixed-command child, emits both PIDs, and supports inherited-pipe and detached-output tree-termination tests.
- `FloodOutput` — emits bounded deterministic stdout, stderr, or both until the boundary stops it.
- `Environment` — reports only whether a conservatively named variable exists, never its value.
- `WorkingDirectory` — reports the current directory in Base64.

Injection tests include whitespace, quotes, semicolons, ampersands, pipes, backticks, `$()`, `${}`, wildcards, redirection, Unicode, newlines, empty strings, and a recognizable command marker. Every value round-trips literally; no marker executes.

## Logging and production integration

Logs may contain execution ID, artifact name, PowerShell version, timestamps, duration, exit code, termination reason, byte counts, and truncation state. They omit the executable path, parameter values, stdout, stderr, script contents, complete command lines, environment values, connection strings, credential identifiers, and secrets.

The Automation handlers preserve this request model. The local package has no parameters, so its argument list is empty. The remote package receives one allowlisted, non-sensitive argument, `ServerName`, taken from the job target. Each handler derives a deterministic execution ID from `JobId`, invokes only `IPowerShellExecutionBoundary`, and maps structured termination metadata without logging or directly persisting stdout/stderr. The boundary revalidates the pinned script immediately before launch. The service watch reader has no job: it uses a new execution ID for each check, passes the same single argument from the saved rule, and has a limit of 30 seconds. Web does not reference or register PowerShell; only enabled Worker-side Automation composition does.

The local package script emits one compressed JSON object containing only `schemaVersion`, `computerName`, OS description/version/architecture, PowerShell version, and `collectedUtc`. It performs no remoting, network access, registry or file writes, installation, credential use, or expansive enumeration. Reporting validates and canonicalizes the bounded in-memory output, Application atomically persists only the typed fields with lifecycle completion, and the raw output is discarded.

The remote package script connects to one server with Kerberos, calls `Get-WsrServerInventory`, and prints the one string it returned. Its exit codes give the reason of a failure: 10 not reachable, 11 access denied, 12 invalid answer, and 13 endpoint not registered. Windows reports a missing endpoint only to accounts that may use WinRM there, so the Worker normally gets 11 for it. See [remote server collection security](security.md#remote-server-collection-security).
