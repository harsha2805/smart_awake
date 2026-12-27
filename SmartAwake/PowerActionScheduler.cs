using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SmartAwake;

public sealed class PowerActionScheduler : IDisposable
{
    [DllImport("PowrProf.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    // Longest single wait; Task.Delay rejects delays over ~49 days.
    private static readonly TimeSpan MaxWaitChunk = TimeSpan.FromDays(1);

    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private ScheduledPowerAction? _scheduledAction;
    // The deadline is held two ways, kept in sync by Rearm: as a wall-clock instant
    // (UTC, so daylight-saving shifts don't move it) and as a tick-count deadline
    // (elapsed time since boot, including sleep, unaffected by clock changes).
    // FollowSystemClock picks which one is authoritative when the clock changes.
    private DateTime? _scheduledAtUtc;
    private long _scheduledAtTick;
    private bool _followSystemClock = true;
    private bool _disposed;

    public event EventHandler? ScheduleChanged;

    /// <summary>Raised on a background thread when a due action couldn't run.</summary>
    public event EventHandler<PowerActionFailedEventArgs>? ActionFailed;

    /// <summary>
    /// True: the action fires at the scheduled Windows clock time, so changing the
    /// clock moves the countdown. False: it fires after the scheduled duration of
    /// real time, whatever the clock says. Changing it keeps the current countdown.
    /// </summary>
    public bool FollowSystemClock
    {
        get
        {
            lock (_sync)
            {
                return _followSystemClock;
            }
        }
        set
        {
            lock (_sync)
            {
                if (_followSystemClock == value) return;
                _followSystemClock = value;

                // Both deadlines agree right now; restart the wait on the new basis.
                if (!_disposed && _scheduledAction is { } action && _scheduledAtUtc is { } runAtUtc)
                {
                    ArmLocked(action, runAtUtc);
                }
            }
        }
    }

    public ScheduledPowerAction? ScheduledAction
    {
        get
        {
            lock (_sync)
            {
                return _scheduledAction;
            }
        }
    }

    public DateTime? ScheduledAtLocal
    {
        get
        {
            lock (_sync)
            {
                return _scheduledAtUtc?.ToLocalTime();
            }
        }
    }

    public void ScheduleAt(ScheduledPowerAction action, DateTime runAtLocal)
    {
        var runAtUtc = runAtLocal.ToUniversalTime();
        if (runAtUtc <= DateTime.UtcNow)
        {
            throw new ArgumentException("Scheduled time must be in the future.", nameof(runAtLocal));
        }

        lock (_sync)
        {
            ThrowIfDisposed();
            ArmLocked(action, runAtUtc);
        }

        Console.WriteLine($"[PowerActionScheduler] Scheduled {action.ToDisplayText()} at {runAtLocal:yyyy-MM-dd HH:mm:ss}");
        OnScheduleChanged();
    }

    public void ScheduleAfter(ScheduledPowerAction action, TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero)
        {
            throw new ArgumentException("Delay must be greater than zero.", nameof(delay));
        }

        ScheduleAt(action, DateTime.Now.Add(delay));
    }

    /// <summary>
    /// Re-syncs the two deadlines from the authoritative one and restarts the wait.
    /// Call after the system clock changes or the PC resumes, so the action fires
    /// when the countdown shows; a deadline that has already passed runs immediately.
    /// </summary>
    public void Rearm()
    {
        bool changed;
        lock (_sync)
        {
            if (_disposed || _scheduledAction is not { } action || _scheduledAtUtc is not { } runAtUtc)
            {
                return;
            }

            if (!_followSystemClock)
            {
                runAtUtc = DateTime.UtcNow + TimeSpan.FromMilliseconds(_scheduledAtTick - Environment.TickCount64);
            }

            changed = runAtUtc != _scheduledAtUtc;
            ArmLocked(action, runAtUtc);
        }

        // The countdown's clock time moved; let the UI and saved settings catch up.
        if (changed) OnScheduleChanged();
    }

    public void Cancel()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            CancelLocked(log: true);
        }

        OnScheduleChanged();
    }

    private void ArmLocked(ScheduledPowerAction action, DateTime runAtUtc)
    {
        CancelLocked(log: false);

        _cts = new CancellationTokenSource();
        _scheduledAction = action;
        _scheduledAtUtc = runAtUtc;
        _scheduledAtTick = Environment.TickCount64 + (long)(runAtUtc - DateTime.UtcNow).TotalMilliseconds;
        var followClock = _followSystemClock;
        var runAtTick = _scheduledAtTick;
        var token = _cts.Token;

        _ = Task.Run(() => RunScheduledActionAsync(action, followClock, runAtUtc, runAtTick, token));
    }

    private async Task RunScheduledActionAsync(ScheduledPowerAction action, bool followClock, DateTime runAtUtc, long runAtTick, CancellationToken token)
    {
        TimeSpan Remaining() => followClock
            ? runAtUtc - DateTime.UtcNow
            : TimeSpan.FromMilliseconds(runAtTick - Environment.TickCount64);

        try
        {
            TimeSpan remaining;
            while ((remaining = Remaining()) > TimeSpan.Zero)
            {
                await Task.Delay(remaining < MaxWaitChunk ? remaining : MaxWaitChunk, token);
            }
        }
        catch (OperationCanceledException)
        {
            // Canceled, replaced, or re-armed: whoever did that owns the schedule now.
            return;
        }

        // Claim the schedule before acting. Sleep/hibernate block until resume, and
        // the resume re-arm must find nothing left to run, or it would fire again.
        lock (_sync)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            _cts?.Dispose();
            _cts = null;
            _scheduledAction = null;
            _scheduledAtUtc = null;
        }

        OnScheduleChanged();

        try
        {
            Console.WriteLine($"[PowerActionScheduler] Executing {action.ToDisplayText()} action.");
            ExecuteAction(action);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PowerActionScheduler] Execution error: {ex.Message}");
            ActionFailed?.Invoke(this, new PowerActionFailedEventArgs(action, ex.Message));
        }
    }

    /// <summary>
    /// Runs a power action immediately, outside any schedule. Sleep and
    /// hibernate block the calling thread until the machine resumes, so
    /// call this from a background thread.
    /// </summary>
    public static void ExecuteNow(ScheduledPowerAction action) => ExecuteAction(action);

    private static void ExecuteAction(ScheduledPowerAction action)
    {
        switch (action)
        {
            case ScheduledPowerAction.Sleep:
                if (!SetSuspendState(false, false, false))
                {
                    throw new InvalidOperationException("Failed to put the system to sleep.");
                }
                break;

            case ScheduledPowerAction.Hibernate:
                if (!SetSuspendState(true, false, false))
                {
                    throw new InvalidOperationException("Failed to hibernate the system.");
                }
                break;

            case ScheduledPowerAction.ShutDown:
                using (var process = Process.Start(new ProcessStartInfo
                {
                    // Full path: a bare name is searched in the app's own folder
                    // first, so a planted shutdown.exe beside a portable copy would run.
                    FileName = System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                    Arguments = "/s /t 0",
                    CreateNoWindow = true,
                    UseShellExecute = false
                }))
                {
                    if (process is null)
                    {
                        throw new InvalidOperationException("Failed to start shutdown command.");
                    }
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelLocked(log: false);
        }

        OnScheduleChanged();
    }

    private void CancelLocked(bool log)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        if (log && _scheduledAction.HasValue)
        {
            Console.WriteLine("[PowerActionScheduler] Scheduled power action canceled.");
        }

        _scheduledAction = null;
        _scheduledAtUtc = null;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(PowerActionScheduler));
        }
    }

    private void OnScheduleChanged()
    {
        ScheduleChanged?.Invoke(this, EventArgs.Empty);
    }
}

public sealed class PowerActionFailedEventArgs(ScheduledPowerAction action, string message) : EventArgs
{
    public ScheduledPowerAction Action { get; } = action;
    public string Message { get; } = message;
}
