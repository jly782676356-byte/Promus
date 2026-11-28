# Contributing

> **中文：** [CONTRIBUTING.md](https://github.com/jly782676356-byte/Promus/blob/main/CONTRIBUTING.md)

Issues and PRs are welcome. This is a spare-time project, so replies may be slow.

## How the English edition is made (read this before changing code)

- The repository root holds the Chinese source tree (`src\`, `installer\`, `assets\`, `build.ps1`). It is the original the author develops in, and its Chinese UI text and code comments are the source for the translation.
- This folder, `en\` in the repository, is the English edition. Its `src\` and `installer\` are **generated** from the Chinese tree by a translation pipeline: every Chinese string literal and comment is looked up in translation tables and replaced, and a few English-only code patches are applied (for example where code inspects the translated text, spacing around punctuation, a Western UI font for the installer, a wider update dialog). The icon, manifest, `LICENSE` and `.gitattributes` are copied over. The pipeline's scripts and tables are not part of the repository at the moment.
- The documents in `en\` (`README.md`, `PRIVACY.md`, `CHANGELOG.md`, `CONTRIBUTING.md`, `docs\USAGE.md`, `NOTICE`), `build.ps1` and `tools\make-release.ps1` are maintained by hand; the pipeline doesn't overwrite them.
- So: **make code changes in the Chinese source at the repository root**, not in `en\src\` or `en\installer\`. Changes made there are lost the next time the English tree is regenerated. To change English wording, open an issue or a PR that shows the change; it will be carried into the translation tables. When you change Chinese UI text, change as little of the existing sentences as possible and list what you changed in the PR.
- `build.ps1` in this folder builds the English edition; `build.ps1` at the repository root builds the Chinese edition.

## When reporting a problem, please include

- Promus version; Windows version (10 / 11 and build number); display scaling and number of monitors
- CPU and GPU model; whether it is an ASUS machine; laptop or desktop
- Whether Promus was running with administrator rights or in restricted mode (the label at the right of the top bar)
- Which edition you use (English or Chinese UI)
- Screenshots taken with `Promus.exe --demo` (all data is made up)
- **Don't paste files from `logs\`, `Promus.ini` or `gpu-pref-backups\`, or a `--selftest` result file, as they are**: they contain the process names and program paths of your computer. If a log really is needed, replace process names, paths and user names first

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

- All it needs is the .NET Framework 4 compiler `csc.exe` that ships with Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`). No Visual Studio, no .NET SDK, no third-party dependencies; the only referenced assemblies are `System`, `System.Core`, `System.Drawing`, `System.Windows.Forms` and `System.Management`.
- Compiler options: x64, warnings as errors (`/warnaserror+`). Don't introduce new warnings.
- Output in `dist\`: `Promus.exe`, `Promus-Setup-<version>-en.exe` (the installer, with `Promus.exe` and the documents compiled into it), `Promus-<version>-portable-en.zip` (the portable edition, with `portable.txt`). The same script at the repository root produces the `-zh` files.
- The version number is written in one place only, `AppInfo.Version` in `src\AppInfo.cs`; `build.ps1` reads it from there.
- Making a release: run `build.ps1` first, then `powershell -ExecutionPolicy Bypass -File tools\make-release.ps1 -OutDir <folder>`. It copies the installer and the zip and writes `SHA256SUMS-en.txt` and `RELEASE_NOTES-en.md` (the body is the section for this version in `CHANGELOG.md`).
- If you fork Promus: change `RepoOwner` / `RepoName` in `src\AppInfo.cs` (in the Chinese tree at the root; the English tree is generated from it) to your own repository. Otherwise your builds check this project for new versions, and the "Donate…" button points to this project.

## Code conventions

- **C# 5** (the version of the `csc.exe` that ships with Windows), so these are not available: `?.`, `$"…"` string interpolation, expression-bodied members (methods / properties written with `=>`), `nameof`, `out var`, `is` pattern matching, auto-property initializers (`{ get; set; } = …`).
- Source files are **UTF-8 with BOM + CRLF** (see `.gitattributes`); `.md` files use LF.
- **New features that change the system**: off by default, or ask for confirmation before acting. Respect the levels in `Protect` (`src\Core.cs`): critical system processes are always refused; UI-sensitive processes, the foreground process, the game list and the protected list are never trimmed automatically. Update *What it does to your system* in the README and `PRIVACY.md` at the same time, in both languages.
- **New readings**: respect the switches in Monitoring and the rule that *nothing is read while neither the window nor the mini window is visible* (see `src\Sampler.cs`), and add them to the table of readings in `PRIVACY.md`.
- **Demo mode**: new functions that read or change something start with `if (Demo.On) return Demo.…;`, so that demo mode only uses the fake model in `src\Demo.cs` and never touches the real system.
- **Network access**: there is exactly one place, `src\Update.cs`, and it is off by default. Any new network access must be off by default and documented in `PRIVACY.md`.

## Testing

**Read these first.** Promus changes the system, so when you test:

- **Always isolate the data**: set the environment variable `PROMUS_HOME=<a temporary folder of your own>`, or use `--demo` (it puts its data in `%TEMP%\Promus-demo` by itself, or in `Promus-demo` under `PROMUS_HOME` if that is set). Don't let tests write to your own `%APPDATA%\Promus`.
- **Always add `--no-elevate` (or `--demo`)**: otherwise the program asks for administrator rights right at startup, and when it restarts as administrator it **does not pass on** your test options.
- **Don't add `--trim`**, and don't run `--ops` / `--deep` as administrator: they act on the real background processes and system memory lists of your computer.
- **Don't click UI paths with side effects on your own system** (cleanup; trim / end / priority changes on the Processes page; switching preferences on the GPU page; start at sign-in). To see what cleanup, process and GPU-page actions do, use `--demo`: in demo mode they only change fake data. Leave the start-at-sign-in checkbox alone when testing.

```powershell
$env:PROMUS_HOME = "$env:TEMP\promus-test"
.\dist\Promus.exe --no-elevate --selftest "$env:TEMP\promus-test\selftest.txt"
.\dist\Promus.exe --no-elevate --guitest="$env:TEMP\promus-test\gui.txt"
.\dist\Promus.exe --demo --shots="$env:TEMP\promus-test\shots"
```

| Option | What it does | Watch out |
|---|---|---|
| `--selftest <result.txt>` | Logic self-test without a window; results go to the file; exit code 0 = all passed | Reads the real process table, so **the result file contains the names of the processes using the most memory on your computer**; starts a few temporary child processes for its tests; the GPU-preference tests only write `HKCU\Software\PromusSelfTest` and delete it afterwards. Without a file name it writes `selftest.txt` in the data folder |
| `--selftest … --ops` | Adds single-process control tests | Priority changes, trimming and ending target a `cmd.exe` child process it starts itself; but it also runs "Clear low-priority standby list" once: skipped in restricted mode, a real system operation as administrator |
| `--selftest … --deep` | Also clears the file cache and writes back modified pages | A real system operation as administrator; **don't use it on your own system** |
| `--selftest … --trim` | Also really trims background processes | **Don't use it** |
| `--selftest … --leak` | End-to-end test of leak detection | Starts a few PowerShell child processes that leak memory / handles and keep a core busy, and ends them afterwards |
| `--selftest … --nvml` | Adds NVML reading tests | Read-only |
| `--demo --selftest <result.txt>` | Self-test in demo mode | Skips the checks aimed at the real machine; checks only the fake data, and that changes land only in the fake model |
| `--guitest=<result.txt>` | In-process UI self-test (hotkeys, mini window resizing / fading / click-through, snapshot window, GPU page flows and more) | Writes neither settings nor logs; the GPU-page tests only write `HKCU\Software\PromusGuiTest` and delete it afterwards; registers global hotkeys (only candidates no other program has taken) |
| `--shots=<folder>` | Takes PNG screenshots of every page (Ink + Paper), the mini window and the snapshot window | Writes neither settings nor logs. **Without `--demo` it captures the real processes on your computer**. During the run it executes "Clear low-priority standby list" once (to capture a cleanup result): in demo mode this only changes fake data, in restricted mode it is skipped, as administrator it is a real system operation |
| `--perf=<file>` | Measures UI redraw times | Writes neither settings nor logs |
| `--demo` | Demo mode: all UI data is made up; cleanup, process and GPU-preference actions only change fake data; doesn't ask for administrator rights (the UI shows it as elevated), doesn't register global hotkeys, doesn't check for updates, doesn't write GPU-preference undo files | Frozen during screenshot runs by default (the numbers are the same every time); `--demo-live` doesn't freeze, `--demo-hold` freezes during normal use too |
| `--demo-hw=full\|noasus\|nonvidia\|nogpu\|desktop` | In demo mode, pretend to have different hardware: full (ASUS laptop + NVIDIA) / not ASUS / no NVML / integrated graphics only / desktop | To check what the UI looks like when some hardware is missing |
| `--no-elevate` | Don't ask for administrator rights this time (restricted mode) | |
| `--page=N` | Open page N after startup: 0 Overview, 1 Processes, 2 Cleanup & auto policy, 3 Rules & lists, 4 GPU, 5 Performance, 6 Settings | |
| `--focus=0` / `--focus=1` | For tests: treat the window as *inactive* / *active*, to check the throttling logic | |

After UI changes, please run `--demo --shots=` and look for cut-off or overlapping text on every page, in the English edition too (English labels are longer); take one set for each `--demo-hw=` option to see what missing hardware looks like. After changing detection logic (pressure levels, commit calibration, leak detection, GPU-preference parsing…), please run `--selftest`.

### Testing the update check against a local fake server

The update URL can be replaced with an environment variable. **Don't use `--demo` for this** (demo mode never checks for updates); use an isolated data folder and restricted mode:

1. Prepare a file `latest.json`:

   ```json
   {"tag_name": "v9.9.9", "html_url": "http://127.0.0.1:8765/release", "draft": false, "prerelease": false}
   ```

2. Start a local server in its folder, for example `python -I -m http.server 8765 --bind 127.0.0.1`.
3. Start Promus:

   ```powershell
   $env:PROMUS_HOME = "$env:TEMP\promus-upd"
   $env:PROMUS_UPDATE_URL = "http://127.0.0.1:8765/latest.json"
   .\dist\Promus.exe --no-elevate
   ```

4. Settings → General → "Updates & support" → "Check now": you should get "New version available: 9.9.9", and a small red dot appears next to the PROMUS title.

- `PROMUS_UPDATE_URL` only accepts `http://127.0.0.1` / `http://localhost` addresses (anything else is ignored, and GitHub is asked as usual). Only while it is set does Promus open pages on the local address; normally it only opens pages of this project on GitHub (under `https://github.com/jly782676356-byte/Promus`).
- To see the 30-day reminder: in the test data folder, change `prompted=` in `update.txt` to `1` (a time long ago); start Promus and keep the main window open, and the reminder appears within a minute.
- `PROMUS_NO_UPDATE_CHECK=1`: turns the update check off completely, with no reminder either.

## Source layout

`src\` (all parts of one WinForms program; `MainForm` is a partial class split over several files):

- `Program.cs`: entry point, command-line options, elevation, single instance, startup scheduled task. `AppInfo.cs`: name, version, repository URL, data folder.
- `Sampler.cs`, `Model.cs`, `CommitRisk.cs`: sampling thread, memory snapshots, process table, pressure levels, commit calibration.
- `Cleaner.cs`, `Policy.cs`, `ProcCtl.cs`: cleanup actions, auto policy, rules engine, runaway alerts, text diagnosis, per-process control.
- `Gpu.cs`, `GpuPref.cs`, `Power.cs`, `Thermal.cs`, `IoStats.cs`: VRAM, NVML, GPU preferences, power and battery, temperature / per-core data / fans, disk and network.
- `Update.cs`, `MainForm.Update.cs`: the update check and the "Updates & support" card. `Demo.cs`: fake data for demo mode.
- `MainForm*.cs`, `MiniForm.cs`, `Headline.cs`, `OverviewBlocks.cs`, `Snapshots.cs`, `UiKit*.cs`, `InkKit.cs`, `Theme.cs`: the UI.
- `SelfTest*.cs`: the `--selftest` self-test.

`installer\Installer.cs`: the installer / uninstaller (compiled only together with `src\AppInfo.cs`). `assets\`: icon, manifest, donation QR codes.
