# Smart Awake performance and reliability audit

Date: 2026-09-16. Scope: the application, its background workers, WPF presentation,
settings, packaging, dependencies, and Windows power integration. This is a source
audit with targeted executable checks, not an operating-system security assessment.

## Measured results

Release-mode microbenchmark on this Windows machine, which reported 19 active
network interfaces. The same harness warmed up the detector with 20 samples, then
performed 1,000 consecutive samples. CPU time is process CPU time; allocation is
managed bytes allocated on the sampling thread. These are single before/after
runs under the current machine load, not statistically controlled benchmarks.

| Network sampling metric | Before | After | Reduction |
| --- | ---: | ---: | ---: |
| CPU time, 1,000 samples | 9,265.62 ms | 1,156.25 ms | 87.5% |
| Wall time, 1,000 samples | 19,873.62 ms | 1,332.54 ms | 93.3% |
| Managed allocation, 1,000 samples | 89,691,040 bytes | 25,995,256 bytes | 71.0% |
| Background idle samples over 4.5 seconds, 2-second poll setting | 2 | 0 | 100% |

The benchmark does not measure total application CPU savings. It deliberately
stresses network sampling; normal monitoring samples every 5 seconds by default.
The optimized benchmark stays within the adapter cache's 30-second refresh
window, so it does not include periodic refresh or topology-change costs.

A read-only 10-second observation of the already running application recorded
203.125 ms CPU time, 142.7 MiB working set, 656 handles, and 18 threads. Its active
mode and deployed build were not controlled. It is context only, not a comparable
before/after whole-app measurement. The existing process was not replaced.

## Implemented optimizations

| Area | Finding | Change |
| --- | --- | --- |
| Network detector | Every sample discovered every adapter, even when the topology was unchanged. Startup also repeated discovery. | Discover lazily, cache active adapters, refresh on address changes or after 30 seconds of sampling. Read byte counters on each actual poll. |
| Counter correctness | Subtracting aggregate totals could interpret a new VPN's lifetime counters as new traffic, or lose traffic when an adapter disappeared. | Track deltas independently by adapter ID; establish a fresh baseline for new/reset counters. |
| Background work | OFF and indefinite-hold states still polled network counters. | Park the engine until a state change or timed deadline whenever neither download monitoring nor visible metrics requires sampling. |
| Power ownership | An async task could resume on a different thread while using thread-bound `SetThreadExecutionState`. | Use one dedicated blocking worker, with cancellation and same-thread power release. The sleeping worker consumes no polling CPU but has a thread/stack memory cost. |
| Power API calls | The same continuous request was reapplied each poll. | Cache effective flags and update only when they change. Blackout activation/dismissal explicitly wakes the engine. |
| Display-off message | Synchronous window messaging could block the engine on the UI during shutdown. | Post the monitor-off message asynchronously. |
| Elapsed time | Network rates and process CPU rates used wall-clock differences. | Use `Stopwatch` for elapsed intervals; exclude time parked before a new download session from that session's idle allowance. |
| WPF animation | Identical status notifications repeatedly restarted color transitions and pulse clocks; hidden windows retained animation clocks. | Cache visual state, stop animations when hidden/minimized, resume on visibility, honor Windows animation preference for the pulse, and cap the pulse at 20 fps. |
| Tray and bindings | Unchanged icon, tooltip, and formatted-speed values were pushed repeatedly. | Update only changed values; refresh the group of status bindings on state changes. Show download speed in the tray for download sessions. |
| Countdown UI | Hidden indefinite holds and power timers woke the UI each second solely to update invisible text. | Stop display-only ticks while hidden. Keep independent power scheduling active; use deadline-driven callbacks for session caps and wake-alarm cleanup. Recalculate after clock-change/resume notifications. |
| Persistence | Several command/event paths serialized identical settings and rewrote both settings and signature files. | Skip disk writes after an identical successful save. Failed writes remain retryable. |
| Process monitoring | Current-process enumeration left one `Process` object undisposed; later CPU access errors abandoned monitoring. | Dispose the object and fall back to exit-only monitoring if CPU access fails with a Win32 error. |
| Shutdown | Synchronous disposal could wait for an async cleanup continuation captured on the blocked UI thread. | Run the worker-wait continuation without capturing the UI synchronization context. |

Continuous execution-state requests remain set until changed. The implementation
follows [Microsoft's SetThreadExecutionState documentation](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-setthreadexecutionstate).

## Audit coverage and remaining recommendations

1. **Done (DPAPI key in 3.0.0; interrupted saves are finished on load in 3.1.1) — settings consistency/security:** `AppSettingsStore` replaces JSON and
   its signature in two separate renames; the pair is not atomic across crashes.
   The HMAC key is derived from discoverable machine/user names and a constant,
   and an absent signature is accepted. Treat it as a corruption check, not a
   security boundary. Next change: a versioned single-file envelope with one
   atomic replacement and a last-known-good backup; separately decide whether
   any authenticated-settings threat model is actually needed.
2. **Done in 3.0.4 — scheduler error reporting:** scheduled power-action exceptions are
   written only to the console, then the schedule is cleared. Return explicit
   success/failure events so users see why sleep/hibernate/shutdown failed.
3. **Done in 3.0.4 (wall-clock basis, UTC deadline, re-armed on clock change/resume) — clock changes:** caps and engine deadlines now re-evaluate after
   time changes/resume, but `PowerActionScheduler` still uses a relative
   `Task.Delay` for a stored local timestamp. Define whether countdowns follow
   elapsed time or wall time, then keep display, persistence, and execution on
   that same basis. Add explicit DST/clock-adjustment tests.
4. **Done in 3.1.1 (events carry their watch's ID) — stale process events:** completion is queued to the dispatcher
   without a session identity. A completion queued just before Stop could apply
   to a newly started session. Add a generation/session ID to progress and
   completion events and reject events from older sessions.
5. **Done in 3.1.1 (unavailable readings pause the idle clock) — download detection failures:** a detector exception becomes a zero
   speed sample. Extended sampling failures can look like downloads finishing.
   Distinguish unavailable measurements from zero traffic before end actions.
6. **Done in 3.0.4 (worker thread, newest refresh wins) — process-picker responsiveness:** `GetRunningTasks` enumerates all
   processes and window titles synchronously on the UI thread. Refresh on a
   background task, cancel stale results, and expose a loading state. This is an
   interaction-latency improvement rather than a continuous CPU saving.
7. **Medium — screen-off capability:** capability/policy detection is static for
   the process lifetime. Recheck after relevant power-policy changes and verify
   behavior on both S3 and Modern Standby hardware. Blackout is a visual cover,
   not equivalent to physically powering off the panel.
8. **Low — cooldown semantics:** `_lastReleaseUtc` is cleared whenever awake is
   enabled, so the current release cooldown does not provide a useful minimum
   hold duration after reactivation. Define and test intended semantics before
   changing this power-control behavior.
9. **Low — release reproducibility/diagnostics:** `WPF-UI` is pinned to 4.2.1 as
   of 3.1.1. Still open: keep a
   profiling build that enables diagnostics and symbols. The project comment
   overstates strong-name signing as an injection defense, and says the publish
   output is trimmed even though trimming is not enabled.
10. **Done in 3.0.2 — startup registration:** the installer offers a Startup-folder link
    while the app controls a Registry Run entry. Unify registration so turning
    off startup in the app also controls installer-created startup behavior.

Other reviewed areas: the mouse mover already uses cancellable delays rather
than a spin loop; the power scheduler uses a one-shot delay; the wake scheduler
uses a native waitable timer; tray icons and menu resources are disposed; Win32
power-capability buffers are freed. These do not need faster polling.

NuGet's vulnerability check, including transitive dependencies, reported no
known vulnerable packages from the configured nuget.org source on this date.
This is a dependency advisory result, not a security certification.

## Verification and reproduction

The console regression project links the production engine and detector source
and substitutes a recording power controller. It never sleeps/shuts down the
machine, changes its screen state, or moves the mouse.

```powershell
dotnet build SmartAwake/SmartAwake.csproj
dotnet build SmartAwake/SmartAwake.csproj -c Release
dotnet run --project SmartAwake.Tests -c Release
dotnet run --project SmartAwake.Tests -c Release -- --extended
dotnet run --project SmartAwake.Tests -c Release -- --benchmark
dotnet list SmartAwake/SmartAwake.csproj package --vulnerable --include-transitive
```

Checks cover parked idle and indefinite states, visible-metric sampling and
suspension, timed expiry, active downloads, display-mode changes, blackout state
notifications, single-thread request ownership, cancellation, disposal, and real
idle-grace timing. The extended suite deliberately takes about two minutes to
verify grace periods with elapsed time instead of changing production limits.

Remaining runtime validation: WPF frame/CPU profiling in visible and tray states,
physical sleep/resume, Modern Standby/display-off behavior, VPN/adapter churn,
and installer execution. Full native UI automation was unavailable in this
session. Release artifacts must be restarted explicitly before the running
application benefits from these changes.
