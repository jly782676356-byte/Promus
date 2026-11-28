# Privacy: what Promus reads, what it writes, and when it goes online

> **中文：** [PRIVACY.md](https://github.com/jly782676356-byte/Promus/blob/main/PRIVACY.md)

Applies to version 0.1.0. All of the source code is in the repository, and every item below can be matched to the code (source files in parentheses).

In short: **no telemetry; Promus does no crash reporting of its own and uploads nothing.** (Windows Error Reporting may collect crash information depending on your system settings; that is a Windows feature.) There is exactly one network feature, the update check, and it is off by default. The process names and program paths Promus reads are used only in the UI and in the log, settings and undo files on your own computer.

## Network

| When | Network access? |
|---|---|
| Normal use (default settings) | **None.** |
| The "Check for a new version?" dialog every 30 days | **None.** It is a local dialog; it only appears when automatic checks are off, you haven't chosen "Don't remind me", and the main window is open. (`src/Update.cs`, `UpdatePromptForm`; `src/MainForm.Update.cs`) |
| **Update check**: you chose "Check once" or "Always check" in that dialog, clicked "Check now" in Settings, or turned on automatic checks | **One GET request** to `https://api.github.com/repos/jly782676356-byte/Promus/releases/latest`. The only request headers are `User-Agent: Promus/<version>` and `Accept: application/vnd.github+json`: **no cookies, no tokens, none of your data** (GitHub sees your IP address, as with any website). Timeout 10 seconds. Only `tag_name`, `html_url`, `draft` and `prerelease` are taken from the response; `html_url` is used only if it is a page of this project on GitHub (under `https://github.com/jly782676356-byte/Promus`); drafts and pre-releases are ignored; a repository with no release yet (404) counts as up to date. **Nothing is downloaded or installed automatically.** (`src/Update.cs`, `UpdateChecker.CheckBlocking`) |
| With automatic checks on | One check about 20 seconds after startup (skipped if the last check was less than 24 hours ago); after that, while Promus is running, it looks once a minute and checks again only when 24 hours have passed since the last check. (`src/MainForm.Update.cs`; `src/Update.cs`, `AutoDue`) |
| Demo mode (`--demo`), or the environment variable `PROMUS_NO_UPDATE_CHECK=1` | No update check at all, and no 30-day reminder. (`src/Update.cs`, `UpdateChecker.Enabled`) |
| You click "Open release page", "All releases", "Project page" or "Donate…", or answer *Yes* in the new-version dialog | Your default browser opens a page of this project on GitHub (under `https://github.com/jly782676356-byte/Promus`); Promus itself sends no request. When Promus runs as administrator, it hands the URL to Explorer, so the browser does not inherit administrator rights. (`src/Update.cs`, `OpenPage`, `SafeUrl`) |

NVML (`nvml.dll`) is a component of the NVIDIA driver that is loaded locally; Promus only calls its reading functions, and nothing goes over the network.

## What it reads on your computer (read-only)

| What | How | When |
|---|---|---|
| Physical memory total / available, commit charge / limit, system cache, kernel paged / non-paged pool, total handles / processes / threads | `GlobalMemoryStatusEx`, `GetPerformanceInfo` (`src/Sampler.cs`) | Every sampling cycle (1 second by default; 3 seconds by default when neither the window nor the mini window is visible) |
| Memory composition and paging: free, modified, the three standby priority bands, page-in / page-out / fault rates, page file usage | Performance counters `Memory`, `Paging File` (`src/Sampler.cs`) | Same as above |
| **Process table**: for each process the **process name**, PID, parent PID, session ID, creation time, working set / private / commit, CPU time, handle count, thread count, page fault count | One `NtQuerySystemInformation(SystemProcessInformation)` call (`src/Model.cs`). To detect leaks, roughly the last 10 minutes of commit and handle samples per process are kept in memory | At the "Process table" interval (5 seconds by default, 2 seconds while the Processes page is open) |
| **Full program path** | `QueryFullProcessImageName` (`src/ProcCtl.cs`). For system processes that can't be read without elevation, a file with the same name in `System32` is used as a fallback (`src/GpuPref.cs`) | When you select a process on the Processes page; when the GPU page refreshes (once per process, cached) |
| Memory priority, CPU priority, Efficiency mode, I/O priority, CPU affinity and working-set limit of the selected process | `GetProcessInformation`, `GetPriorityClass`, `NtQueryInformationProcess`, `GetProcessAffinityMask`, `GetProcessWorkingSetSizeEx` (`src/ProcCtl.cs`) | When you select a process on the Processes page |
| Foreground window: its process ID, window class name, window position and the bounds of its screen (to tell whether it is full-screen / a game). **Window titles are not read** | `GetForegroundWindow`, `GetWindowThreadProcessId`, `GetClassName`, `GetWindowRect`, `GetMonitorInfo`, `GetWindowLong` (`src/Native.cs`, `FgProbe`) | Every sampling cycle; once more right before a cleanup |
| Page file configuration, free space on the page file's drive | Registry `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management`, value `PagingFiles`; `DriveInfo` (`src/CommitRisk.cs`) | Configuration every 10 minutes, free space every 30 seconds |
| VRAM total, used, per-app VRAM | `HardwareInformation.qwMemorySize` of each display adapter under registry `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-…}`; performance counters `GPU Adapter Memory`, `GPU Process Memory` (`src/Gpu.cs`, `src/GpuPref.cs`) | While the window or the mini window is visible; per-app VRAM only while the Overview, Processes page, GPU page or the mini window's VRAM row is visible |
| GPU power, temperature, clocks, usage, memory clock, throttle reasons, fan, P-state, GPU name | NVML: loads `System32\nvml.dll`, or `C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll` if that is missing (`src/Gpu.cs`, `Nvml`) | While "GPU power and temperature (NVML)" is on (on by default) and the window or the mini window is visible |
| CPU package / per-core power | Performance counters `Energy Meter` (`src/Power.cs`) | While "CPU power and battery" is on and the window or the mini window is visible |
| Battery: whether there is one, plugged in or not, charging / discharging, charge level, power | `CallNtPowerInformation(SystemBatteryState)` (`src/Power.cs`) | Same as above |
| CPU temperature, usage, clock, per-core data, core topology | Performance counters `Thermal Zone Information`, `Processor Information`; `GetLogicalProcessorInformation` (`src/Thermal.cs`) | While "CPU temperature · usage · clock" is on and the window or the mini window is visible |
| CPU model, base clock | Registry `HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0` (`src/MainForm.PerfPage.cs`) | Once at startup |
| System / board maker name (to tell whether it is an ASUS machine) | `SystemManufacturer`, `BaseBoardManufacturer` under registry `HKLM\HARDWARE\DESCRIPTION\System\BIOS` (`src/Thermal.cs`, `AsusFans.IsAsusBoard`) | Once, before the first fan reading, while "Fan speed (ASUS board interface)" is on |
| Fan speed | WMI `root\wmi`, `AsusAtkWmi_WMNB`; only the status query method `DSTS` is called, **never a method that sets anything** (`src/Thermal.cs`, `AsusFans`, `AsusWmi`). On machines whose maker isn't ASUS this interface is never touched | Only on ASUS machines, **running as administrator**, with "Fan speed (ASUS board interface)" on and the window or the mini window visible |
| Disk read / write rate, disk busy time; network send / receive rate and **network adapter names** | Performance counters `PhysicalDisk` (`_Total`), `Network Interface` (`src/IoStats.cs`) | Only while the Overview's I/O card or the mini window needs disk / network figures |
| Uptime | `GetTickCount64` (`src/IoStats.cs`) | While the window or the mini window is visible |
| Each app's GPU preference | Registry `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` (`src/GpuPref.cs`) | When the GPU page refreshes |
| Promus's own settings and update record | `Promus.ini`, `update.txt` (`src/Core.cs`, `src/Update.cs`) | At startup |

The two process tables taken with "Snapshots…" live only in memory and are gone when you close that window (`src/Snapshots.cs`).

## Files it writes

All in `%APPDATA%\Promus\` (portable edition: `data\` next to `Promus.exe`; if the environment variable `PROMUS_HOME` is set, the folder it points to) (`src/AppInfo.cs`, `AppPaths`):

| File | Contents |
|---|---|
| `Promus.ini` | All settings; your **rules (process name + settings), protected list, game list, keep-on-dGPU list (all of these are process names)**; mini window position and size; order, size and visibility of the Overview cards. Written when you change a setting (`src/Core.cs`, `Config.Save`) |
| `logs\Promus.log` | Activity log: startup information (version, administrator or not, number of logical cores), cleanup results, hotkey registration results, errors, and **entries with process names and PIDs**: rules applied and rule trims, actions you took on the Processes page, runaway background process alerts, and processes named in commit charge alerts. Renamed to `Promus.log.old` once it passes 2 MB; only these two files are kept (`src/Core.cs`, `Log`) |
| `gpu-pref-backups\*.reg` | An undo file written before every GPU-preference change: the registry key, the **full path of the program being changed** and its previous value. Only the latest 60 are kept (`src/GpuPref.cs`, `WriteUndoFile`) |
| `update.txt` | Whether automatic checks are on, whether reminders are off, when you were last reminded, the latest known version number and page URL, which version a notification was already shown for, and the time of the last check (`src/Update.cs`, `UpdateState.Save`) |
| `selftest.txt` | Written only when `--selftest` runs without an output file name (`src/SelfTest.cs`) |

**These files contain the process names and program paths of your computer and stay on it. When you report a problem, don't paste `logs\`, `Promus.ini` or the undo files as they are.** To remove them: delete the whole `%APPDATA%\Promus` folder (the uninstaller can do this for you).

Screenshot runs, performance tests and the UI self-test (`--shots=`, `--perf=`, `--guitest=`) write neither settings nor logs (`src/Program.cs`). Demo mode doesn't write `update.txt` or undo files; its settings and log go to the temporary folder `%TEMP%\Promus-demo` (or `Promus-demo` under `PROMUS_HOME` if that is set), so your real data is not touched (`src/Program.cs`, `src/Update.cs`, `src/Demo.cs`).

## What it changes on the system

All of this happens only when you act (the auto policy is off by default; there are no rules by default). What each change does and how to undo it: see *What it does to your system* in [README.md](README.md#what-it-does-to-your-system).

| What | When | Source |
|---|---|---|
| System memory lists: clear the standby list, write back the modified page list, empty all process working sets (`NtSetSystemInformation`); shrink the system file cache (`SetSystemFileCacheSize`) | You run a cleanup; or the auto policy | `src/Cleaner.cs` |
| Other processes: trim the working set, set a working-set limit, memory / CPU / I/O priority, Efficiency mode, CPU affinity, end the process | Your actions on the Processes page; rules you saved; trimming during cleanup | `src/ProcCtl.cs`, `src/Policy.cs` |
| Registry `HKCU\Software\Microsoft\DirectX\UserGpuPreferences`: the value name is the program's full path; **only the `GpuPreference` part of the value is changed**, other parts of the same entry are kept as they are; the global setting `DirectXUserGlobalSettings` is never touched | Your actions on the GPU page | `src/GpuPref.cs` |
| Scheduled task `Promus-Autostart`: runs `Promus.exe --tray` when the current user signs in. If Promus's folder can be modified without administrator rights (the default install location, the portable edition), the task runs it without administrator rights (with `--no-elevate`); only in a protected location (such as `C:\Program Files`) does it run with highest privileges. Creating the task writes a temporary XML file to `C:\Windows\Temp`, which is deleted right after | You tick start at sign-in (needs administrator rights); unticking deletes it | `src/Program.cs`, `Startup` |
| Privileges of its own process: when running as administrator it enables `SeDebugPrivilege`, `SeProfileSingleProcessPrivilege`, `SeIncreaseQuotaPrivilege` | At startup | `src/Native.cs`, `Sys.Init` |

The self-tests temporarily write the test-only registry keys `HKCU\Software\PromusSelfTest` (`--selftest`) and `HKCU\Software\PromusGuiTest` (`--guitest=`), delete them afterwards, and never touch the real GPU preferences (`src/SelfTestGpu.cs`, `src/MainForm.cs`).

## What the installer writes

Installing needs no administrator rights and writes only to per-user locations (`installer/Installer.cs`):

- The install folder (default `%LOCALAPPDATA%\Programs\Promus`): `Promus.exe`, `LICENSE`, `NOTICE`, the readme (`README.md`; `README.zh-CN.md` in the Chinese edition), `PRIVACY.md`, and a copy of the installer itself, `Promus-Setup.exe` (used for uninstalling).
- A Start menu shortcut (ticked by default) and a desktop shortcut (not ticked by default).
- Registry `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Promus`: name, version, publisher, install location, icon, project URL and uninstall commands, so that Promus appears in Windows *Settings → Apps*.
- Uninstalling removes all of the above; asks whether to delete the data folder (`%APPDATA%\Promus`, or `data\` for a portable copy); and tries to delete the scheduled task `Promus-Autostart` (without administrator rights this may fail; it then tells you how to delete it by hand). GPU preferences are Windows settings and are not undone by uninstalling.

## Other programs it starts

- `Promus.exe` itself (restarted as administrator, which shows a UAC prompt): at startup, or when you click "● Restricted mode · click to elevate" (`src/Program.cs`, `Relaunch`).
- `schtasks.exe`: turning start at sign-in on / off (`src/Program.cs`); querying and deleting the scheduled task when uninstalling (`installer/Installer.cs`).
- `explorer.exe`: "Open data folder", and "Open file location" in the GPU page's right-click menu.
- `notepad.exe`: "Open log file".
- Your default browser: see the last row of the *Network* table above.
- When uninstalling, `cmd.exe` deletes the install folder after a few seconds (the uninstaller runs from that folder and can't delete itself).

## Other

- Clipboard: only "Copy path" in the GPU page's right-click menu writes to the clipboard.
- Notifications (tray balloons): auto cleanup finished (available memory before and after), commit charge alert (naming the processes with the highest commit), runaway background process (process name and PID), new version available, and "Promus is still running in the background" after you close the window. All of them are local notifications.
- Single instance: a mutex and an event named after a hash of the data folder path stop two copies of Promus from using the same data at once (`src/Program.cs`).
