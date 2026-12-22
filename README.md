# Tray Runner

<img src="assets/icon.png" alt="Tray Runner icon" width="72" height="72">

Run a group of programs, scripts or commands with one click from the Windows system tray. Tray Runner waits for each step to finish before starting the next, so you can switch display profiles, prepare a workspace or automate your daily routine.

**[Download the latest release](https://github.com/ventus34/TrayRunner/releases/latest)**

For 64-bit Windows 10 and 11. Portable, with no installer or additional downloads required.

## Get started

1. Open the [latest release](https://github.com/ventus34/TrayRunner/releases/latest) and download `TrayRunner-windows-x64.zip` from **Assets**.
2. Extract the ZIP to a folder where you can save files, such as a folder in Documents.
3. Run `TrayRunner.exe` and find its icon in the notification area (it may be under the **Show hidden icons** arrow).
4. Click the icon and choose a sequence. Try **Example** to run two harmless Windows commands.

<img src="assets/tray-menu.png" alt="Tray Runner menu with PCOK, Single and TV sequences" width="206">

## Create your own sequences

Open **Options → Edit sequences...** from the tray, or double-click the separate `SequenceEditor.exe` in the same folder.

1. Click **Add...** to create a sequence and give it a name. You can optionally set a pause between steps in milliseconds.
2. Select your sequence and click **Add step...**. Browse for the program you want to run and add its arguments, one per row. Repeat for each program or script.
3. Use the up and down arrows to change the order. The **Advanced** tab in a step lets you set the working folder, timeout, required files, failure messages and output encoding. Check **Run as administrator** if the program needs elevated privileges.
4. Click **Save**, then reopen the tray menu and select your new sequence.

The editor works with `sequences.json`. Use **Open...** to edit another configuration or **New...** to start with an empty file. Tray Runner reads the `sequences.json` beside its executable. You can also edit the file directly in any text editor. See the [configuration reference](docs/configuration.md) for all available settings and examples.

## Tray options

<img src="assets/options-menu.png" alt="Tray Runner Options submenu with editor, log, Windows startup and language settings" width="358">

| Option | What it does |
| --- | --- |
| Edit sequences... | Open the sequence editor. |
| View log... | See the output and results from your previous runs. |
| Start with Windows | Launch Tray Runner automatically when you sign in. |
| Language | Switch between English and Polish. |
| Exit | Close Tray Runner. |

While a sequence is running, choose **Cancel sequence** to stop it. A failed step stops the sequence automatically and reports the error in the log.

Tray Runner keeps your configuration and log beside its executable. If you move the folder, enable **Start with Windows** again from the new location. When updating, keep your `sequences.json` and replace the old executables with the new ones.

## More examples and advanced settings

- [JSON configuration reference](docs/configuration.md), including PowerShell and display/GPU profile examples.
- [Example configuration](sequences.example.json) supplied in the download.
- Tray Runner launches the tools and scripts you choose. Install those tools separately when needed.

## Building from source

Open PowerShell in the repository folder:

```powershell
.\build.ps1
```

The build discovers the installed .NET Framework C# compiler, embeds the application icon, builds `TrayRunner.exe` and `SequenceEditor.exe`, and creates a starter configuration if none exists. Exit both applications before rebuilding. To build to a different directory without replacing your existing executables, use `-OutputPath .\dist\TrayRunner.exe`.

Run integration tests with:

```powershell
powershell -NoProfile -File .\tests\run-tests.ps1
```

Tests build isolated temporary executables and do not run the workflows in your local configuration. GitHub Actions builds a downloadable ZIP for pushes to `main` and pull requests. Pushing a version tag in the form `v1.2.3` publishes a GitHub release after the build and tests pass.

## Command-line usage

| Argument | Action |
| --- | --- |
| `--check` | Validate the configuration, programs and required files. |
| `--run "Example"` | Execute a sequence by name and write the result to the log. |

Both commands return exit code `0` on success and `1` on failure. `--run` returns `2` if a sequence is already running. A Windows GUI executable may return control to the console immediately, so use `Start-Process -Wait -PassThru` to wait and inspect its exit code.

```powershell
(Start-Process .\TrayRunner.exe -ArgumentList '--check' -Wait -PassThru).ExitCode
```
