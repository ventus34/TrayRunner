# Configuration reference

## Defining workflows

Each sequence contains a display `name` and a list of `steps` in execution order. You can edit `sequences.json` directly in any text editor, or use Sequence Editor. Reopen the tray menu to see the changes.

For example, the following configuration runs two PowerShell scripts from a `scripts` directory next to Tray Runner.

```json
{
  "sequences": [
    {
      "name": "Prepare workspace",
      "delayBetweenStepsMs": 1500,
      "steps": [
        {
          "name": "Prepare environment",
          "program": "%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe",
          "arguments": ["-NoProfile", "-File", "%TRAY_DIR%\\scripts\\prepare.ps1"],
          "requiredFiles": ["scripts\\prepare.ps1"]
        },
        {
          "name": "Apply settings",
          "program": "%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe",
          "arguments": ["-NoProfile", "-File", "%TRAY_DIR%\\scripts\\apply.ps1"],
          "requiredFiles": ["scripts\\apply.ps1"]
        }
      ]
    }
  ]
}
```

The optional `delayBetweenStepsMs` sequence property sets the delay in milliseconds between successful steps. It accepts a non-negative whole number (for example, `1500` for 1.5 seconds). Omitting it or setting it to `0` runs steps immediately one after another. The first step starts immediately, the last step has no trailing delay, and **Cancel sequence** also cancels a delay.

### Step properties

| Property | Required | Description |
| --- | --- | --- |
| `name` | No | Step label used in the log. Defaults to the executable name. |
| `program` | Yes | Path to an executable; executable names are not searched in `PATH`. |
| `arguments` | No | Array of individual command-line arguments. |
| `workingDirectory` | No | Working directory of the process. Defaults to the executable's directory. |
| `requiredFiles` | No | Files that must exist before the sequence starts. |
| `failureMessages` | No | Text fragments in the process output indicating a failure. |
| `runAsAdmin` | No | Set to `true` to request elevated execution through Windows UAC. |
| `timeoutSeconds` | No | Positive whole-number limit for the running process. There is no process timeout when omitted. |
| `outputEncoding` | No | Encoding name for captured stdout and stderr, such as `utf-8` or `ibm852`. |

Paths in `program`, `workingDirectory` and `requiredFiles` are resolved relative to the Tray Runner folder, unless specified as absolute paths. Environment variables such as `%APPDATA%` and `%SystemRoot%` are supported in paths and arguments. `%TRAY_DIR%` points to Tray Runner's own folder.

Property names are case-sensitive and unknown properties are reported as configuration errors. `requiredFiles` and `failureMessages` must not contain null, empty or whitespace-only entries. Arguments are passed individually using the standard Windows command-line quoting rules. Shells such as `cmd.exe /c` have additional parsing and metacharacter rules; prefer calling an executable directly when possible.

Tray Runner checks process exit codes and, when output capture is available, searches stdout and stderr separately for configured failure messages across the entire stream. It keeps only the last 65,536 characters of each stream for the log, including on timeout or cancellation. Specify `outputEncoding` when the program's encoding is known; otherwise the current Windows culture's OEM code page is used. Individual tools can use different encodings. Use an encoding name, such as `utf-8`, `windows-1250` or `ibm852`; numeric code-page strings such as `852` are not accepted. The example configuration shows a PowerShell command that emits UTF-8 and specifies the matching `outputEncoding`. Steps using `runAsAdmin` are monitored through their exit codes and cannot use `failureMessages` or `outputEncoding`. A tool may also report errors in its own interface.

The log includes complete command-line arguments, so avoid placing passwords or tokens in them. Store the executable and configuration in a directory writable only by trusted users, especially when using `runAsAdmin`; anyone able to modify them can change what runs after UAC approval.

Use **Cancel sequence** in the tray menu to stop a running sequence. A timeout or cancellation attempts to terminate the current process only; child processes can survive. An unelevated Tray Runner may not have permission to terminate an elevated step. If termination fails, an error reports that the process may still be running, and the execution lock is released. The timeout starts after the process has launched, so it does not limit the UAC prompt itself. If a child process keeps inherited stdout or stderr open after its parent exits, output capture has a separate three-second limit and the step fails because its output is incomplete. During Windows shutdown or sign-out the application may exit before it can terminate a running process.

The log is written on a best-effort basis: a temporary file lock or a lack of write permission does not stop a sequence. When the log reaches 5 MiB, the next entry attempts to move it to `tray-runner.log.1`, replacing the previous archive. A command-line run prints a warning if it cannot write the log.

### Example integration with display and GPU profiles

A sequence can load a display configuration using Monitor Profile Switcher and then import a GPU profile using NVIDIA Profile Inspector. Install those programs separately and adapt the paths to your setup.

Set `delayBetweenStepsMs` on the sequence if you want to give Windows time to settle after switching displays before the GPU profile is imported.

For each display configuration you want to switch to, add a sequence with steps resembling these:

```json
[
  {
    "name": "Switch display profile",
    "program": "tools\\monitorswitcher\\MonitorSwitcher.exe",
    "arguments": ["-debug", "-load:%APPDATA%\\MonitorSwitcher\\Profiles\\Desktop.xml"],
    "requiredFiles": ["%APPDATA%\\MonitorSwitcher\\Profiles\\Desktop.xml"],
    "failureMessages": ["Failed to load display settings", "Failed to set display settings using alternative method", "Failed to get current display settings"]
  },
  {
    "name": "Apply GPU settings",
    "program": "tools\\nvidia\\nvidiaProfileInspector.exe",
    "arguments": ["-silentImport", "-mergeImport", "%TRAY_DIR%\\profiles\\desktop.nip"],
    "requiredFiles": ["profiles\\desktop.nip"],
    "runAsAdmin": true
  }
]
```

Monitor Profile Switcher stores its GUI-created profiles in `%APPDATA%\MonitorSwitcher\Profiles`. The `-mergeImport` option in compatible versions of NVIDIA Profile Inspector imports settings while keeping other existing profile values. The tools and profile files are supplied by the user.
