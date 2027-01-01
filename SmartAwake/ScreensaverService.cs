using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace SmartAwake;

/// <summary>
/// Runs the screensaver: watches for idle time, shows one window per monitor, and closes
/// them on input. Lives on the UI thread. While waiting it checks only when something could
/// be due (at most every 30 seconds), so an enabled screensaver costs nothing noticeable.
/// </summary>
public sealed class ScreensaverService : IDisposable
{
    private static readonly TimeSpan ShowingCheck = TimeSpan.FromMilliseconds(200);

    private readonly Func<ScreensaverOptions> _options;
    private readonly Func<bool> _appHoldsDisplay;
    private readonly Func<bool> _isSuppressed;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly ScreensaverPowerRequest _power = new();
    private readonly List<ScreensaverWindow> _windows = [];
    private ScreensaverDismissal? _dismissal;
    private uint _lastBlockedTick = ScreensaverSystem.Now;
    private uint? _sleepAllowedAtInput;
    private uint _lastPowerCheck;
    private bool _locked;
    private bool _disposed;

    /// <param name="appHoldsDisplay">Whether the app's own session keeps the display on, which hides other programs' requests.</param>
    /// <param name="isSuppressed">Whether something in the app itself is in the way, such as the blackout overlay. Only stops the automatic start.</param>
    public ScreensaverService(Func<ScreensaverOptions> options, Func<bool> appHoldsDisplay, Func<bool> isSuppressed)
    {
        _options = options;
        _appHoldsDisplay = appHoldsDisplay;
        _isSuppressed = isSuppressed;
        _timer.Tick += (_, _) => Check();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public bool IsShowing => _windows.Count > 0;

    /// <summary>Whether the PC is currently kept on by the screensaver.</summary>
    public bool IsHoldingPower => _power.IsHeld;

    /// <summary>Call after any option changes.</summary>
    public void Refresh()
    {
        if (_disposed) return;
        if (!IsShowing) Check();
    }

    public void StartNow()
    {
        if (!_disposed && !_locked) Show();
    }

    /// <summary>
    /// A session ended with "allow sleep": stop keeping the PC on until someone uses it
    /// again, or the screensaver would undo what was asked for.
    /// </summary>
    public void AllowSleep()
    {
        _sleepAllowedAtInput = ScreensaverSystem.LastInputTick;
        _power.Set(false);
    }

    public void Stop()
    {
        if (!IsShowing) return;
        var windows = _windows.ToArray();
        _windows.Clear();
        _dismissal = null;
        _power.Set(false);
        foreach (var window in windows) window.Close();
        // Count idle time afresh, or a screensaver closed by anything but input would reopen at once.
        _lastBlockedTick = ScreensaverSystem.Now;
        Schedule(TimeSpan.FromSeconds(1));
    }

    private void Check()
    {
        _timer.Stop();
        if (_disposed) return;

        var inputTick = ScreensaverSystem.LastInputTick;
        if (_sleepAllowedAtInput is { } allowedAt && allowedAt != inputTick) _sleepAllowedAtInput = null;

        if (IsShowing)
        {
            CheckShowing(inputTick);
            return;
        }

        var options = _options();
        if (!options.Enabled)
        {
            _power.Set(false);
            return; // no timer at all while it's off; Refresh starts it again
        }

        var now = ScreensaverSystem.Now;
        var idle = TimeSpan.FromMilliseconds(Math.Min(unchecked(now - inputTick), unchecked(now - _lastBlockedTick)));
        var pluggedIn = ScreensaverSystem.IsPluggedIn;
        var timeout = ScreensaverSystem.WindowsDisplayTimeout(pluggedIn);

        // Only ask what's on screen once it matters.
        var due = idle >= ScreensaverPolicy.HoldFrom(options.Delay, timeout);
        var blocked = due && IsBlocked();
        if (blocked) _lastBlockedTick = now;

        var decision = ScreensaverPolicy.Decide(new ScreensaverSnapshot(
            idle, options.Delay, blocked, MayHold(options, pluggedIn), timeout));

        if (decision.Start)
        {
            Show();
            return;
        }

        _power.Set(decision.Hold);
        Schedule(decision.NextCheck);
    }

    private void CheckShowing(uint inputTick)
    {
        var cursor = Forms.Cursor.Position;
        if (_dismissal!.ShouldClose(inputTick, cursor.X, cursor.Y, ScreensaverSystem.Now))
        {
            Stop();
            return;
        }

        // Plugging in or unplugging changes whether the PC is kept on.
        if (unchecked(ScreensaverSystem.Now - _lastPowerCheck) >= 5000) UpdatePowerWhileShowing();
        Schedule(ShowingCheck);
    }

    private void UpdatePowerWhileShowing()
    {
        _lastPowerCheck = ScreensaverSystem.Now;
        _power.Set(MayHold(_options(), ScreensaverSystem.IsPluggedIn));
    }

    private bool MayHold(ScreensaverOptions options, bool pluggedIn) =>
        options.KeepPcOn && pluggedIn && _sleepAllowedAtInput is null;

    private bool IsBlocked() =>
        _locked || _isSuppressed() || ScreensaverSystem.IsFullscreenAppActive() ||
        // Only readable while this app doesn't hold the display itself. Once the screensaver has claimed
        // it, letting go to look again could make Windows turn the display off, and lock the PC.
        (!_appHoldsDisplay() && !_power.IsHeld && ScreensaverSystem.IsDisplayHeldOn());

    private void Show()
    {
        if (IsShowing) return;

        var options = _options();
        var reduced = RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly || RenderCapability.Tier >> 16 == 0;
        foreach (var monitor in ScreensaverSystem.GetMonitors())
        {
            var saved = options.Monitors.FirstOrDefault(m => m.DevicePath == monitor.DevicePath);
            var window = new ScreensaverWindow(monitor.Bounds, saved?.Style ?? ScreensaverStyle.Shapes, saved?.IsOled ?? false, reduced);
            // A key, click or monitor change closes all of them through Check; Alt+F4 on one does too.
            window.Closed += (_, _) => Stop();
            _windows.Add(window);
            window.Show();
        }

        // Takes the keyboard where Windows allows it, so the key that closes it doesn't reach another app.
        if (_windows.Count > 0) _ = _windows[0].Activate();

        var cursor = Forms.Cursor.Position;
        _dismissal = new ScreensaverDismissal(ScreensaverSystem.LastInputTick, cursor.X, cursor.Y, ScreensaverSystem.Now);
        UpdatePowerWhileShowing();
        Schedule(ShowingCheck);
    }

    private void Schedule(TimeSpan delay)
    {
        _timer.Stop();
        if (_disposed) return;
        _timer.Interval = delay;
        _timer.Start();
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect:
                _locked = true;
                Stop();
                _power.Set(false);
                break;
            case SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect:
                _locked = false;
                _lastBlockedTick = ScreensaverSystem.Now;
                break;
        }
    });

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        if (e.Mode == PowerModes.StatusChange) return;
        Stop();
        _lastBlockedTick = ScreensaverSystem.Now;
    });

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        if (!IsShowing) return;
        Stop();
        StartNow();
    });

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        _timer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _power.Dispose();
    }
}
