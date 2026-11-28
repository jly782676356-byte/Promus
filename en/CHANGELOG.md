# Changelog

> **中文：** [CHANGELOG.md](https://github.com/jly782676356-byte/Promus/blob/main/CHANGELOG.md)

## 0.1.0

First public release. Promus was originally called 内存管家 (*memory steward*) and went through 7 versions that only its author used; this release turns it into something other people can install, use and understand.

**Changes for the public release**

- **Renamed to Promus** (Latin: the steward who hands out supplies from the storeroom). The program name, window title, tray and scheduled task name (`Promus-Autostart`) all changed; the version number lives in one place only, `src/AppInfo.cs`.
- **Data moved**: settings, logs and GPU-preference undo files now live in `%APPDATA%\Promus\` (`Promus.ini`, `logs\`, `gpu-pref-backups\`), no longer next to the exe. **Portable mode**: with a `portable.txt` next to the exe, data goes to the `data\` folder next to it. The environment variable `PROMUS_HOME` can point somewhere else.
- Removed the private build's support for running several versions side by side: settings are no longer looked up by exe name, and an earlier version's settings are no longer read. The single-instance check is per data folder, so the installed copy, a portable copy and demo mode don't get in each other's way.
- **New demo mode** `--demo`: memory, processes, GPU, temperatures, fans and so on in the UI are all made up; cleanup and process actions only change the fake data; no administrator rights are requested and nothing goes online. `--demo-hw=full|noasus|nonvidia|nogpu|desktop` pretends to have different hardware, to check what the UI looks like when some hardware is missing. All screenshots in the README are made with it.
- **New update check, off by default**: the program normally never goes online. While the check is off, it asks locally every 30 days whether to check (the reminder itself makes no network request), with the choices "Check once", "Always check" and "Don't remind me". A check sends one request to the GitHub API carrying only the User-Agent. When a new version exists, a small red dot appears next to the PROMUS title; nothing is downloaded or installed automatically.
- **New installer and portable edition**: `Promus-Setup-0.1.0-en.exe` (installs to `%LOCALAPPDATA%\Programs\Promus`, needs no administrator rights, supports silent install, can be uninstalled from Windows *Settings → Apps*, and deals with the startup scheduled task on uninstall) and `Promus-0.1.0-portable-en.zip`. The Chinese-UI files end in `-zh`.
- **New "Updates & support" card in Settings → General**: automatic check switch, 30-day reminder switch, "Check now", "All releases", "Project page", "Donate…". Donating is entirely voluntary and unlocks no features.
- **Security hardening (security review before going public)**:
  - Start at sign-in: when Promus sits in a location that can be modified without administrator rights (the default install location, the portable edition), the startup task starts it without administrator rights, so another program can't replace the exe and use it to bypass UAC. It starts with highest privileges only when installed in a protected location such as `C:\Program Files`.
  - **Global hotkeys are off by default**: on many European keyboard layouts Ctrl+Alt is AltGr, and active hotkeys would swallow characters such as ś, ć, [ and ]. Turn them on in Settings if you want them.
  - Rules only apply to processes in the current sign-in session; system services and other users' processes are left alone.
  - "End process" checks once more, right before acting, that it is still the same process (the PID may have been reused), and blocks critical system processes again by their real image name; ending a process outside the current session shows an extra warning.
  - Saving a rule with a hard working-set limit asks for confirmation first.
  - GPU preferences: entries whose name or previous value contains a line break, or whose value is not a string, are left alone (an undo file couldn't restore them).
  - Deleting data on uninstall removes only files Promus itself wrote, with no recursive delete; the installer won't install into a folder that already holds other files; if Promus is running as administrator, the uninstaller asks you to exit it first and deletes nothing.
  - When running as administrator, web pages are opened through Explorer, so the browser doesn't inherit administrator rights; the update check only accepts pages of this project on GitHub.
  - If the settings file or the update record can't be read for a moment (locked by another program), Promus no longer overwrites your settings with the defaults.
  - The main window's minimum size is clipped to the screen's work area (small screens, 150% scaling).
- New public documents: `README.md` (with *What it does to your system*, hardware support and test coverage), `PRIVACY.md`, `docs/USAGE.md`, `CONTRIBUTING.md`, `NOTICE`; the same documents in Chinese.
- The build script `build.ps1` now produces the installer and the portable zip as well; `tools\make-release.ps1` collects the release files (installer, zip, SHA-256 checksums, release notes).
- English edition: the UI, code comments and documents translated from the Chinese original.

**Features** (carried over from the private versions)

- Overview: a one-line verdict + 11 cards you can drag, resize and hide.
- Memory pressure levels by available physical memory (Plenty / Normal / Tight / Critical); "Smart clean" picks a plan by pressure and trims no process while memory is plentiful.
- 6 cleanup actions, three presets (Gentle / Standard / Deep); the auto policy is off by default and has a hold time, a cooldown and game guard.
- Commit charge risk calibration: takes into account whether the page file can grow, free disk space and the growth rate; high commit charge only raises an alert, it doesn't trigger a cleanup.
- Diagnosis: suspected memory leaks, handle leaks, runaway background processes, high kernel pools, VRAM running full.
- Processes page: memory, CPU, handles and VRAM per process; priorities, Efficiency mode, I/O priority, CPU affinity, working-set limit; trim, demote, end; rules, protected list, game list; snapshot comparison.
- GPU page: per-app GPU preferences in one place, bulk switching, an undo file before every change.
- Performance page: CPU / GPU / fan charts; per-core usage, clock and power.
- Mini window: four forms (Panel / Mini panel / Island / Bubble), changed by dragging the edges; fades out and lets clicks through in full-screen programs / games.
- Monitoring: every reading can be switched off or given its own interval; three one-click presets (Real-time / Balanced / Light).
- Paper and Ink color themes; global hotkeys (off by default); memory usage on the tray icon.

**Known limitations**

- Used long-term only on the author's one machine (Windows 11, AMD Ryzen, NVIDIA discrete GPU, ASUS laptop), with the Chinese UI. Untested hardware and setups are listed in the README section *Test coverage*.
- Not code-signed: SmartScreen may block it and antivirus software may flag it.
- Fan speed can only be read on ASUS machines with administrator rights, and its conversion has not been verified bit by bit; GPU power and temperature are NVIDIA-only (NVML).
