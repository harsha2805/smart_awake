using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SmartAwake;

public sealed class WakeScheduler : IDisposable
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimer(IntPtr lpTimerAttributes, bool bManualReset, string? lpTimerName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(
        IntPtr hTimer,
        [In] ref long pDueTime,
        int lPeriod,
        IntPtr pfnCompletionRoutine,
        IntPtr lpArgToCompletionRoutine,
        bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelWaitableTimer(IntPtr hTimer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private readonly object _sync = new();
    private IntPtr _timerHandle;
    private DateTime? _scheduledWakeLocal;
    private bool _disposed;

    public event EventHandler? ScheduleChanged;

    public WakeScheduler()
    {
        _timerHandle = CreateWaitableTimer(IntPtr.Zero, true, null);
        if (_timerHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Failed to create wake timer. Win32={Marshal.GetLastWin32Error()}");
        }
    }

    public DateTime? ScheduledWakeLocal
    {
        get
        {
            lock (_sync)
            {
                return _scheduledWakeLocal;
            }
        }
    }

    public void ScheduleWake(DateTime wakeAtLocal)
    {
        if (wakeAtLocal <= DateTime.Now)
        {
            throw new ArgumentException("Wake time must be in the future.", nameof(wakeAtLocal));
        }

        var dueTime = wakeAtLocal.ToUniversalTime().ToFileTimeUtc();

        lock (_sync)
        {
            ThrowIfDisposed();
            if (!SetWaitableTimer(_timerHandle, ref dueTime, 0, IntPtr.Zero, IntPtr.Zero, true))
            {
                var error = Marshal.GetLastWin32Error();
                throw new Win32Exception(error, $"Failed to schedule wake timer. Win32={error}");
            }

            _scheduledWakeLocal = wakeAtLocal;
        }

        Console.WriteLine($"[WakeScheduler] Wake scheduled for {wakeAtLocal:yyyy-MM-dd HH:mm:ss}");
        OnScheduleChanged();
    }

    public void CancelWake()
    {
        lock (_sync)
        {
            if (_disposed || _timerHandle == IntPtr.Zero)
            {
                return;
            }

            _ = CancelWaitableTimer(_timerHandle);
            _scheduledWakeLocal = null;
        }

        Console.WriteLine("[WakeScheduler] Wake schedule canceled.");
        OnScheduleChanged();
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

            if (_timerHandle != IntPtr.Zero)
            {
                _ = CancelWaitableTimer(_timerHandle);
                _ = CloseHandle(_timerHandle);
                _timerHandle = IntPtr.Zero;
            }

            _scheduledWakeLocal = null;
        }

        OnScheduleChanged();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WakeScheduler));
        }
    }

    private void OnScheduleChanged()
    {
        ScheduleChanged?.Invoke(this, EventArgs.Empty);
    }
}
