# Promus user guide (0.1.0)

> **中文：** [docs/USAGE.md](https://github.com/jly782676356-byte/Promus/blob/main/docs/USAGE.md)

Read [First, a fact](../README.md#first-a-fact-memory-cleaning-usually-doesnt-help) and [What it does to your system](../README.md#what-it-does-to-your-system) in the README first. This guide goes through the UI: where each button and setting is and what its default is. The last sections list the detection rules and their values.

In this guide, text in double quotes is a label exactly as it appears in the English UI.

## Contents

- [Startup and restricted mode](#startup-and-restricted-mode)
- [Top bar](#top-bar)
- [Overview](#overview)
  - [Cleanup and auto policy (detail page)](#cleanup-and-auto-policy-detail-page)
  - [Performance (detail page)](#performance-detail-page)
- [Processes page](#processes-page)
- [GPU page](#gpu-page)
- [Settings](#settings)
- [Mini window](#mini-window)
- [Tray](#tray)
- [Keyboard shortcuts](#keyboard-shortcuts)
- [Command-line options](#command-line-options)
- [Detection rules and defaults](#detection-rules-and-defaults)
- [Settings file Promus.ini](#settings-file-promusini)

## Startup and restricted mode

- Double-click `Promus.exe` (or Promus in the Start menu). By default a UAC prompt asks once for administrator rights.
- Answer *Yes*: the top bar shows "Administrator rights" at the right, and everything is available.
- Answer *No*: Promus runs in restricted mode, and the top bar shows "● Restricted mode · click to elevate" in orange. Click it at any time to elevate (another UAC prompt). Not available in restricted mode: system-wide cleaning (standby list, modified page list, file cache, emptying all working sets), fan speed, start at sign-in, and changing processes that run as administrator or SYSTEM.
- One copy at a time: only one Promus can run per data folder; starting it again brings the window of the running one to the front.
- Closing the window = minimizing to the tray, where Promus keeps monitoring (the first time in each run, a tray balloon says "Promus is still running in the background"). Right-click the tray icon → "Exit" to quit.

## Top bar

From left to right:

- **PROMUS**: the program name. When a new version is available, a **small red dot** appears to its right; click it to go to Settings → General → "Updates & support".
- The tabs "Overview", "Processes", "GPU", "Settings" (`Ctrl+1` to `Ctrl+4`).
- "Desktop mode" / "Full-screen/game" (followed by the name of the foreground program): whether the foreground program is full-screen or on the game list. The auto policy's game guard and the mini window's fading both go by this.
- "Administrator rights" / "● Restricted mode · click to elevate".
- Half-filled circle button: switches between Paper and Ink (`Ctrl+B`).
- Window-in-window button: turns the mini window on / off (`Ctrl+M`).
- "Smart clean": picks a plan from the current memory pressure (see [Which plan Smart clean picks](#which-plan-smart-clean-picks)). Shows "Cleaning…" while it runs.
- "▾":
  - "Gentle cleanup · trim background apps, clear low-priority cache"
  - "Standard cleanup · plus file cache and modified pages"
  - "Deep cleanup · also clear the entire standby list…" (asks for confirmation first)
  - "Pick cleanup items, see the last result…": opens the "Cleanup & auto policy" detail page
  - "Auto policy (clean up automatically when memory runs low)": turns the auto policy on / off

The status bar at the bottom: on the left the result of the latest action, on the right the total number of processes / threads / handles and the sampling interval.

## Overview

### One-line verdict

The top line states the one thing that matters most, with a button next to it that deals with it directly. If nothing is wrong it says "All good", and the second line gives a few key numbers (memory, CPU, VRAM, commit). In order of priority:

1. Memory critical (red) → "Smart clean"
2. Commit charge close to the limit (red; ≥ 90% of the limit and still dangerous after calibration) → "View processes" (the Processes page sorted by "Commit")
3. Memory tight (orange) → "Smart clean"
4. Commit charge high (orange) → "View processes"
5. Suspected memory leak → "View processes" (sorted by "Growth/min")
6. Heavy paging (hard faults ≥ 300 pages/s and available memory < 30%) → "Smart clean"
7. VRAM almost full (≥ 90%) → "View GPU"
8. CPU / GPU running hot → "View hardware" (the Performance detail page)
9. Just cleaned (within 20 seconds): available memory before and after
10. "All good"

If several apply, only the first is shown, and the second line ends with the number of others, for example "+2 more alerts". If the verdict is "All good" but the DIAGNOSIS card has items that need attention, the second line ends with, for example, "diagnosis has 3 notes".

"Edit layout" on the right is described below.

### Cards

The Overview consists of 11 cards, all shown by default:

| Card | Contents | Top-right link |
|---|---|---|
| POWER | CPU (solid line) and GPU (dashed) power; on battery, a third line for the whole system (dotted). Moments without a reading leave a gap instead of being drawn as 0 | "Details ›" → Performance |
| NOW | The compact card: memory / commit as a ruler or a ring, then, as far as the window height allows, paging, VRAM, power, temperature, CPU, processes, disk & network, system, trend sparkline (the same component as the mini window's Panel; the order is set in Settings) | |
| HARDWARE | CPU / GPU temperature, power and clock, CPU / GPU fans, plus two temperature charts | "Details ›" → Performance |
| MEMORY MAP | In use / modified / standby (cache) / free; the fill level is the share of physical memory | |
| VRAM | Used / total + the top 5 apps (same names merged); "iGPU also uses" in the title is memory used on other display adapters | "GPU page ›" |
| SYSTEM | Uptime, processes / threads / handles, committed / limit, compressed memory, system cache, page file usage, kernel paged / non-paged pool, power source / battery | |
| TREND | Physical memory used (solid), committed (dashed), standby cache (dotted), up to about 15 minutes | |
| DIAGNOSIS | Text diagnosis: whether to clean, commit risk, leaks, handles, kernel pools, VRAM, runaway background processes; the last line is the result of the latest cleanup | "Cleanup options ›" → Cleanup & auto policy |
| PAGING | Hard faults (pages/s): how fast the system reads data back in from disk; this is the memory pressure that actually makes things stutter | |
| TOP | The top processes by memory (working set) on the left and by CPU on the right; same-name processes merged into one row | "All processes ›" → Processes page |
| I/O | Disk read / write / busy time, download / upload of the busiest network adapter, plus a chart | |

Hover over a chart to get a crosshair and values. **Hidden cards are not updated, and data that only they need is not read** (for example, hiding I/O stops the disk and network counters from being read), so hide cards to save resources.

### Changing the layout

- Click "Edit layout": each card turns into a draggable picture with a dashed border, an × in the top-right corner and a resize handle in the bottom-right corner.
  - Drag a card to move it; the other cards make room as you drag; dragging to the top or bottom edge of the window scrolls.
  - Drag the bottom-right corner: one column width to the right makes the card span 2 columns (up to 4 when there are enough columns); dragging down changes its height.
  - Click × to hide the card. "Add block ▾" lists the hidden cards; click one to bring it back.
  - Click "Done" or press `Esc` to finish.
- Outside edit mode, press and hold any card for about half a second to pick it up directly and drop it wherever you like.
- Right-click any card: "Edit layout (drag to move · drag bottom-right corner to resize)", a list of cards to tick ("Blocks to show"), and "Show all".
- The cards are arranged in 1 to 4 columns depending on the window width (at 100% scaling: narrower than 860 = one column, < 1420 = two, < 1900 = three, wider = four). Order, widths, heights and hidden cards are saved in `Promus.ini` (`ovorder` / `ovsize` / `ovhide`); delete those lines to go back to the defaults.

### Cleanup and auto policy (detail page)

Open it with "▾" → "Pick cleanup items, see the last result…", or with "Cleanup options ›" on the DIAGNOSIS card. The top bar then shows "← Overview"; `Esc` also goes back.

**ACTIONS (top left)**: 6 actions, cheapest first, each with a risk tag on the right:

| Action | Risk tag | What it does | Needs administrator rights |
|---|---|---|---|
| "Trim idle background processes" | Low | Gives the rarely used pages of big idle processes back to the system (never the foreground process, games or protected processes). The pages stay on the standby list, so using them again costs little | No (but it can only trim processes you are allowed to open) |
| "Clear low-priority standby list" | Low | Drops only the lowest-priority cache pages (prefetched data that will probably never be used); almost no side effects | Yes |
| "Clear system file cache" | Low+ | Shrinks the working set of the system file cache; its pages move to the standby list | Yes |
| "Write back modified page list" | Med | Writes changed pages that are not on disk yet back to disk so they can be reclaimed; causes a burst of disk writes | Yes |
| "Clear entire standby list" | Med+ | Drops all cache pages. The numbers look better, but files and programs then have to be read from disk again, so things are slower for a while | Yes |
| "Empty all process working sets" | High | Trims every process, including the programs you are using; they then page back in all at once, which can freeze things for a second or two. Skipped while a full-screen program / game is in the foreground | Yes |

- The "Gentle", "Standard" and "Deep" buttons only tick the matching actions; "Run selected now" runs them. If "Clear entire standby list" or "Empty all process working sets" is ticked, a "Confirm costly actions" dialog comes first.
- Whatever order you tick them in, they always run in the same order: trim first, then write back, then drop caches.
- Without administrator rights, the actions that need them show "Needs administrator rights" and are skipped.

**RESULT (bottom left)**: the result of the latest cleanup. "Available", "In use", "Standby (cache)", "Modified", "Free" and "Committed" before and after, and the change (changes under 64 MB are not colored; that much is normal system noise); below that, success / skipped / failed and the time taken for each action. After a trim the modified list may grow: those are trimmed dirty pages being written to the page file, and they become available memory once written.

**AUTO (right)**:

| Setting | Default | Notes |
|---|---|---|
| "Enable auto policy (off by default)" | Off | The line below shows the current state (off / watching / how many seconds the condition has held / cooling down / held off by game guard) |
| "Available memory below" N "% → clean up" | 10 | 1–60 |
| "Committed above" N "% of limit → alert only" | 85 | 50–99. Cleaning can't fix high commit charge, so it only alerts |
| "Condition must last" N "s (filters brief spikes)" | 15 | 3–600 |
| "Gap between cleanups ≥" N "s (cooldown)" | 300 | 30–7200 |
| "Auto cleanup level" | Gentle | Gentle / Standard / Deep |
| "Trim only working sets ≥" N "MB (idle processes only)" | 100 | 10–8192. Manual cleanups use the same threshold for trimming |
| "Trim budget per run" N "MB (avoids write bursts)" | 2048 | 128–65536. At most this much working set is trimmed per run; processes beyond it are left alone this time |
| "Game guard: no auto cleanup in full-screen apps/games" | On | Even when memory is critical, only the Gentle plan runs |
| "Tray notification on auto cleanup / alerts" | On | Auto cleanup finished, commit charge alerts and runaway background processes are all shown as tray balloons |

### Performance (detail page)

Open it with "Details ›" on the HARDWARE or POWER card. Three device cards on the left (CPU / GPU / Fans); click one to show it on the right:

- **CPU**: a chart of "Usage", "Temp", "Power" or "Clock"; values for usage, average clock, temperature (the hottest thermal zone), package power, core / non-core power, busiest core, processes / threads / handles, base clock, cores / threads, and each thermal zone's temperature. Below that, per-core tiles: one tile per physical core (with its hyper-threads); fill level = usage, bottom left = actual clock, bottom right = that core's power. Windows only provides a thermal-zone temperature for the whole chip, so there are no per-core temperatures, and Promus doesn't estimate them from other numbers.
- **GPU**: a chart of "Usage", "Temp", "Power", "Clock" or "VRAM"; values for temperature (with the slowdown threshold), power (with the limit), core / memory clock, VRAM, P-state, throttle reasons (decoded from NVML's flags; orange when a power limit, thermal slowdown and the like show up), fan. Needs NVIDIA's NVML; without it only the VRAM readings remain, and the reason is shown below. On laptops the GPU fan is usually controlled by the motherboard, and NVML can't read it.
- **Fans**: speed chart and values for the CPU / GPU / middle fan, plus the three raw readings. Only readable on ASUS machines running Promus as administrator; otherwise the reason is shown. Speed = low 16 bits of the raw value × 100 (the convention of the Linux asus-wmi driver, not verified bit by bit); if a number looks wrong, compare it with the raw reading.

## Processes page

**PROCESSES (left)**: all processes. Click a column header to sort (click again to reverse).

- Filters: "Search" (process name or PID), "Working set ≥" N MB (default 20), "Leaks only". At the top right: shown / total, and the number of suspected leaks.
- Columns: "Process", "PID", "Working set", "Private", "Commit", "Growth/min" (linear trend of private commit, MB per minute), "Faults/s", "CPU%" (share of the whole CPU), "Handles", "Handles/min", "VRAM" (this process's VRAM on the dedicated GPU), "Status". Memory is in MB.
- The small cup before a name = share of physical memory (on a square-root scale, so small processes stay visible).
- The status column shows: foreground; suspected leak; handle leak / too many handles; how long it has kept a core busy (a whole core for more than 5 minutes); how much private commit grew in 60 seconds (when ≥ 512 MB); compressed memory / system critical / protected / UI-sensitive; game; rule; how long it has been idle (≥ 1 minute).
- "Snapshots…": opens the "Snapshot compare" window. Click "Take A (before)" before you do something, and "Take B (after)" when it's done (starting a game, finishing a job, closing a program) to see the change for the whole system and for each process name (same names merged); only changes ≥ 32 MB are listed. Snapshots live only in memory.

**ALLOCATE (right)** (select a process on the left first; for critical system processes everything here is disabled):

| Control | Options | Effect |
|---|---|---|
| "Memory priority" | "5 - Normal (default)" … "1 - Very low" | Pages with lower priority are reclaimed earlier |
| "CPU priority" | Idle / Below normal / Normal / Above normal / High | |
| "Efficiency mode" | "System default" / "On (throttled, saves power)" / "Off (force full speed)" | Windows EcoQoS |
| "I/O priority" | Very low / Low / Normal | Keeps batch jobs from hogging the disk |
| "CPU affinity" | All cores / First half / Second half / "One thread per core (even)" / "Custom (unchanged)" | Restricts the process to some of the cores |
| "Limit working set" | N MB, "Soft (safe)" / "Hard (risky)" | Soft: Windows trims down to it when memory is short and allows more when memory is free. Hard: never exceeded; extra pages are paged out, and if the process really needs the memory it pages heavily (asks for confirmation first) |

Buttons:

- "Apply settings": applies everything above to this process at once. Untick "Limit working set" and apply to remove a limit.
- "Trim now": trims this process's working set once.
- "Demote to background": memory priority → 2, CPU priority → Below normal, Efficiency mode on, I/O priority → Low, and one trim.
- "Restore defaults": memory priority 5, CPU priority Normal, Efficiency mode handed back to the system, I/O priority Normal, all cores, no working-set limit.
- "Save as rule": saves the current settings as a rule for this process name, applied automatically every time the program starts (edit it in Settings → Rules & lists). Nothing is saved if everything is at its default.
- "Add to protected list": auto cleanup and rules no longer trim it.
- "End process": asks for confirmation first; unsaved data in the process is lost.

These changes only affect the process while it runs and are gone when it restarts (unless you saved a rule). In restricted mode they fail for processes running as administrator or SYSTEM; the result is shown below the buttons and in the status bar.

## GPU page

This is the per-app choice from Windows graphics settings ("Power saving", "High performance", "Let Windows decide"), stored in the current user's registry under `HKCU\Software\Microsoft\DirectX\UserGpuPreferences`. This page lists them together and lets you change them in bulk:

- **Power saving (iGPU)**: the program uses the integrated GPU **the next time it starts** and no longer takes dedicated VRAM (for example, to leave the VRAM to another program).
- **High performance (dGPU)**: the program uses the dedicated GPU.
- **System default**: deletes the setting, so Windows decides.

Programs read the preference only when they start, so restart the program after a change. It only affects which GPU Direct3D uses; CUDA programs are not affected.

**GPU (left)**:

- "Show": "On dGPU + already set" (default) / "On dGPU only" / "Power saving only" / "High performance only" / "All"; "Search"; "Refresh".
- Columns: "App" (several processes of one program are merged, for example `Code.exe ×6`), "Preference", "dGPU VRAM", "iGPU VRAM", "Status". The small cup before a name = share of dedicated VRAM.
- The status column tells you things like "Set to Power saving · still on the dGPU, takes effect after restarting it", "In effect · on the iGPU", "On dGPU · can switch", "Path unreadable · elevate to set it", "Store app · change it in Windows Graphics settings".

**SWITCH (right)** (select several rows with `Ctrl` / `Shift`):

- "Power saving (iGPU)", "High performance (dGPU)", "Reset to system default (Let Windows decide)": change the selected apps.
- Double-click a row: toggles between Power saving and the default.
- Right-click: the same three actions, plus "Open file location" and "Copy path".
- Batch (no selection needed):
  - "Set all to Power saving": in one go, sets every app that currently uses dedicated VRAM (≥ 8 MB) and is still on the default; the button shows how many, and it asks for confirmation. **Left alone**: system processes (dwm, csrss and so on), programs on the keep-on-dGPU list or the game list, and apps already set to High performance.
  - "Reset all Power saving apps to default": returns all of them at once, including any you set by hand in Windows settings earlier. Asks for confirmation.
- "Undo last change": every change is recorded and can be undone step by step (only during the current run, up to 20 steps).
- Keep-on-dGPU list: programs that "Set all to Power saving" skips, one per line; click "Save list" after editing. By default it holds common local LLM / inference tools (python, ollama, llama-server, LM Studio and others).

**Undo files**: before every change, the previous state is saved as a `.reg` file in `gpu-pref-backups\` in the data folder; double-click it to restore (the latest 60 are kept). Demo mode doesn't write these files.

Limits: Store apps are keyed by AUMID, which can't be derived from the path, so this page doesn't write them; change them in Windows graphics settings. dwm and csrss run under system accounts and may not read the preferences in your account at all, so *set* does not mean *in effect*; trust the status column. Without administrator rights, some processes' paths can't be read.

## Settings

Three tabs at the top: "General", "Monitoring", "Rules & lists".

### General

**GENERAL**

| Setting | Default |
|---|---|
| "Minimize to the tray when the window is closed (keeps monitoring)" | On |
| "Ask for administrator rights at startup (recommended)" | On |
| "Start automatically after sign-in (highest privileges, scheduled task; elevate first)": creates the scheduled task `Promus-Autostart`, which starts Promus in the tray after you sign in. If Promus is in a protected location (such as `C:\Program Files`), it starts with highest privileges and no UAC prompt; if it is somewhere that can be modified without administrator rights (the default install location, the portable edition), it starts without administrator rights (restricted mode), because starting with highest privileges would let other programs use it to bypass UAC. Creating and deleting the task both need elevation first | Off |
| "Enable global hotkeys (mini window / theme / Smart clean, also when minimized)": the line below shows the keys actually registered. Off by default: on many European keyboard layouts Ctrl+Alt is AltGr, and with hotkeys on you could no longer type characters such as ś, ć, [ or ] | Off |
| "Leak: growth ≥" N "MB/min (for ≥3 min, steadily)" | 3 |
| "Runaway process ≥" N "min: notify me (notify only, never acts)" | On, 20 |

Buttons: "Open data folder", "Open log file".

**APPEARANCE**

- "Theme": "Paper" / "Ink" (default Ink).
- "Card style": "Twin-circle drop" / "Ruler drop" (default "Ruler drop").
- "Mini window (small, always on top, draggable and resizable)" (default off), "Keep the mini window on top" (default on), "Fade the mini window and click through in full-screen/games" (default on).
- "Mini window opacity": 100% / 90% / 80% / 70% / 60%.
- At the bottom: the keyboard shortcuts and the actual state of the global hotkeys.

**FLOATING**

- "Form": "Panel" / "Mini panel" / "Island" / "Bubble".
- "Change form when dragging the edges", "Expand small forms on hover" (both on by default).
- On the right: "Commit charge (at the top)", and below it the list of rows in the Panel: drag ≡ up or down to reorder, click a name to tick / untick it. When the window isn't tall enough, the last rows are hidden first. The Overview's NOW card uses the same order.

**LOG**: Promus's own activity log (also written to `logs\Promus.log`), newest first.

**UPDATE** ("Updates & support")

| Control | Notes |
|---|---|
| "Check for updates automatically (at startup, then at most once a day; connects to GitHub)" | Off by default. When on: one check about 20 seconds after startup (skipped if the last check was less than a day ago), then at most once a day |
| "When auto-check is off, ask me every 30 days whether to check" | On by default. Disabled while automatic checks are on |
| "Check now" | Checks right away; the result appears on the line above. If there is a new version, it asks whether to open the download page in your browser |
| "All releases" / "Open release page" | Normally opens the list of releases; when a new version exists, the button becomes "Open release page" and opens that version's page |
| "Project page" | Opens the GitHub repository |
| "Donate…" | Opens the donation section on the project page. Entirely voluntary; unlocks nothing |

The 30-day reminder dialog: "Check for a new version?" with three buttons, "Check once", "Always check", "Don't remind me"; `Esc` or closing it = ask again in 30 days. The dialog itself makes no network request and only appears while the main window is open; it never appears on first start (the 30 days count from then). A check sends a single request to GitHub carrying only the program name and version; nothing is downloaded or installed automatically.

### Monitoring

Ticked = this item is monitored; **unticked items are not read at all**. Changes take effect immediately, with no restart. Each row shows the cost of one read on the right.

"Preset" fills in all the options below at once; when you change any option afterwards, it shows "Custom".

| Item | "Real-time" | "Balanced" (default) | "Light" |
|---|---|---|---|
| "Memory / commit / paging (base sampling, always on)" | 1 s | 1 s | 2 s |
| "VRAM total and used" | on | on | on |
| "VRAM ranking (per app)" | 1 s | 3 s | off |
| "CPU power and battery" | 1 s | 1 s | 5 s |
| "GPU power and temperature (NVML)" | 1 s | 2 s | off |
| "CPU temperature · usage · clock" | 1 s | 1 s | 5 s |
| "Fan speed (ASUS board interface)" | 1 s | 2 s | off |
| "Disk and network throughput" | 1 s | 2 s | off |
| "Process table (source for leaks / handles / rules)" | 2 s | 5 s | 10 s |
| "Base sampling interval when hidden in the tray" | 3 s | 3 s | 10 s |

- Base sampling is the beat for every monitored item; nothing refreshes faster than it.
- While the Processes page is open, the process table speeds up to 2 seconds. When the window is not the active window (for example, left open on a second screen), the VRAM ranking interval doubles and the UI updates only every 3 seconds.
- When neither the window nor the mini window is visible, only memory sampling continues (at the "hidden in the tray" interval); VRAM, power, temperature, fans and disk / network are not read.
- Slowing things down always costs reaction time: with a slower process table, leaks and handle trends take longer to detect, and newly started processes get their rules at the next refresh; with slower tray sampling, the auto policy reacts later (keep it at 10 seconds or less while the auto policy is on).
- The line at the bottom, for example "Promus right now: CPU 0.4% (of one core) · memory 60 MB (working set)", is Promus's own live usage, so you can see the effect of a change right away (measured on the Settings page, so drawing the Overview is not included).

### Rules and lists

**RULES**: resource settings per process name that apply permanently. Columns: "Process", "Memory priority", "CPU priority", "Working set limit", "Efficiency mode", "Trim above", "I/O", "CPU affinity".

- The editor below the list: process name (`.exe` is added if you leave it out), memory priority, CPU priority, Efficiency mode, working-set limit (with "Hard limit"), "Trim above", I/O priority, CPU affinity. "No change" / 0 = leave that item alone.
- "Add / update", "Delete selected". Deleting a rule doesn't change back processes it already changed: restart the program, or use "Restore defaults" on the Processes page.
- A rule is applied once when a process starts (or is first seen). "Trim above": trims when the working set is above the value while the process is in the background and has been idle for ≥ 20 seconds, at most once every 2 minutes per process. Rules only apply to processes in your own sign-in session (not to system services or other users' processes), and critical system processes can't get rules.

**LISTS**

- "Enable the rules engine (applies to new processes)": on by default (but there are no rules by default).
- "Protected list — skipped by auto cleanup and rules (one per line)"
- "Game list — auto policy pauses while one is in front (one per line)": these programs are also skipped by "Set all to Power saving" on the GPU page.
- "Save list". Process names are not case-sensitive; `.exe` is added if you leave it out.
- Built-in permanent protection (can't be changed): System, Registry, Memory Compression, Secure System, smss, csrss, wininit, services, lsass, lsaiso, winlogon, dwm, fontdrvhost, audiodg. Any change to them, or ending them, is refused. UI-sensitive (always skipped by automatic trims and rules; still allowed when you act on that one process by hand): explorer, sihost, ctfmon, TextInputHost, ShellExperienceHost, StartMenuExperienceHost, SearchHost, SearchApp, ShellHost, LockApp.

## Mini window

Open it with the window-in-window button in the top bar, `Ctrl+M`, the global hotkey, "Mini window" in the tray menu, or in Settings. It stays on top, never takes the focus, doesn't appear in Alt+Tab, can be dragged by any part, and remembers its position and the Panel's size.

**Four forms**; the window size decides how much is shown:

| Form | Size | Contents |
|---|---|---|
| "Panel" | Adjustable | The compact card from the main window. The taller the window, the more rows; the rows appear in the order set in Settings, and the last ones are hidden first when they don't fit |
| "Mini panel" | 276 wide | A thin bar plus text for each item: RAM, VM, CPU, GPU, PWR, PF, I/O, following the rows you ticked |
| "Island" | A capsule 38 high | RAM · VM · CPU temperature (or usage) · GPU temperature (or VRAM) · power; the width follows the content; a thin line along the bottom = memory usage |
| "Bubble" | A circle 64 across | Ring = memory usage, with the percentage in the middle; the small dot at the top right = the most urgent state among memory / commit / temperature (only shown when orange / red) |

(Sizes are in pixels at 100% scaling.)

**Changing the form**:

- **Drag the window edges**: dragging inward goes Panel → Mini panel → Island → Bubble, dragging outward goes back. Thresholds (at 100% scaling): width < 100 and height < 90 = Bubble; height < 58 = Island; height < 204 or width < 236 = Mini panel; otherwise Panel. Going back up needs 14 extra pixels, so the form doesn't flip back and forth at a threshold. After you shrink it to a small form, the Panel still remembers the size it had before.
- **Hover over the Island / Bubble for about 0.3 s**: it temporarily expands into the Mini panel; about 0.6 s after the mouse leaves, it shrinks back to its old position and size. This doesn't happen during full-screen programs / games, while a menu is open or while a mouse button is held down.
- **Double-click**: on a small form = back to the Panel; on the Panel = open the main window.
- **Right-click → "Window shape"** picks a form directly, and also lets you turn off "Change form when dragging the edges" and "Expand on hover".
- Which part stays put when the form changes: in the right part of the screen the right edge, in the middle the center, in the left part the left edge; in the lower half of the screen the bottom edge.

**Reordering the Panel's rows**: press and hold a row for about half a second to pick it up, drag it up or down past other rows to swap places, and release to save. If you move within that half second, the whole window is dragged as usual. You can also drag ≡ in Settings → General → FLOATING.

**Right-click menu**: "Open main window", "Smart clean", "Window shape", "Switch to Paper" / "Switch to Ink", "Card style", "Rows to show (bigger window shows more)" (commit charge, paging, VRAM, power, temperature / fans, CPU usage / clock, biggest processes, disk & network, system summary, trend sparkline), "Opacity" (100% to 50%), "Always on top", "Fade and click through in full-screen/games", "Close mini window". The Panel's title bar also has "Main" and "×" on the right.

**During full-screen programs / games**: when a full-screen program or a program on the game list is in the foreground, the mini window fades to 35% and lets mouse clicks through to whatever is below it (this can be turned off).

**Saving resources**: as an Island or a Bubble, it no longer reads per-process VRAM or disk / network figures and doesn't build the process ranking.

## Tray

- The number on the icon = physical memory usage in percent. Ink square = normal, orange = tight, red = critical (also red when commit charge is critical). Hover over it to see usage, available memory and the pressure level.
- Double-click: opens the main window.
- Right-click menu: "Show main window", "Smart clean", "Mini window", "Auto policy", "Switch Paper / Ink", "Exit".

## Keyboard shortcuts

**While the main window is in front**:

| Key | Action |
|---|---|
| `Ctrl+B` | Paper / Ink |
| `Ctrl+M` | Mini window on / off |
| `Ctrl+1` to `Ctrl+4` | Overview / Processes / GPU / Settings |
| `Esc` | Finish editing the layout; go back from a detail page to the Overview |
| `F5` | Refresh now (the slow items, such as the process table, VRAM and power, are each read once right away) |

**Global hotkeys** (off by default; turn them on in Settings. Once on, they work at any time, including while the window is in the tray. Leave them off if your keyboard layout uses AltGr to type characters):

| Function | Tried in this order |
|---|---|
| Mini window on / off | `Ctrl+Alt+F` → `Ctrl+Alt+M` → `Ctrl+Alt+G` |
| Switch theme | `Ctrl+Alt+D` → `Ctrl+Alt+T` |
| Smart clean | `Ctrl+Alt+S` → `Ctrl+Alt+C` |

Each function tries its candidate letters in order and uses the first one that no other program has taken; if all are taken, it is **not registered**, so Promus never takes keys away from another program. The keys actually registered are shown in Settings → General.

## Command-line options

| Option | Effect |
|---|---|
| `--tray` | Start minimized to the tray (start at sign-in uses this) |
| `--no-elevate` | Don't ask for administrator rights this time; run in restricted mode |
| `--page=N` | Open page N after startup: 0 Overview, 1 Processes, 2 Cleanup & auto policy, 3 Rules & lists, 4 GPU, 5 Performance, 6 Settings |
| `--demo` | Demo mode: all data in the UI is made up; cleanup, process and GPU-preference actions only change the fake data; doesn't ask for administrator rights (the UI shows it as elevated), doesn't register global hotkeys, doesn't check for updates; settings and log go to `%TEMP%\Promus-demo` |
| `--demo-hw=full\|noasus\|nonvidia\|nogpu\|desktop` | In demo mode, pretend to have different hardware, to see what the UI looks like without some hardware |

The options for development and testing (`--selftest`, `--guitest=`, `--shots=`, `--perf=`, `--focus=`, `--demo-hold`, `--demo-live`) are described in [CONTRIBUTING.md](../CONTRIBUTING.md).

Environment variables: `PROMUS_HOME` (where the data folder is), `PROMUS_NO_UPDATE_CHECK=1` (turns the update check off completely), `PROMUS_DEMO=1` (demo mode; like `--demo`, its data goes to `%TEMP%\Promus-demo`, or to `Promus-demo` under `PROMUS_HOME` if that is set). If you set these only in the current console window, they are lost when Promus restarts as administrator (an elevated process reads the user environment variables from the registry); set them as user environment variables if you want them to last.

## Detection rules and defaults

The values come from `src\Sampler.cs`, `src\Cleaner.cs`, `src\Policy.cs`, `src\CommitRisk.cs`, `src\Model.cs`, `src\Thermal.cs` and the default settings in `src\Core.cs`.

### Memory pressure levels

Based on **available physical memory** (standby + free), judged both as a percentage and as an absolute amount; the stricter result counts:

| Level | Available share | Available amount |
|---|---|---|
| Plenty | ≥ 25% | ≥ 4 GB |
| Normal | ≥ 12% | ≥ 2 GB |
| Tight | ≥ 6% | ≥ 1 GB |
| Critical | < 6% | < 1 GB |

Also: with available memory < 20% and (smoothed) hard faults ≥ 1000 pages/s, the level is at least Tight.

### Which plan Smart clean picks

| Current pressure | Plan | What actually runs |
|---|---|---|
| Plenty | Side-effect-free only | Clear low-priority standby list (no process is trimmed) |
| Normal | Gentle | Trim idle background processes, clear low-priority standby list |
| Tight | Standard | Gentle + clear system file cache, write back modified page list |
| Critical | Deep | Standard + clear entire standby list |

"Empty all process working sets" is in no preset; you can only pick it yourself on the detail page.

**Which processes are trimmed**: not on the protected list, not critical system processes, not UI-sensitive, not on the game list, not the foreground process, not Promus itself; working set ≥ 100 MB ("Trim only working sets ≥"); CPU ≤ 5% (the auto policy is stricter: ≤ 1% and idle for ≥ 30 seconds). Starting with the largest working set, up to the budget (2048 MB by default), with a 15 ms pause between processes so the system isn't hit by a wave of page faults.

### Auto policy

Off by default. When on, it checks once per sampling cycle:

1. **Commit charge**: committed above "Committed above" (85%), and the calibrated commit level is at least *high*, for ≥ "Condition must last" (15 seconds) → alert only (log + tray notification naming the 3 processes with the highest commit), no cleanup. At least one cooldown between two alerts.
2. **Physical memory**: available below "Available memory below" (10%) for ≥ 15 seconds, and ≥ "Gap between cleanups ≥" (300 seconds) since the last automatic cleanup → cleanup with the "Auto cleanup level" (Gentle). The hold time keeps counting during the cooldown, so if memory is still low when the cooldown ends, it acts right away.
3. **Game guard** (on by default): while a full-screen program or a program on the game list is in the foreground, no cleanup unless memory is Critical, and even then only the Gentle plan.

### Commit charge risk calibration

Looking only at *committed as a percentage of the limit* overstates the risk: when the page file is managed by the system, Windows grows it automatically as the limit approaches. So Promus also looks at whether the page file is system-managed (from the registry), how much of it is actually used, how much free space its drive has, and the growth over the last 3 minutes:

- Basic level: ≥ 90% *danger*, ≥ 80% *high*, ≥ 70% *watch*.
- Page file system-managed, can still grow by ≥ 16 GB, and less than 50% actually used: however high the percentage, the level drops to *watch*, and the diagnosis explains why it is not a risk. The room to grow is *3 × physical memory (at least 4 GB) minus what is already allocated*, further limited by the free space on the drive (keeping 8 GB spare).
- With clear growth (≥ 0.05 GB/minute), the time until the limit is reached is estimated from the growth rate. If the page file can't grow: < 10 minutes *danger*, < 30 minutes *high*, < 90 minutes *watch*. If it can grow, the estimate uses the limit *after* growing: < 10 minutes *danger*, < 30 minutes *high*; reaching the current limit within 5 minutes counts as *watch*.
- ≥ 98% and the page file can't grow: *danger*.
- Growth rates and times to the limit are linear extrapolations; they are off when growth isn't steady.

### Leaks, handles, runaway processes

| Check | Condition |
|---|---|
| Suspected memory leak | Private commit is sampled every 10 seconds; once there are 18 samples (about 3 minutes), a straight line is fitted to the latest 60 samples at most: slope ≥ "Leak: growth ≥" (3 MB/minute), R² ≥ 0.8, total growth ≥ 25 MB |
| Handle leak | The same samples: growth ≥ 40 handles/minute, R² ≥ 0.8, total growth ≥ 400 handles |
| Too many handles | One process holds ≥ 100,000 handles |
| Runaway background process | Uses ≥ 0.9 of a core continuously for longer than "Runaway process ≥" (20 minutes), is not the foreground process, not on the game list and not a critical system process: one alert per process, and it only alerts, it never acts |

### Temperature colors

- CPU: orange from 90 °C, red from 98 °C. These two thresholds were set for the author's CPU (which runs in the 90s under heavy load all the time) and may not suit yours.
- GPU: based on the slowdown temperature NVML reports (90 °C if it can't be read): orange from slowdown − 12 °C, red from slowdown − 3 °C.
- VRAM: orange from 90%, red from 97%.

### Defaults at a glance

| Item | Default | Range |
|---|---|---|
| Minimize to the tray when the window is closed | On | |
| Ask for administrator rights at startup | On | |
| Start at sign-in | Off | |
| Global hotkeys | Off | Ctrl+Alt = AltGr on many European layouts |
| Theme / card style | Ink / Ruler drop | |
| Mini window | Off (on top: on, fade in full-screen: on, opacity 100%, form Panel) | Opacity 30–100% |
| Auto policy | Off | |
| Trigger line / commit alert line | 10% / 85% | 1–60 / 50–99 |
| Hold time / cooldown | 15 s / 300 s | 3–600 / 30–7200 |
| Auto cleanup level | Gentle | Gentle / Standard / Deep |
| Trim threshold / budget per run | 100 MB / 2048 MB | 10–8192 / 128–65536 |
| Game guard, auto cleanup notifications | On | |
| Rules engine | On (no rules) | |
| Leak threshold | 3 MB/minute | 1–500 |
| Runaway alert | On, 20 minutes | 2–600 |
| Monitoring preset | Balanced | See the table above |
| Keep-on-dGPU list | python.exe, pythonw.exe, ollama.exe, ollama app.exe, llama-server.exe, llama-cli.exe, LM Studio.exe, lms.exe, koboldcpp.exe | |
| Update check | Automatic check off, 30-day reminder on | |

## Settings file Promus.ini

In the data folder (`%APPDATA%\Promus\Promus.ini`; portable edition: in `data\`), one `key=value` per line. Usually you change things in the UI; if you edit the file by hand, **exit Promus first** (it rewrites the file while running), then start it again. Values out of range are pulled back into range, and lines it doesn't recognize are ignored.

Common keys:

| Key | Meaning |
|---|---|
| `autoelevate` | Ask for administrator rights at startup (1 / 0) |
| `autoenabled` `autoavailpct` `autocommitpct` `autoholdsec` `autocooldownsec` `autoprofile` | Auto policy: on / off, trigger line %, commit alert line %, hold time in seconds, cooldown in seconds, plan (0 Gentle, 1 Standard, 2 Deep) |
| `gameguard` `notifyauto` | Game guard; tray notifications on auto cleanup / alerts |
| `trimminmb` `trimbudgetmb` | Trim threshold and budget per run (MB) |
| `leakmbpermin` `runaway` `runawaymin` | Leak threshold; runaway alert on / off and minutes |
| `samplems` `procms` `hiddenms` `vramms` `powerms` `nvmlms` `thermalms` `fanms` `ioms` | Refresh intervals (milliseconds) |
| `showgpu` `showvramtop` `showpower` `nvmlpower` `showthermal` `showfans` `showio` | Monitoring switches |
| `protect` `games` `keepgpu` | Protected list, game list, keep-on-dGPU list (comma-separated) |
| `rule` | One rule per line: `name\|memory priority\|CPU priority\|working-set limit MB\|hard\|Efficiency mode\|trim above MB\|I/O\|CPU affinity`; 0 = no change |
| `ovorder` `ovsize` `ovhide` `miniorder` | Order / size / hidden Overview cards, order of the mini window Panel's rows; delete them to go back to the defaults |

What Promus reads and which files it writes: see [PRIVACY.md](../PRIVACY.md).
