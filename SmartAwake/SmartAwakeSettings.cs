namespace SmartAwake;

public sealed class SmartAwakeSettings
{
    public AppThemeMode AppearanceTheme { get; set; } = AppThemeMode.System;
    public AccentChoice Accent { get; set; } = AccentChoice.Terracotta;
    public bool SmartModeEnabled { get; set; } = true;
    public bool KeepAwakeIndefinitely { get; set; }
    public DateTime? KeepAwakeUntilLocal { get; set; }
    public DateTime? WakeAtLocal { get; set; }
    public ScheduledPowerAction? PowerAction { get; set; }
    public DateTime? PowerActionAtLocal { get; set; }
    public bool StartWithWindows { get; set; }
    public DisplayBehaviorMode DisplayMode { get; set; } = DisplayBehaviorMode.KeepScreenOn;

    public double DownloadThresholdKbps { get; set; } = SmartAwakeBehaviorOptions.Default.DownloadThresholdKbps;
    public int PollIntervalSeconds { get; set; } = SmartAwakeBehaviorOptions.Default.PollIntervalSeconds;
    public int IdleTimeoutMinutes { get; set; } = SmartAwakeBehaviorOptions.Default.IdleTimeoutMinutes;
    public int DisableCooldownSeconds { get; set; } = SmartAwakeBehaviorOptions.Default.DisableCooldownSeconds;

    public bool ShowWindowOnStart { get; set; } = true;
    public bool OpenMaximizedOnStart { get; set; }
    public bool RememberIndefiniteHold { get; set; }
    // "Keep awake" can end itself at a clock time (HH:mm) instead of running until stopped.
    public bool HoldUntilEnabled { get; set; }
    public string HoldUntilTime { get; set; } = "18:00";
    public bool LowMemoryMode { get; set; }

    // Screensaver. Off until chosen: it leaves the PC unlocked and, plugged in, awake.
    public bool ScreensaverEnabled { get; set; }
    public int ScreensaverMinutes { get; set; } = 5;
    public bool ScreensaverKeepsPcOn { get; set; } = true;
    public List<ScreensaverMonitorSettings> ScreensaverMonitors { get; set; } = [];

    public int MouseSimMinSeconds { get; set; } = 5;
    public int MouseSimMaxSeconds { get; set; } = 15;

    // Global stop-mouse hotkey (Win32 modifier flags + virtual-key code).
    // Default: Ctrl + Alt + M  (MOD_CONTROL | MOD_ALT, VK 'M').
    public uint StopMouseHotkeyModifiers { get; set; } = HotkeyUtil.DefaultModifiers;
    public uint StopMouseHotkeyVirtualKey { get; set; } = HotkeyUtil.DefaultVirtualKey;

    // ── v2: session configuration ──
    public MainMode SelectedMainMode { get; set; } = MainMode.StayAwakeUntilCondition;
    public StayAwakeCondition AwakeCondition { get; set; } = StayAwakeCondition.DownloadsFinish;
    public SessionEndAction EndAction { get; set; } = SessionEndAction.AllowSleep;
    public double TaskCpuThresholdPercent { get; set; } = 5;
    public int TaskIdleMinutes { get; set; } = 5;
    public int PowerTimerMinutes { get; set; } = 30;
    public bool PowerTimerFollowsClock { get; set; } = true;

    // Optional max-duration safety cap for the stay-awake-until-condition mode.
    public bool UseMaxDurationCap { get; set; }
    public double MaxDurationHours { get; set; } = 2;
}

