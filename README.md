# Promus

**English** · [中文](README.zh-CN.md)

**A memory monitor for Windows, with cleanup graded by memory pressure.** Promus first tells you whether memory is actually tight. Most of the time there is nothing to clean; when memory really is short, it acts in steps that match the pressure, and every step says what it does and what it costs.

> Promus is an independent personal open-source project. It is not affiliated with or endorsed by Microsoft, NVIDIA or ASUS. See [NOTICE](NOTICE).

![Promus Overview, Ink theme](en/docs/screenshots/hero.png)

*All screenshots come from demo mode (`--demo`) and show made-up data. They show the English edition; the Chinese edition has the same layout.*

| Overview · Paper | Processes |
|:---:|:---:|
| <img src="en/docs/screenshots/paper.png" alt="Overview page, Paper theme" width="400"> | <img src="en/docs/screenshots/processes.png" alt="Processes page" width="400"> |
| **GPU** | **Settings** |
| <img src="en/docs/screenshots/gpu.png" alt="GPU page" width="400"> | <img src="en/docs/screenshots/settings.png" alt="Settings page" width="400"> |

The mini window's four forms (Panel · Mini panel · Island · Bubble):

<img src="en/docs/screenshots/mini-forms.gif" alt="The four forms of the mini window, one after another" width="420">

## First, a fact: memory cleaning usually doesn't help

Windows uses memory that would otherwise sit idle to cache files and programs (the *standby list*); reading them from there is far faster than from disk. So a low *free* figure is normal; whether you have enough memory depends on *available* memory. Cleaning while memory is plentiful only makes the next things you do slower, and trimmed processes have to write their changed pages to the page file, which means a burst of disk writes.

What Promus does about it:

- **It monitors first.** Memory pressure has four levels, based on available physical memory: Plenty / Normal / Tight / Critical. The sentence at the top of the Overview tells you whether you need to act.
- **No cleaning in normal times.** When memory is plentiful, "Smart clean" only clears low-priority cache pages (almost no side effects) and trims no process.
- **It escalates only under real pressure:** Normal → Gentle, Tight → Standard, Critical → Deep. Every action is labelled with its risk, and you get a before/after comparison when it finishes.
- **It tells you when cleaning can't help:** commit charge (memory promised to programs) close to its limit, drivers using a lot of kernel memory, a program leaking memory. Clearing caches does nothing for these; the diagnosis tells you which program to close, or that the page file should be larger.
- **The auto policy is off by default.** When you turn it on, it only acts after available memory has stayed below the trigger line for a while, waits out a cooldown between runs, and holds off while a full-screen program or a game is in the foreground.

Cleaning **helps** when available memory really is low, when the system keeps paging from disk (that is when things stutter), or when big idle programs in the background hold memory that the foreground program needs.
Cleaning **does not help** when memory is plentiful, when commit charge is high but physical memory is fine, or when memory is taken by a driver or a leaking program (it comes straight back).

## Features

- **Overview**: a one-line verdict, plus 11 cards you can drag, resize and hide: current status, memory map, VRAM ranking, usage / commit / standby trend, paging, power, diagnosis and advice, temperature / power / fans, biggest processes, system summary, disk and network.
- **Diagnosis**: explains what you see and whether cleaning makes sense. Commit-charge risk takes into account whether the page file can grow; it names processes that look like they leak memory or handles, or keep a core busy in the background.
- **Cleanup**: 6 actions ordered from cheapest to costliest, three presets (Gentle / Standard / Deep), or your own selection.
- **Processes**: working set, private bytes, commit, growth rate, page faults, CPU, handles and VRAM for each process. You can change memory priority, CPU priority, Efficiency mode, I/O priority, CPU affinity and a working-set limit; trim, demote or end a process; and save the settings as a rule that applies by process name. "Snapshots…" shows what grew between before and after something you did.
- **GPU**: the per-app graphics preference from Windows settings ("Power saving", "High performance", "Let Windows decide") for all apps in one list, with bulk changes; an undo file is saved before every change.
- **Performance**: CPU / GPU / fan charts and readings; per-core usage, clock and power.
- **Mini window**: a small always-on-top window; drag its edges to change between four forms. It fades out and lets clicks through while a full-screen program or game is running.
- **Tray**: the number on the icon is memory usage in percent; it turns orange when memory is tight and red when critical.
- **Monitoring**: each reading can be switched off or given its own interval; unticked items are not read at all.
- Paper and Ink color themes.

Where every button and setting is, and what the defaults are: see [en/docs/USAGE.md](en/docs/USAGE.md).

## What it does to your system

| Action | When | Default | Undo |
|---|---|---|---|
| Clear system memory lists (standby list, modified page list, system file cache) | You click "Smart clean" or use the cleanup menu; or the auto policy | Auto policy off, so this never happens by itself | Not needed: Windows only drops cache and writes changed pages back to disk; no data is lost. The cost is more disk reads for a while. Needs administrator rights |
| Trim process working sets | "Trim idle background processes", "Empty all process working sets"; "Trim now" and "Demote to background" on the Processes page; "Trim above" in rules | Never by itself (there are no default rules) | Not needed: the pages stay in memory and come back when the program uses them. Causes disk writes; "Empty all process working sets" can freeze things for a second or two and asks for confirmation first. "Trim idle background processes" and the auto policy also trim idle system services (rules do not); a large trimmed service (a database, the vmmem process of a VM / WSL) is slower for a while afterwards. Put programs you want left alone on the protected list |
| Change CPU / memory / I/O priority, Efficiency mode, CPU affinity, working-set limit | "Apply settings" and "Demote to background" on the Processes page; rules you saved | None | "Restore defaults" on the Processes page; also reset when the process restarts. A rule is applied again each time the process starts, until you delete the rule |
| End a process | "End process" on the Processes page, after a confirmation | None | Cannot be undone; unsaved data in that process is lost |
| Write GPU preferences (registry `HKCU\Software\Microsoft\DirectX\UserGpuPreferences`) | Buttons, double-click and right-click menu on the GPU page | None | "Undo last change" (during the current run); or double-click a `.reg` undo file in `gpu-pref-backups\`; or change it back in Windows settings |
| Startup scheduled task `Promus-Autostart` | You tick "Start automatically after sign-in (highest privileges, scheduled task; elevate first)" in Settings | Off | Unticking deletes it; uninstalling deletes it too (asking for administrator rights once if needed), see [Uninstall](#uninstall). **If Promus sits in a folder that programs without administrator rights can modify (the default install location, the portable edition), the task starts it without administrator rights**; see [Administrator rights](#administrator-rights) |

Built-in protection: any change to, or ending of, critical system processes (System, csrss, lsass, winlogon, dwm and others) is refused. UI processes such as explorer, the foreground process, and programs on the game list or your protected list are never trimmed automatically.

## Administrator rights

- Promus asks for administrator rights (UAC) once at startup. System-wide cleaning, adjusting processes that run as administrator or SYSTEM, reading ASUS fan speeds, and creating / deleting the startup task all need them. When elevated, Promus enables `SeDebugPrivilege`, `SeProfileSingleProcessPrivilege` and `SeIncreaseQuotaPrivilege`, privileges that administrators already hold.
- If you answer *No* in UAC, Promus still runs, in **restricted mode**; the top bar shows "● Restricted mode · click to elevate". Monitoring, diagnosis, the GPU page, and adjusting or trimming processes you are allowed to open all work as usual. Not available: system-wide cleaning (shown as "Needs administrator rights" and skipped), fan readings, start at sign-in, changing system processes and programs running as administrator, and reading the path of some system processes.
- In restricted mode with plenty of memory, "Smart clean" does nothing at all: its only action needs administrator rights.
- **Start at sign-in and administrator rights**: starting with highest privileges at sign-in means this exe gets administrator rights at every sign-in without a UAC prompt. If Promus's folder can be modified without administrator rights (the default install location `%LOCALAPPDATA%\Programs\Promus`, wherever you unzipped the portable edition), any program running as you could replace it and use it to get administrator rights silently. So in that case the startup task Promus creates **starts it without administrator rights** (restricted mode; elevate from the top bar when needed), and the status bar says so when you tick the box. If you want administrator rights at sign-in, run the installer as administrator with `/D="C:\Program Files\Promus"` to install into a protected location, then tick the box.
- To stop the UAC prompt at every start: Settings → General → untick "Ask for administrator rights at startup (recommended)", and click the label in the top bar when you need to elevate. For a single run you can also start `Promus.exe --no-elevate`.

## Hardware support

| Reading | Source | Requires |
|---|---|---|
| Memory, commit, paging, process table | Windows performance counters, `NtQuerySystemInformation` | Any Windows 10 / 11 |
| VRAM total / used, per-app VRAM | The system's GPU counters (the same source as Task Manager) | A display driver that provides these counters |
| CPU power | The Windows *Energy Meter* performance counters | The system provides these counters |
| GPU power, temperature, clock | NVML (`nvml.dll`), which comes with the NVIDIA driver | NVIDIA GPU and driver |
| CPU temperature | ACPI thermal zone counters | Firmware that exposes thermal zones |
| Fan speed | The ACPI WMI interface of ASUS boards / laptops (read-only queries) | ASUS machine + administrator rights |
| System power | Battery discharge rate | A laptop, running on battery |

Without the hardware, that line is hidden in the compact card and the mini window, and the HARDWARE card and the Performance page show "—" or "unavailable" with the reason. No error dialogs.

Also worth knowing: what the ACPI thermal zone measures on other machines depends on the firmware and has not been checked; the temperature color thresholds (CPU orange at 90 °C, red at 98 °C) were chosen for the author's CPU; the fan-speed conversion (low 16 bits of the raw value × 100) follows the convention of the Linux asus-wmi driver and has not been verified bit by bit. The fan details on the Performance page show the raw readings.

## Test coverage (honest version)

- **Used long-term on one machine only, the author's**: Windows 11, AMD Ryzen CPU, NVIDIA discrete GPU, ASUS laptop. The author uses the Chinese UI day to day; the English UI is a translation of it. If an English label is cut off or reads oddly, please open an issue.
- **Not tested**: Windows 10; Intel CPUs; AMD / Intel graphics cards, and machines with integrated graphics only; non-ASUS machines; desktops; real 125% / 150% scaled screens; multiple monitors (Promus is *system DPI aware*, so Windows stretches it on a secondary monitor whose scale factor differs from the main one, and it looks a bit blurry).
- **Not fully exercised end to end yet**: on the GPU page, *set Power saving → restart that program → it really runs on the integrated GPU*; the conversion of *system / other* power on battery; drag operations (dragging cards, dragging the mini window's edges, long-press dragging) were verified with simulated press → move → release sequences.

## Download and install

64-bit Windows 10 / 11 only. Promus uses the .NET Framework 4 that comes with Windows; there is no runtime to install (the author has only used it on Windows 11).

Download from [Releases](https://github.com/jly782676356-byte/Promus/releases). Each release has an English and a Chinese edition of the same program; the file name ends in `-en` or `-zh`:

- `Promus-Setup-0.1.0-en.exe` (English UI) / `Promus-Setup-0.1.0-zh.exe` (Chinese UI): the installer. Double-click to install; **no administrator rights needed**. It installs to `%LOCALAPPDATA%\Programs\Promus`, with optional Start menu / desktop shortcuts.
- `Promus-0.1.0-portable-en.zip` / `Promus-0.1.0-portable-zh.zip`: the portable edition. Unzip and run; the `portable.txt` inside makes Promus keep its settings and logs in a `data\` folder next to the program.
- `SHA256SUMS-en.txt` / `SHA256SUMS-zh.txt`: checksums of the files above.

Silent install: `Promus-Setup-0.1.0-en.exe /S [/D=folder] [/nostartmenu] [/desktop] [/nolaunch]` (the same switches for the `-zh` installer).

> **About *unknown publisher* and antivirus software**: the installer and the program are **not code-signed** (a personal project, no certificate bought), so SmartScreen may say *Windows protected your PC*. Promus also asks for administrator rights at startup, trims and ends other processes, and calls `NtSetSystemInformation` to clear system memory lists. Some malware does these things too, so **antivirus software may flag or block Promus**. All of the source code is public: you can read it, build it yourself, or check the SHA-256 of the download:
>
> ```powershell
> certutil -hashfile Promus-Setup-0.1.0-en.exe SHA256
> ```
>
> The output should match this file's line in `SHA256SUMS-en.txt` (or `SHA256SUMS-zh.txt` for the Chinese edition) on the Release page. If in doubt, don't install it.

### Build from source

The Chinese edition is built from the repository root, the English edition from `en\`:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1      # Chinese edition, output in dist\
powershell -ExecutionPolicy Bypass -File en\build.ps1   # English edition, output in en\dist\
```

Each build produces `Promus.exe`, the installer and the portable zip. All you need is the `csc.exe` that comes with Windows; no Visual Studio, no third-party dependencies. The English tree in `en\` is generated from the Chinese source at the root; [en/CONTRIBUTING.md](en/CONTRIBUTING.md) explains how changes flow, the code conventions and how to test. Version history: [en/CHANGELOG.md](en/CHANGELOG.md).

## Data folder

`%APPDATA%\Promus\` (portable edition: `data\` next to the program):

| File | Contents |
|---|---|
| `Promus.ini` | Settings, rules, protected list, game list, keep-on-dGPU list (**contains process names**) |
| `logs\Promus.log` | Activity log; renamed to `Promus.log.old` once it passes 2 MB (**contains process names**) |
| `gpu-pref-backups\` | GPU-preference undo files (`.reg`, **contain full program paths**); the latest 60 are kept |
| `update.txt` | Update-check record |

All of it stays on your computer. Don't paste these files into an issue as they are. What Promus reads, what it writes and when it goes online is listed item by item in [en/PRIVACY.md](en/PRIVACY.md).

## Update check

- **Off by default; Promus normally never goes online.**
- While it is off, Promus asks you locally every 30 days: "Check for a new version?". The reminder itself makes no network request. It doesn't appear on first start (the 30 days count from then) and only appears while the main window is open. Three choices: "Check once", "Always check", "Don't remind me"; just closing it means it asks again in 30 days.
- Only when you choose to check (the first two choices, or "Check now" in Settings) does Promus send **one** request to the GitHub API, carrying only the User-Agent `Promus/<version>` and none of your data.
- With automatic checks on: one check about 20 seconds after startup, then at most once a day.
- When there is a new version, a small red dot appears next to the PROMUS title. Click it to open "Updates & support" in Settings, then "Open release page" to open the Release page in your browser. **Nothing is downloaded or installed automatically.**
- Where to change it: the "Updates & support" card in Settings → General. Setting the environment variable `PROMUS_NO_UPDATE_CHECK=1` turns it off completely (no reminder either).

## Uninstall

- Uninstall Promus in Windows *Settings → Apps* (or run `Promus-Setup.exe /uninstall` in the install folder). This closes the program, removes the program files, the shortcuts and the entry in *Apps*, and asks whether to delete your data too (kept by default). Deleting data removes only files Promus itself wrote (`Promus.ini`, `update.txt`, the logs in `logs\`, the `.reg` files in `gpu-pref-backups\`), and a folder only once it is empty; nothing is deleted recursively. Silent uninstall: `Promus-Setup.exe /uninstall /S [/purge]`, where `/purge` also deletes the data. If Promus is still running as administrator, the uninstaller can't close it: it asks you to exit from the tray first and deletes nothing.
- **GPU preferences are not undone**: they are Windows' own settings and stay after uninstalling. To restore them, **before uninstalling** click "Reset all Power saving apps to default" on the GPU page; or double-click the undo files in `gpu-pref-backups\` (before you choose to delete the data); or change them back one by one in Windows *Settings → System → Display → Graphics*.
- **Startup task**: if you turned on start at sign-in, the uninstaller deletes the scheduled task `Promus-Autostart`. The task was created as administrator, so an uninstaller without administrator rights may be unable to delete it; it then asks for administrator rights once. If you answer *No* in UAC, or uninstall silently, it tells you to run `schtasks /Delete /TN Promus-Autostart /F` in a Command Prompt opened as administrator, or to delete the task in Task Scheduler. The simplest way: untick the option in Settings before uninstalling (elevate first).
- **Changes to processes**: priority, Efficiency mode, CPU affinity and working-set limits belong to the process; they stay in effect after Promus exits or is uninstalled, until that process restarts.
- Portable edition: untick start at sign-in in Settings first, right-click the tray icon → "Exit", then delete the whole folder.

## FAQ

- **What is the number on the tray icon?** Physical memory usage in percent. Ink = normal, orange = tight, red = critical.
- **I closed the window but Promus is still running?** By default, closing the window minimizes Promus to the tray, where it keeps monitoring (you can change this in Settings). Right-click the tray icon → "Exit" to quit.
- **I clicked "Smart clean" and the result says "skipped"?** In restricted mode, system-wide cleaning needs administrator rights. Click "● Restricted mode · click to elevate" in the top bar.
- **Commit charge is high; why doesn't cleaning bring it down?** Commit charge is memory that programs have *reserved* from the system; clearing caches can't reduce it. Only closing the programs that commit the most (sort the Processes page by "Commit") or making the page file larger helps.
- **Fans show "Needs admin", "ASUS boards only" or "unavailable"?** Fan speed can only be read on ASUS machines with Promus running as administrator. If the firmware reports a maker other than ASUS, Promus never touches that interface.
- **GPU power / temperature shows "—"?** This needs an NVIDIA GPU and the `nvml.dll` that comes with its driver; or the reading was switched off in Settings → Monitoring.
- **Global hotkeys don't work?** Global hotkeys are **off by default**: tick "Enable global hotkeys (mini window / theme / Smart clean, also when minimized)" in Settings → General. They use Ctrl+Alt+letter. On many European keyboard layouts (Polish, Czech, German and others) Ctrl+Alt is the same as AltGr, so with hotkeys on you could no longer type characters such as ś, ć, [ or ] (and AltGr+S would run Smart clean). If you use such a layout, leave them off. Each function has a few candidate letters; if all of them are taken by other programs, that function is not registered. Settings shows the keys actually registered.
- **Does it affect games?** The auto policy is off by default; when on, it doesn't clean automatically while a full-screen program or a program on the game list is in the foreground. The mini window fades out and lets clicks through during full-screen programs and games.
- **Can I use it portably?** Put an empty file named `portable.txt` next to `Promus.exe`; settings and logs then go to the `data\` folder next to it.

## Privacy

No telemetry, nothing is uploaded. There is exactly one network feature, the update check, and it is off by default. Logs, settings and undo files contain process names and program paths and stay on your computer. Details in [en/PRIVACY.md](en/PRIVACY.md).

## Project status

A personal spare-time project with no promised response times. Issues and PRs are welcome; replies may be slow. When you report a problem, please include your Windows version, CPU / GPU model, whether it is an ASUS machine, and whether Promus was running as administrator or in restricted mode. Take screenshots with `Promus.exe --demo`.

<a name="donate"></a>

## Support the project

Promus is free and open source and has no paid features. Donating is entirely voluntary and unlocks nothing. If Promus is useful to you, you are welcome to support the author's work on it:

- **GitHub Sponsors** (one-time or monthly; the easiest option outside China): <https://github.com/sponsors/jly782676356-byte>
- **WeChat Pay / Alipay** (scan the code):

| WeChat Pay | Alipay |
|---|---|
| <img src="assets/donate/wx.jpg" alt="WeChat Pay QR code" width="220"> | <img src="assets/donate/zfb.jpg" alt="Alipay QR code" width="220"> |

In the program, "Donate…" in the "Updates & support" card (Settings → General) opens this section.

## License

[MIT](LICENSE). Trademark notes in [NOTICE](NOTICE).
