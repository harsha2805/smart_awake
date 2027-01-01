# Changelog

All notable changes to Smart Awake are documented here.
Format loosely follows [Keep a Changelog](https://keepachangelog.com/); versions use SemVer.

## [Unreleased]

### Added
- **A screensaver that doesn't lock the PC.** Turn it on in Settings, and it starts after
  1 to 60 minutes without input. Any key, click or mouse movement closes it; the mouse
  mover doesn't. It can also be started from the main window, Settings or the tray.
  - **Each monitor has its own style:** a black screen, a drifting clock, or floating
    shapes that wander and blink. Tick *OLED* for a screen that is one, and it goes black,
    which turns its pixels off; the clock and shapes are dimmed there.
  - Plugged in, it can keep the PC on while it shows, so Windows doesn't sleep or turn the
    display off. It lets go when a session ends with *Just allow sleep*.
  - It doesn't start over a fullscreen app or game, a presentation, or a playing video.
    While Smart Awake itself keeps the screen on, a video that isn't fullscreen can't be
    detected.
  - It's off until you turn it on. The PC stays unlocked while it shows, so anyone nearby
    can use it, and a lock set by your organization still applies.

## [3.1.1] — 2026-12-27

### Fixed
- **A network reading failure no longer looks like a finished download.** While the
  download speed can't be read, the idle countdown pauses, the PC stays awake, and the
  status line says so. Before, a long failure could run your end action early.
- **Stopping one session can't end the next one.** A "finished" event that was already on
  its way when you pressed Stop is now ignored instead of completing the session you
  started after it, which could sleep or shut down the PC.
- **Settings survive a crash during a save.** If the PC loses power between writing the
  settings and their signature, the next start finishes the save instead of going back to
  the defaults.

## [3.1.0] — 2026-10-14

### Added
- **Keep awake until a set time.** The Keep awake card now asks *How long?*:
  *Until I turn it off*, or *Until* a clock time such as 18:30 or 6:30 PM. A time
  that has already passed today means tomorrow. When the time comes the hold ends
  and the PC sleeps on its normal schedule. *Resume after a restart* brings a timed
  hold back only if its time hasn't passed yet.
- **A running-task picker that matches Task Manager.** Apps are listed by their real
  names and icons ("Visual Studio Code", not "Code"), under *Apps*, *Background
  processes*, and *Windows processes*. An app with several processes is one row with
  a count, e.g. "Microsoft Edge (18)"; expand it (the › arrow, or → / ←) to pick a
  single process. Watching a whole app covers all of its processes, including ones it
  starts later: it counts as finished when the last one closes, or when their
  combined CPU stays under the threshold.
- Quick picks for the power timer: 15, 30, 60, 90, or 120 minutes.
- Clicking a mode that's locked because another one is running explains why, with a
  button to stop the running one (*Release hold*, *Stop watching*, or *Cancel timer*).

### Changed
- **Everything fits in one window.** The three modes now sit side by side, each with
  its own settings, a line saying what Start will do (end action first), and its own
  Start button. The running mode gets an ON badge; the other two dim and lock. On a
  window narrower than about 860 px the modes become tabs. The window opens at
  940 × 680 and no longer needs scrolling.
- The large status card is now a compact status strip with live progress (for
  example "Holding awake until 18:30 (3h 12m left)"). *Idle for* and *Task CPU*
  appear only when they apply.
- The mouse mover is a switch in the status strip instead of a separate bar.
- Short fades and slides for state changes: locking and unlocking a mode, the ON
  badge, switching tabs or conditions, and the timer countdown. Animations that
  Windows can turn off follow your Windows animation setting.
- Searching the running-task list is smoother: typing only updates the rows that
  change, and the dropdown no longer uses a slow transparent window.
- The version and website link are no longer shown at the bottom of the window;
  they're in the *About* menu.

### Fixed
- Searching the task picker by an app's name now works ("vis" finds Visual Studio
  Code); names come from the app's file description, as in Task Manager.
- Windows Explorer is listed under *Apps* when a File Explorer window is open.
- Scrolling past the top or bottom of the task list no longer scrolls the page and
  closes the list.
- The task picker no longer picks an app on its own; you choose what to watch.

## [3.0.5] — 2026-10-07

### Changed
- Warning and confirmation messages now use the app's theme and accent colors
  (light, dark, and high contrast) instead of a fixed orange or green.

### Fixed
- The running-task picker fills the row, so its search box and list are no longer
  cramped and long app names fit. Hover an entry (or the picker) to see the full
  process name, PID, and window title.
- Scrolling the page while the task list is open now closes the list instead of
  leaving it floating away from the picker.

## [3.0.4] — 2026-09-30

### Added
- **Low memory mode** (Settings → General). Draws the window without the graphics
  card, saving roughly another 10 MB. Animations may be less smooth. Takes effect
  the next time Smart Awake starts.
- **Power timer: follow the Windows clock or count real time.** A new "Timer
  follows" choice on the power timer card. *Windows clock* (the default): if you
  change the PC's time, the countdown moves with it. *Real time*: the action runs
  once the set time has passed, whatever the clock says. Time the PC spends asleep
  counts in both. Switching during a countdown keeps it running.

### Fixed
- The power timer now fires at the time its countdown shows, even if the Windows
  clock changes, daylight saving starts or ends, or the PC resumes from sleep. The
  deadline is kept in UTC and re-armed on clock changes and resume.
- If a timed sleep, hibernate, or shutdown fails, Smart Awake now tells you why
  instead of silently clearing the timer.
- The running-apps list loads in the background, so the window never stalls while
  it refreshes; the picker shows "Loading running apps…" meanwhile.

### Security
- WPF's native DLLs are installed next to `SmartAwake.exe` instead of being extracted
  to `%TEMP%\.net` at first run. That folder can be modified by any program running
  as you and was reused on every launch. The installer also removes the old copies
  there (about 100 MB after several updates). The portable zip now contains the exe
  plus these DLLs; keep them together.

## [3.0.3] — 2026-09-30

### Changed
- **Much lower memory use.** Idle in the tray, Smart Awake now takes about 12 MB of
  RAM (was ~250 MB) and commits about 66 MB (was ~160 MB). The release exe is no
  longer compressed inside, so its code is mapped from disk instead of being
  unpacked into memory at every launch. The installer and zips are still
  compressed, so downloads stay about the same size; the installed exe is larger.
- A few seconds after the window is hidden to the tray, the memory it used is
  handed back to Windows. Reopening the window is unaffected.

### Security
- "Shut down" now runs `shutdown.exe` from System32 by full path. A bare name let
  Windows pick up a planted `shutdown.exe` placed next to a portable copy.
- Update installers are re-verified against the signed SHA-256 just before they
  run and stay locked against changes until Windows has started them, so another
  program can't swap the file between the check and the launch.

## [3.0.2] — 2026-09-17

### Fixed
- **"Start with Windows" chosen in the installer now shows as on in Settings.** The
  installer created a Startup-folder shortcut while the app only checked the Registry
  Run value, and the app then overwrote Windows with the value saved in its settings
  file. Both now use the same Run value, and the app always reads the real state from
  Windows (refreshed whenever Settings opens).
- The installer's checkbox starts from the current state, and unchecking it turns
  auto-start off. Silent in-app updates keep your existing choice.
- A shortcut left by an older installer is converted to the Run value (keeping it on or
  off), so Smart Awake no longer starts twice or keeps starting after you turn it off.
- Settings respects "Disabled" in Task Manager → Startup apps; turning the switch on in
  Smart Awake enables it again.
- Uninstalling removes auto-start when it points at the installed copy.

## [3.0.1] — 2026-09-17

### Changed
- Simpler wording for startup options: "Start with Windows" now reads "Opens
  automatically when you sign in", with "Show it as Window / Full screen / In tray".
- "Keep awake until you stop": "Turn back on after a restart" replaces "Remember
  across restarts". The tip to turn on "Start with Windows" only shows while it's
  off, and points to Settings instead of a menu that doesn't exist.
- Remove the charcoal tile from the copper power-clock icon. The executable,
  window, and tray now use transparent artwork with alpha-preserving ICO frames.
- The tray countdown draws its numbers and unit letter (M/H/S) in Segoe UI instead of
  pixel glyphs, so they read clearly at tray size.
- Installer shortcuts use an explicit versioned icon file so upgrades get a fresh
  icon path instead of relying on the executable's cached shortcut icon.

## [3.0.0] — 2026-09-17

### Security
- Update feeds are signed. `latest.json` carries an ECDSA P-256 signature over the
  version, installer URL, installer SHA-256, page, and notes, made offline with the
  release key (`SmartAwake.FeedSigner`). The app ignores unsigned or wrongly signed
  feeds, so a compromised web server can no longer point it at another installer.
- Settings are signed with a random per-user key protected by Windows DPAPI instead
  of a key derived from the machine and user names. Unsigned, edited, or copied
  settings are rejected; settings from earlier versions are migrated and re-signed
  on first launch.
- Settings are never read from or written to the working directory, so a
  `settings.json` in whatever folder the app was started from is ignored.

### Added
- Settings → Appearance offers System, Light, and Dark themes with Terracotta,
  Sage, and Plum accents. Choices apply immediately and persist across restarts.
- Windows high contrast is honored: the whole UI switches to the system contrast
  colors (live, including switching between contrast themes), and Settings explains
  that the theme and accent choices apply once it's turned off.
- Theme checks cover six palettes, five high-contrast schemes, text contrast, live
  resource updates, settings compatibility, and isolated WPF previews
  (`dotnet run --project SmartAwake.ThemeTests`). Settings store checks:
  `dotnet run --project SmartAwake.Tests -- --settings`.

### Changed
- Use warm neutral surfaces and a copper power-button/clock icon for the app,
  installer, and tray. Countdown tray icons follow the selected accent.
- Theme and accent changes apply about twice as fast (palette swapped as one
  resource dictionary; accent-only changes skip the light/dark swap).

### Fixed
- Light theme: the mouse mover "Off" badge, hovered segmented options, and the
  dialog's secondary button hover now meet 4.5:1 text contrast.

## [2.4.0] — 2026-09-16

### Added
- **Search for the running task** — a search box above the task picker filters
  by app name, window title, or PID and auto-selects the best match. Shows
  "N of M match"; ↓/Enter jumps into the list, Esc clears the search.
- **Check for updates** (Settings → About, or About menu). Reads
  `https://holostack.in/smartawake/latest.json`; installed copies download the
  new installer, verify its SHA-256, and upgrade in place (the app closes and
  reopens). Portable copies open the download page instead.
- **Mouse mover in the tray menu** — a checkable item toggles it without
  opening the window.
- Display the power timer's remaining time in the tray, including while hidden.
  Use minutes/hours/days for long timers and seconds in the final minute; paused
  timers show pause bars, and hover reveals the action and full remaining time.

### Changed
- **Mouse mover moved to a compact bar right under the status card**, always
  visible without scrolling: start/stop, live status, interval and shortcut at a
  glance. Its interval inputs now live in Settings → Mouse mover.
- **Redesigned Settings** as grouped Windows 11–style setting cards (General,
  Mouse mover, Wake-up alarm, Advanced, About) with icons, inline descriptions,
  a slide-in animation, and a clearly separated Reset card.
- The footer's **HoloStack** is now a link to holostack.in; version text in the
  footer, About menu, and Settings comes from the build instead of being hardcoded.
- Introduce a modern cyan ribbon-A app icon for the executable, window, installer,
  and system tray, with small badges for activity state.
- Installer takes its version from the published exe, pins its `AppId`, offers
  to close a running copy when upgrading, and relaunches the app after silent
  (in-app) updates.

### Fixed
- With "A specific task finishes" restored from settings, the task picker was
  empty until Refresh was pressed; it's now populated on launch.
- Schedule tray redraws at digit/unit boundaries and dispose replaced native
  icon handles. Add boundary and handle-lifetime regression checks.

### Validation
- Add update-feed checks (`--update`): feed parsing/validation, and a loopback
  download test covering progress and SHA-256 rejection.

## [2.3.0] — 2026-09-16

### Changed
- **Three-way mode selector** (Until work finishes / Keep awake / Power timer) —
  only the selected mode's card is shown.
- Tray tooltip shows download speed only during download sessions.

### Performance
- Cache network-adapter discovery and track received-byte deltas per adapter.
- Suspend unnecessary network polling and display-only countdown ticks in tray mode.
- Avoid restarting unchanged status animations or resending unchanged tray state;
  stop animations while hidden/minimized and cap the status pulse at 20 fps.
- Skip identical successful settings writes.

### Fixed
- Keep continuous Windows power requests and their release on one dedicated thread.
- Wake the engine when blackout state changes, and recalculate deadlines after
  clock changes and resume.
- Use monotonic elapsed time for traffic and CPU samples, and preserve the full
  download grace period after the engine has been parked.
- Avoid synchronous screen-off messaging and UI-context capture during worker cleanup.
- Continue watching process exit when CPU access becomes unavailable.
- **Download speed was over-counted (up to ~7×)**: Windows filter-driver layers
  (WFP, QoS, Native WiFi, VPN filters) mirror their adapter's byte counters and
  were summed as extra adapters, so background traffic could look like a
  download and keep sessions from ending. Only adapters with an IP address count.
- Ignore traffic samples taken less than 500 ms apart (out-of-cycle engine
  wake-ups), which could read a small burst as a download spike.
- Cap the engine's wait at one day so a clock set far back can't crash the loop.
- **Reset to defaults** now cancels a running power timer; with only the
  selected mode visible, it previously left the timer running with no Cancel button.
- Shutdown on sign-out no longer stalls for 5 s waiting on the UI thread.
- A failed settings write no longer lets a later identical save be skipped,
  which could leave settings and signature mismatched.

### Validation
- Add safe engine regression checks, an extended idle-grace check, a network
  sampling benchmark, and a documented application audit.

## [2.2.0] — 2026-07-11

### Added
- **About dropdown** in the title-bar menu — shows the app version and a
  **Visit holostack.in** link that opens the website in the default browser.

### Fixed
- **Settings flyout close (✕) button did nothing**: the button sat inside the
  title bar's caption strip, where WPF-UI's `TitleBar` claims the clicks, so
  the dismiss never fired. The flyout panel now starts below the title bar,
  putting the ✕ in normal client area where it reliably closes the flyout.

## [2.1.0] — 2026-07-11

### Added
- **Max-duration safety cap** for "Keep the system awake until…": tick *"Or
  force it after N hours, even if it hasn't finished"* to run the chosen end
  action once the time is up, whichever comes first — the condition finishing
  or the cap. A live amber countdown shows the remaining time while armed.
- **User-editable stop-mouse shortcut** — change the global hotkey in
  Settings → *Mouse Mover Shortcut* → **Change shortcut**, then press any
  modifier + key combination (Esc cancels). Persisted and re-registered live.
- **"Press the button" prompts** on all three modes — selecting a mode's radio
  no longer looks like it started something; a blue info callout appears until
  the mode's action button (Start watching / Start holding / Start countdown)
  is pressed.

### Changed
- Default stop-mouse hotkey is now **Ctrl + Alt + M** (was Ctrl+Shift+Alt+Q,
  which failed to register on many systems), and it now **toggles** the mouse
  mover — starting it if stopped, stopping it if running.
- **Redesigned the status indicator** — a glowing core dot with a soft halo and
  a smooth **dual-ring radar** sweep (two rings expanding at constant speed,
  staggered half a period apart so there's no visible restart).
- The end-action dropdown labels the default choice **"Just allow sleep
  (default)"** so it's clear an untouched cap just releases the lock.
- Content now **fills the window when maximized** (the 900px width cap was
  removed).

### Fixed
- **Settings flyout could not be opened or closed**: the gear and the close
  (✕) button sit inside the extended title bar's drag region, so their clicks
  were swallowed. They (and the dim scrim) are now hit-testable in chrome.
- **Window reopened near the taskbar** when clicked from the tray on scaled
  displays: centering ran while the window was still hidden (DPI fell back to
  1.0). It now centers after the window is shown, on the monitor clicked.
- A **locked-mode hint** now explains why the mode radios are disabled while a
  hold, session, or timer is running (e.g. "Release the hold to switch modes").

## [2.0.1] — 2026-07-07

### Fixed
- **Single-instance enforcement** — launching Smart Awake while it is already
  running (e.g. a duplicate copy started at Windows sign-in) now exits the new
  process immediately instead of leaving two instances running. Guarded with a
  named `Mutex` acquired at startup.

## [2.0.0] — 2026-07-05

### Added
- **Mode-based UI**: two mutually exclusive modes replace the v1 dashboard —
  "Keep the system awake until…" a condition finishes (downloads going idle,
  or a watched task exiting / going CPU-idle) with a per-session end action
  (allow sleep / sleep / hibernate / shut down), and a power timer that holds
  the PC awake until the countdown fires.
- **Indefinite hold** mode — keep the system awake until you turn it off.
- **Remember across restarts** — an active indefinite hold is re-engaged
  automatically on the next launch (after a reboot, crash, or app exit) when
  the option is ticked. Deliberate stops (Release hold, tray "Stop
  everything", Reset to defaults) clear the remembered state.
- **Task watcher** — pick a running process; it counts as finished when it
  exits *or* when its CPU stays below a threshold for a chosen idle window.
- **Three-way startup window state** — Show window / Maximized / Start
  minimized to tray.
- Non-blocking **snackbar warnings** while the window is visible (modal
  dialog only when hidden in the tray).
- **Portable distributions**: self-contained single EXE (~80 MB, no runtime
  needed) and a Lite framework-dependent EXE (~7 MB, needs the .NET 10
  Desktop Runtime), plus `SHA256SUMS.txt` for integrity verification.
- Global hotkey **Ctrl+Shift+Alt+Q** stops the mouse mover from anywhere.

### Changed
- **Fluent redesign on WPF-UI** (`Wpf.Ui` 4.x — the app's only third-party
  package): FluentWindow with Mica backdrop, native caption buttons with
  Windows 11 snap layouts, themed inputs/combos/date picker, ice-blue accent.
  ~700 lines of hand-rolled control templates removed.
- v1 features (screen behavior, wake-up alarm, start with Windows, advanced
  tuning, reset) moved into a settings flyout.
- Sleep is now offered in the power-action dropdowns (v1 hid it).
- Sessions never auto-arm on startup (except an opted-in remembered hold);
  the engine idles until a session is started.
- Single-file publish is now compressed (EXE ~189 MB → ~80 MB).
- Installer updated to 2.0.0 (Inno Setup, per-user, no admin required).

### Fixed
- Window launched maximized on small screens when the default size exceeded
  the work area; it now clamps before the window is created.
- Page opened slightly scrolled down due to a focus grab during startup.
- Tray "Stop everything" did not persist the cleared state.

### Security
- Release builds hardened on top of the existing strong-naming, high-entropy
  ASLR, and DEP: CET shadow-stack-compatible host, managed-debugger attach
  disabled, EventSource/diagnostics IPC surface off, hot-reload metadata
  updates off, no debug symbols.
- Settings remain HMAC-signed and machine-bound
  (`%LocalAppData%\SmartAwake\settings.json` + `.sig`).

## [1.0.x] — 2026-03

Initial release.

- Smart mode: network-activity detection (Bytes Received/sec across all
  interfaces) holds the PC awake while downloads run; releases after a
  configurable idle window and threshold.
- Keep-awake via `SetThreadExecutionState` with three screen behaviors:
  default, keep screen on, turn screen off without locking (with a blackout
  fallback on Modern Standby systems that require sign-in on wake).
- Wake-up alarm: wake the PC from sleep at an exact date/time (Win32
  waitable timer).
- Scheduled sleep / hibernate / shutdown.
- Mouse mover with randomized intervals.
- Tray icon (Open / Stop everything / Exit); closing the window hides to tray.
- Start-with-Windows registry registration; settings persisted to
  `%LocalAppData%\SmartAwake`.
- Inno Setup installer (per-user, optional desktop/startup shortcuts).
