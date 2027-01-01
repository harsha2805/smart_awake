using System.Runtime.InteropServices;

namespace SmartAwake;

public sealed class AwakeController : IDisposable
{
    [Flags]
    private enum ExecutionState : uint
    {
        ES_CONTINUOUS = 0x80000000,
        ES_SYSTEM_REQUIRED = 0x00000001,
        ES_DISPLAY_REQUIRED = 0x00000002
    }

    /// <summary>What the UI/system should do after an awake-state transition.</summary>
    private enum ScreenOffAction
    {
        None,
        PowerOff,
        Blackout
    }

    private const uint WmSysCommand = 0x0112;
    private static readonly IntPtr ScMonitorPower = (IntPtr)0xF170;
    private static readonly IntPtr MonitorPowerOff = (IntPtr)2;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern ExecutionState SetThreadExecutionState(ExecutionState esFlags);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    private readonly object _sync = new();

    private bool _awakeEnabled;
    private DisplayBehaviorMode _displayMode = DisplayBehaviorMode.KeepScreenOn;
    private bool _hasBeenEnabledOnce;
    private volatile bool _screenBlackoutActive;
    private bool _disposed;
    private ExecutionState _appliedFlags;
    public event EventHandler? StateChanged;

    /// <summary>
    /// Raised when the UI should black out the screen instead of powering it off.
    /// Used on Modern Standby machines where SC_MONITORPOWER would enter standby
    /// and force the Windows sign-in screen on wake (see ScreenOffCapability).
    /// </summary>
    public event EventHandler? ScreenBlackoutRequested;

    /// <summary>
    /// Window handle that receives the monitor-off message on systems that
    /// support true power-off. Targeting our own window instead of
    /// HWND_BROADCAST avoids the broadcast lock-on-display-off policy.
    /// </summary>
    public IntPtr TargetWindowHandle { get; set; }

    /// <summary>
    /// Set by the UI while the blackout overlay is showing. While active, the
    /// display is kept powered (it is only showing black); once dismissed the
    /// normal Windows display timeout applies again.
    /// </summary>
    public bool ScreenBlackoutActive
    {
        get => _screenBlackoutActive;
        set
        {
            if (_screenBlackoutActive == value) return;
            _screenBlackoutActive = value;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// One-time reset of the Windows idle timer without establishing continuous state.
    /// Call from any thread during startup to buy time before the engine loop takes over.
    /// </summary>
    public static void ResetSystemIdleTimer()
    {
        SetThreadExecutionState(
            ExecutionState.ES_SYSTEM_REQUIRED | ExecutionState.ES_DISPLAY_REQUIRED);
    }

    /// <summary>Whether this controller is currently asking Windows to keep the display on.</summary>
    public bool IsHoldingDisplay
    {
        get { lock (_sync) return _awakeEnabled && (_appliedFlags & ExecutionState.ES_DISPLAY_REQUIRED) != 0; }
    }

    public void EnableAwake(DisplayBehaviorMode mode)
    {
        ScreenOffAction action;

        lock (_sync)
        {
            ThrowIfDisposed();
            action = ApplyAwakeState_NoLock(mode, log: true);
        }

        // Post the message so shutdown never waits for a UI thread that is
        // itself waiting for the engine to release its power request.
        switch (action)
        {
            case ScreenOffAction.PowerOff:
                var hwnd = TargetWindowHandle != IntPtr.Zero ? TargetWindowHandle : GetDesktopWindow();
                _ = PostMessage(hwnd, WmSysCommand, ScMonitorPower, MonitorPowerOff);
                Console.WriteLine("[AwakeController] Monitor powered off (no-lock capable system).");
                break;

            case ScreenOffAction.Blackout:
                ScreenBlackoutRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    public void DisableAwake()
    {
        lock (_sync)
        {
            if (_disposed || !_awakeEnabled)
            {
                return;
            }

            var result = SetThreadExecutionState(ExecutionState.ES_CONTINUOUS);
            if (result == 0)
            {
                throw new InvalidOperationException("Failed to disable awake mode via SetThreadExecutionState.");
            }

            _awakeEnabled = false;
            _appliedFlags = 0;
            Console.WriteLine("[AwakeController] Awake OFF");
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

            try
            {
                if (_awakeEnabled)
                {
                    SetThreadExecutionState(ExecutionState.ES_CONTINUOUS);
                    _awakeEnabled = false;
                    Console.WriteLine("[AwakeController] Awake OFF (dispose)");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AwakeController] Dispose warning: {ex.Message}");
            }

            _disposed = true;
        }
    }

    /// <summary>
    /// Changes the persistent power request only when its flags change.
    /// Returns the screen-off action the caller must
    /// perform outside the lock. Must be called under the lock.
    /// </summary>
    private ScreenOffAction ApplyAwakeState_NoLock(DisplayBehaviorMode mode, bool log)
    {
        var flags = ExecutionState.ES_CONTINUOUS | ExecutionState.ES_SYSTEM_REQUIRED;

        // KeepScreenOn: panel must stay on.
        // TurnScreenOffNoLock on blackout-fallback systems: the panel also stays
        // powered while the overlay covers it — a real power-off would enter
        // Modern Standby and lock the session. On capable systems the panel is
        // truly powered off, so no display request is held.
        if (mode == DisplayBehaviorMode.KeepScreenOn ||
            (mode == DisplayBehaviorMode.TurnScreenOffNoLock &&
             !ScreenOffCapability.CanPowerOffWithoutLock &&
             _screenBlackoutActive))
        {
            flags |= ExecutionState.ES_DISPLAY_REQUIRED;
        }

        if (!_awakeEnabled || flags != _appliedFlags)
        {
            var result = SetThreadExecutionState(flags);
            if (result == 0)
            {
                throw new InvalidOperationException("Failed to enable awake mode via SetThreadExecutionState.");
            }
            _appliedFlags = flags;
        }

        bool isTransition = !_awakeEnabled || _displayMode != mode;
        _awakeEnabled = true;
        _displayMode = mode;

        // Skip the screen-off on the very first enable so the screen doesn't go
        // dark the moment the app launches with this mode saved in settings.
        var wantsScreenOff = isTransition &&
                             mode == DisplayBehaviorMode.TurnScreenOffNoLock &&
                             _hasBeenEnabledOnce;

        _hasBeenEnabledOnce = true;

        if (log && isTransition)
        {
            Console.WriteLine($"[AwakeController] Awake ON ({mode.ToDisplayText()})");
        }

        if (!wantsScreenOff)
        {
            return ScreenOffAction.None;
        }

        return ScreenOffCapability.CanPowerOffWithoutLock
            ? ScreenOffAction.PowerOff
            : ScreenOffAction.Blackout;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(AwakeController));
        }
    }
}
