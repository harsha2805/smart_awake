using System.Diagnostics;

namespace SmartAwake;

public sealed record SmartAwakeStatus(
    double SpeedBytesPerSecond,
    bool IsActive,
    bool IsAwake,
    bool SmartModeEnabled,
    TimeSpan IdleDuration,
    bool KeepAwakeIndefinitely,
    DateTime? KeepAwakeUntilLocal,
    string StateText,
    bool SpeedAvailable = true)
{
    public string SpeedText => NetworkActivityDetector.FormatSpeed(SpeedBytesPerSecond);

    public string AwakeModeText
    {
        get
        {
            if (KeepAwakeIndefinitely)
            {
                return "Forced (Indefinite)";
            }

            if (KeepAwakeUntilLocal.HasValue)
            {
                return $"Forced (Until {KeepAwakeUntilLocal.Value:yyyy-MM-dd HH:mm})";
            }

            return SmartModeEnabled ? "Smart" : "Manual Off";
        }
    }
}

/// <summary>
/// Core engine that monitors activity detectors and manages system awake state.
///
/// Design: the engine loop thread is the sole owner of SetThreadExecutionState calls.
/// Public methods (SetSmartMode, SetKeepAwakeIndefinitely, etc.) only update state flags
/// and signal the loop to re-evaluate immediately. This eliminates cross-thread
/// SetThreadExecutionState issues that caused the system to sleep on startup.
/// </summary>
public sealed class SmartAwakeEngine : IDisposable
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromDays(1);

    private readonly IReadOnlyList<IActivityDetector> _detectors;
    private readonly AwakeController _controller;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _stateChanged = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private bool _networkMetricsEnabled;
    private bool _resetIdleClock;

    private Task? _loopTask;
    private bool _smartModeEnabled = true;
    private bool _isAwake;
    private bool _isActive;
    private double _lastSpeedBytesPerSecond;
    private bool _speedAvailable = true;
    private TimeSpan _idleDuration = TimeSpan.Zero;
    private bool _keepAwakeIndefinitely;
    private DateTime? _keepAwakeUntilLocal;
    private string _stateText = "IDLE";
    private SmartAwakeBehaviorOptions _behavior;
    private DisplayBehaviorMode _displayBehaviorMode = DisplayBehaviorMode.KeepScreenOn;
    private bool _disposed;

    // Only accessed from the loop thread — no lock needed.
    // Read inside the lock block alongside _isAwake for consistent cooldown checks.
    private DateTime _lastReleaseUtc = DateTime.MinValue;

    public event EventHandler<SmartAwakeStatus>? StatusChanged;

    public SmartAwakeEngine(
        IEnumerable<IActivityDetector> detectors,
        AwakeController controller,
        SmartAwakeBehaviorOptions? behaviorOptions = null)
    {
        _detectors = detectors?.ToList() ?? throw new ArgumentNullException(nameof(detectors));
        _controller = controller;
        _behavior = SmartAwakeBehaviorOptions.Sanitize(behaviorOptions);

        // Reset Windows idle timer on the calling thread as a safety net.
        // This buys time before the loop thread takes over awake management.
        AwakeController.ResetSystemIdleTimer();

        _controller.StateChanged += OnControllerStateChanged;
    }

    public bool SmartModeEnabled
    {
        get
        {
            lock (_sync)
            {
                return _smartModeEnabled;
            }
        }
    }

    public SmartAwakeBehaviorOptions GetBehaviorOptions()
    {
        lock (_sync)
        {
            return _behavior;
        }
    }

    public DisplayBehaviorMode GetDisplayBehaviorMode()
    {
        lock (_sync)
        {
            return _displayBehaviorMode;
        }
    }

    public void SetDisplayBehaviorMode(DisplayBehaviorMode mode)
    {
        if (_disposed)
        {
            return;
        }

        lock (_sync)
        {
            if (_displayBehaviorMode == mode)
            {
                return;
            }

            _displayBehaviorMode = mode;
        }

        Console.WriteLine($"[Engine] Display behavior: {mode.ToDisplayText()}");
        SignalLoop();
        PublishStatusSnapshot();
    }

    public void UpdateBehaviorOptions(SmartAwakeBehaviorOptions options)
    {
        if (_disposed)
        {
            return;
        }

        var sanitized = SmartAwakeBehaviorOptions.Sanitize(options);

        lock (_sync)
        {
            _behavior = sanitized;
        }

        Console.WriteLine(
            $"[Engine] Behavior updated: threshold={sanitized.DownloadThresholdKbps:0.##} KB/s, " +
            $"poll={sanitized.PollIntervalSeconds}s, idle={sanitized.IdleTimeoutMinutes}m, cooldown={sanitized.DisableCooldownSeconds}s");

        SignalLoop();
        PublishStatusSnapshot();
    }

    public void Start(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(SmartAwakeEngine));
        }

        // ES_CONTINUOUS belongs to an OS thread. An async continuation on the
        // thread pool cannot own it reliably. This worker blocks without using
        // CPU between polls, and releases the request on the same thread.
        _loopTask ??= Task.Factory.StartNew(() => RunLoop(cancellationToken),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void SetNetworkMetricsEnabled(bool enabled)
    {
        lock (_sync)
        {
            if (_networkMetricsEnabled == enabled) return;
            _networkMetricsEnabled = enabled;
        }
        SignalLoop();
    }

    private void OnControllerStateChanged(object? sender, EventArgs e) => SignalLoop();

    public void RefreshState() => SignalLoop();

    public Task WaitForStopAsync()
    {
        return _loopTask ?? Task.CompletedTask;
    }

    public void SetSmartMode(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        lock (_sync)
        {
            _smartModeEnabled = enabled;

            if (enabled)
            {
                _idleDuration = TimeSpan.Zero;
                _resetIdleClock = true;
                _stateText = "IDLE";
            }
            else if (!IsForceAwakeActive_NoLock())
            {
                _isActive = false;
                _idleDuration = TimeSpan.Zero;
                _stateText = "OFF";
            }
        }

        Console.WriteLine($"[Engine] Smart Mode: {(enabled ? "ON" : "OFF")}");
        SignalLoop();
        PublishStatusSnapshot();
    }

    public void SetKeepAwakeIndefinitely(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        lock (_sync)
        {
            _keepAwakeIndefinitely = enabled;

            if (enabled)
            {
                _keepAwakeUntilLocal = null;
                _isActive = true;
                _idleDuration = TimeSpan.Zero;
                _stateText = "FORCED";
            }
            else if (!_smartModeEnabled && !_keepAwakeUntilLocal.HasValue)
            {
                _isActive = false;
                _idleDuration = TimeSpan.Zero;
                _stateText = "OFF";
            }
        }

        Console.WriteLine($"[Engine] Keep awake indefinitely: {(enabled ? "ON" : "OFF")}");
        SignalLoop();
        PublishStatusSnapshot();
    }

    public void SetKeepAwakeFor(TimeSpan duration)
    {
        if (_disposed)
        {
            return;
        }

        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentException("Duration must be greater than zero.", nameof(duration));
        }

        DateTime until;

        lock (_sync)
        {
            until = DateTime.Now.Add(duration);
            _keepAwakeIndefinitely = false;
            _keepAwakeUntilLocal = until;
            _isActive = true;
            _idleDuration = TimeSpan.Zero;
            _stateText = "FORCED (TIMED)";
        }

        Console.WriteLine($"[Engine] Keep awake for duration: {duration.TotalMinutes:0} minute(s), until {until:yyyy-MM-dd HH:mm:ss}");
        SignalLoop();
        PublishStatusSnapshot();
    }

    public void ClearKeepAwakeOverride()
    {
        if (_disposed)
        {
            return;
        }

        lock (_sync)
        {
            _keepAwakeIndefinitely = false;
            _keepAwakeUntilLocal = null;

            if (!_smartModeEnabled)
            {
                _isActive = false;
                _idleDuration = TimeSpan.Zero;
                _stateText = "OFF";
            }
        }

        Console.WriteLine("[Engine] Keep-awake override cleared.");
        SignalLoop();
        PublishStatusSnapshot();
    }

    public SmartAwakeStatus GetCurrentStatus()
    {
        lock (_sync)
        {
            return BuildStatus_NoLock();
        }
    }

    private void SignalLoop()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _stateChanged.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already signaled — the loop will pick up the change.
        }
        catch (ObjectDisposedException)
        {
            // Engine disposed during signal — safe to ignore.
        }
    }

    private void RunLoop(CancellationToken externalCancellation)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(externalCancellation, _stop.Token);
        var cancellationToken = cancellation.Token;
        Console.WriteLine("[Engine] Smart Awake loop started.");

        // Immediately establish awake on the loop thread before any polling.
        // This thread will own the continuous SetThreadExecutionState from now on.
        try
        {
            DisplayBehaviorMode initialDisplayMode;
            bool initialShouldBeAwake;

            lock (_sync)
            {
                initialDisplayMode = _displayBehaviorMode;
                initialShouldBeAwake = _smartModeEnabled || IsForceAwakeActive_NoLock();
            }

            if (initialShouldBeAwake)
            {
                _controller.EnableAwake(initialDisplayMode);

                lock (_sync)
                {
                    _isAwake = true;
                }

                Console.WriteLine("[Engine] Initial awake established on loop thread.");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Engine] Initial awake failed: {ex.Message}");
        }

        var lastEvaluation = Stopwatch.GetTimestamp();
        var wasMonitoring = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            var behavior = _behavior;
            var evaluationFailed = false;

            try
            {
                // Measure actual elapsed time for accurate idle tracking.
                var nowUtc = DateTime.UtcNow;
                var now = Stopwatch.GetTimestamp();
                var elapsed = Stopwatch.GetElapsedTime(lastEvaluation, now);
                lastEvaluation = now;
                bool monitorNetwork;
                lock (_sync)
                {
                    monitorNetwork = _smartModeEnabled || _networkMetricsEnabled;
                }
                // Reset the sample baseline on resuming so traffic accumulated
                // while monitoring was suspended is not treated as current work.
                double? speed = monitorNetwork ? GetTotalDownloadSpeed() : 0;
                if (monitorNetwork && !wasMonitoring) speed = 0;
                wasMonitoring = monitorNetwork;
                bool shouldBeAwake;
                DisplayBehaviorMode displayMode;

                lock (_sync)
                {
                    behavior = _behavior;
                    // Check in the same lock as evaluation: Start may arrive
                    // while a detector read is in progress.
                    if (_resetIdleClock)
                    {
                        elapsed = TimeSpan.Zero;
                        _resetIdleClock = false;
                    }
                    _lastSpeedBytesPerSecond = speed ?? 0;
                    _speedAvailable = speed.HasValue;
                    displayMode = _displayBehaviorMode;

                    // Expire timed force override
                    if (_keepAwakeUntilLocal.HasValue && DateTime.Now >= _keepAwakeUntilLocal.Value)
                    {
                        Console.WriteLine("[Engine] Timed keep-awake session ended.");
                        _keepAwakeUntilLocal = null;
                    }

                    shouldBeAwake = EvaluateDesiredState_NoLock(speed, behavior, elapsed);

                    // Apply cooldown: prevent rapid awake→sleep transitions.
                    // If we released recently and want to release again, keep awake a bit longer.
                    if (!shouldBeAwake && _isAwake &&
                        _lastReleaseUtc != DateTime.MinValue &&
                        nowUtc - _lastReleaseUtc < TimeSpan.FromSeconds(behavior.DisableCooldownSeconds))
                    {
                        Console.WriteLine("[Engine] Release skipped due to cooldown.");
                        shouldBeAwake = true;
                    }
                }

                // Apply awake state — all SetThreadExecutionState calls happen here,
                // on this loop thread only.
                ApplyAwakeState(shouldBeAwake, displayMode);

                var status = GetCurrentStatus();

                System.Diagnostics.Debug.WriteLine(
                    $"[Engine] Speed={status.SpeedText} | " +
                    $"Status={status.StateText} | " +
                    $"Awake={(status.IsAwake ? "ON" : "OFF")} | " +
                    $"Idle={status.IdleDuration.TotalSeconds:0}s");

                PublishStatus(status);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                evaluationFailed = true;
                Console.WriteLine($"[Engine] Loop error: {ex.Message}");
            }

            // Wait for poll interval or until signaled by a state change.
            try
            {
                TimeSpan wait;
                lock (_sync)
                {
                    wait = _smartModeEnabled || _networkMetricsEnabled
                        ? TimeSpan.FromSeconds(_behavior.PollIntervalSeconds)
                        : Timeout.InfiniteTimeSpan;
                    // Retry transient power API failures even when no metrics
                    // consumer would otherwise wake the worker again.
                    if (evaluationFailed) wait = TimeSpan.FromSeconds(_behavior.PollIntervalSeconds);
                    if (_keepAwakeUntilLocal is { } deadline)
                    {
                        var remaining = deadline - DateTime.Now;
                        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
                        if (wait == Timeout.InfiniteTimeSpan || remaining < wait) wait = remaining;
                    }
                    // SemaphoreSlim.Wait rejects timeouts above ~24.8 days, which a
                    // clock set far back can produce; the loop just re-checks daily.
                    if (wait > MaxWait) wait = MaxWait;
                }
                _stateChanged.Wait(wait, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        // Cleanup: release awake state on shutdown.
        try
        {
            _controller.DisableAwake();

            lock (_sync)
            {
                _isAwake = false;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Engine] Shutdown warning: {ex.Message}");
        }

        PublishStatusSnapshot();
        Console.WriteLine("[Engine] Smart Awake loop stopped.");
    }

    /// <summary>
    /// Evaluates the desired awake state based on current flags and activity.
    /// Updates internal state fields (_isActive, _idleDuration, _stateText).
    /// Must be called under _sync lock.
    /// </summary>
    private bool EvaluateDesiredState_NoLock(
        double? speed,
        SmartAwakeBehaviorOptions behavior,
        TimeSpan elapsed)
    {
        // Priority 1: Force override (indefinite or timed)
        if (IsForceAwakeActive_NoLock())
        {
            _isActive = true;
            _idleDuration = TimeSpan.Zero;
            _stateText = _keepAwakeIndefinitely ? "FORCED" : "FORCED (TIMED)";
            return true;
        }

        // Priority 2: Smart mode
        if (_smartModeEnabled)
        {
            if (speed > behavior.DownloadThresholdBytesPerSecond)
            {
                if (_stateText != "ACTIVE")
                {
                    Console.WriteLine("[Engine] State changed: ACTIVE");
                }

                _isActive = true;
                _idleDuration = TimeSpan.Zero;
                _stateText = "ACTIVE";
                return true;
            }

            // Below threshold — accumulate idle time using actual elapsed time.
            if (_stateText != "IDLE")
            {
                Console.WriteLine("[Engine] State changed: IDLE");
            }

            _isActive = false;
            // A failed reading is unknown, not quiet: pause the idle clock rather
            // than let it pass for a finished download.
            if (speed.HasValue) _idleDuration += elapsed;
            _stateText = "IDLE";

            // Keep awake during the idle grace period.
            return _idleDuration <= TimeSpan.FromMinutes(behavior.IdleTimeoutMinutes);
        }

        // Priority 3: Smart mode is off, no force override
        _isActive = false;
        _idleDuration = TimeSpan.Zero;
        _stateText = "OFF";
        return false;
    }

    /// <summary>
    /// Applies the desired awake state via the controller.
    /// Only called from the loop thread.
    /// </summary>
    private void ApplyAwakeState(bool shouldBeAwake, DisplayBehaviorMode displayMode)
    {
        bool wasAwake;

        lock (_sync)
        {
            wasAwake = _isAwake;
        }

        if (shouldBeAwake)
        {
            // The controller only changes the persistent request when needed.
            _controller.EnableAwake(displayMode);

            lock (_sync)
            {
                _isAwake = true;
            }

            _lastReleaseUtc = DateTime.MinValue;
        }
        else if (wasAwake)
        {
            _controller.DisableAwake();

            lock (_sync)
            {
                _isAwake = false;
            }

            _lastReleaseUtc = DateTime.UtcNow;
        }
    }

    private bool IsForceAwakeActive_NoLock()
    {
        return _keepAwakeIndefinitely || _keepAwakeUntilLocal.HasValue;
    }

    /// <summary>Total bytes/sec, or null when any detector couldn't measure.</summary>
    private double? GetTotalDownloadSpeed()
    {
        double totalBytesPerSecond = 0;
        var available = true;

        foreach (var detector in _detectors)
        {
            try
            {
                if (detector.GetDownloadSpeed() is { } speed && double.IsFinite(speed) && speed >= 0)
                    totalBytesPerSecond += speed;
                else
                    available = false;
            }
            catch (Exception ex)
            {
                available = false;
                Console.WriteLine($"[Engine] Detector '{detector.Name}' error: {ex.Message}");
            }
        }

        // Traffic one detector did see still counts as activity.
        return available || totalBytesPerSecond > 0 ? totalBytesPerSecond : null;
    }

    private SmartAwakeStatus BuildStatus_NoLock()
    {
        return new SmartAwakeStatus(
            SpeedBytesPerSecond: _lastSpeedBytesPerSecond,
            IsActive: _isActive,
            IsAwake: _isAwake,
            SmartModeEnabled: _smartModeEnabled,
            IdleDuration: _idleDuration,
            KeepAwakeIndefinitely: _keepAwakeIndefinitely,
            KeepAwakeUntilLocal: _keepAwakeUntilLocal,
            StateText: _stateText,
            SpeedAvailable: _speedAvailable);
    }

    private void PublishStatusSnapshot()
    {
        SmartAwakeStatus status;

        lock (_sync)
        {
            status = BuildStatus_NoLock();
        }

        PublishStatus(status);
    }

    private void PublishStatus(SmartAwakeStatus status)
    {
        StatusChanged?.Invoke(this, status);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _stop.Cancel();
        _loopTask?.GetAwaiter().GetResult();
        _disposed = true;
        _controller.StateChanged -= OnControllerStateChanged;

        foreach (var detector in _detectors)
        {
            detector.Dispose();
        }

        _controller.Dispose();
        _stateChanged.Dispose();
        _stop.Dispose();
    }
}
