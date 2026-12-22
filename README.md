# Tray Runner

<img src="assets/icon.png" alt="Tray Runner icon" width="80" height="80">

Tray Runner is a lightweight, portable Windows utility for running sequences of commands directly from the system tray. Define a workflow once and launch it with a single click whenever you need it.

## Features

- Run executables, PowerShell scripts and other command-line tools in a defined order.
- Wait for each step to exit before starting the next one.
- Optionally wait a configured amount of time between steps.
- Validate required files and stop when a step reports an error.
- Cancel a running sequence or set a timeout for individual steps.
- Run individual steps with administrator privileges when needed.
- Capture command output and execution results in a local log.
- Edit workflows in a JSON file without rebuilding the app.
- Switch between English and Polish from the tray menu.
- Optionally launch Tray Runner when you sign in to Windows.

## Getting started

Tray Runner is designed for 64-bit Windows 10 and 11 and uses .NET Framework 4.x. No additional libraries or installer are required.

Download the latest `TrayRunner-windows-x64.zip` from the [GitHub releases](https://github.com/ventus34/TrayRunner/releases), extract it to a writable folder and run `TrayRunner.exe`.

1. Build the application from source using the instructions below, or place a prebuilt `TrayRunner.exe` in a folder of your choice.
2. If the folder has no `sequences.json` yet, copy `sequences.example.json` to that name next to the executable. The included example runs two harmless Windows tools and records their output in the log. **Options → Edit sequences...** also copies the example automatically when the configuration is missing, or creates an empty configuration if the example file is unavailable.
3. Launch `TrayRunner.exe`.
4. Click the Tray Runner icon in the Windows notification area and select a sequence.

The interface defaults to Polish when the Windows UI language is Polish, and to English otherwise. Choose **Options → Language → Polski** to switch to Polish, or **Opcje → Język → English** to switch back. The choice is saved locally in `language.txt`.

Use a folder where you can write files so the application can save settings and logs. Select **Options → Edit sequences...** or **Options → View log...** in the tray menu to access those files.

Select **Options → Start with Windows** in the tray menu to enable or disable autostart for your Windows user. Administrator privileges are not required. This launches the tray application at sign-in. If you move the executable to another folder, enable the option again from the new location to update the startup entry.

## Defining workflows

Each sequence contains a display `name` and a list of `steps` in execution order. Open **Options → Edit sequences...** to edit `sequences.json` and reopen the tray menu to see the changes.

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

## Building from source

Open PowerShell in the repository folder and run:

```powershell
.\build.ps1
```

The script discovers the installed C# compiler from a compatible .NET Framework directory on Windows, preferring the 64-bit compiler, to produce `TrayRunner.exe`. It embeds the application icon and creates a starter configuration if you have no existing `sequences.json`. The integration tests use the same compiler discovery.

Exit the tray application before rebuilding its executable. To build to a different file while the existing executable is in use, pass for example `-OutputPath .\TrayRunner.new.exe`.

Run the integration tests with `powershell -NoProfile -File .\tests\run-tests.ps1`. They build isolated temporary executables and do not run the workflows in your `sequences.json`.

GitHub Actions runs the tests and builds a downloadable ZIP for pushes to `main` and pull requests. Pushing a version tag in the form `v1.2.3` publishes a GitHub release after the build and tests pass.

## Command-line usage

The executable also supports validating a configuration or running a named sequence while the tray app is open.

| Argument | Action |
| --- | --- |
| `--check` | Validate the configuration, programs and required files. |
| `--run "Example"` | Execute a sequence by name and write the result to the log. |

Both commands return exit code `0` on success and `1` on failure. `--run` returns `2` with an error message if another sequence is already running in the same Windows session; opening the tray alone does not block it. Because the executable is a Windows GUI application, use PowerShell's `Start-Process -Wait -PassThru` to reliably wait for it and inspect its exit code. Command-line messages are attached to the parent console when available and can also be redirected.

```powershell
(Start-Process .\TrayRunner.exe -ArgumentList '--check' -Wait -PassThru).ExitCode
```
