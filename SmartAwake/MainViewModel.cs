using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace SmartAwake;

/// <summary>
/// v2 orchestrator. The UI is built around two mutually exclusive modes:
///
///  1. "Stay awake until…"  — hold the PC awake until downloads finish or a
///     watched process finishes (exits or goes CPU-idle), then run a
///     user-chosen end action (allow sleep / sleep / hibernate / shut down).
///  2. "Power timer"        — sleep/hibernate/shut down after a countdown,
///     holding the PC awake until the timer fires.
///
/// The mouse mover is an independent toggle that can run alongside either mode.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _cts = new();

    private readonly AppSettingsStore _settingsStore = new();
    private readonly StartupManager _startupManager = new();
    private readonly AwakeController _awakeController = new();
    private readonly List<IActivityDetector> _detectors;
    private readonly SmartAwakeEngine _engine;
    private readonly WakeScheduler? _wakeScheduler;
    private readonly PowerActionScheduler _powerActionScheduler;
    private readonly MouseSimulator _mouseSimulator = new();
    private readonly ProcessActivityMonitor _taskMonitor = new();

    private readonly DispatcherTimer _countdownTimer;
    private bool _isPresentationActive;

    private Task? _shutdownTask;
    private bool _isRestoringSettings;
    private bool _suppressStartupUpdate;
    private bool _suppressDisplayModeUpdate;

    // ── Mode selection ──
    private MainMode _selectedMainMode = MainMode.StayAwakeUntilCondition;
    private StayAwakeCondition _selectedCondition = StayAwakeCondition.DownloadsFinish;
    private SessionEndAction _selectedEndAction = SessionEndAction.AllowSleep;

    // ── Indefinite hold state ──
    private bool _isIndefiniteActive;
    private DateTime? _indefiniteStartedAtLocal;
    // Optional end time: the hold releases itself at this clock time.
    private bool _useHoldUntil;
    private string _holdUntilTimeInput = "18:00";
    private DateTime? _indefiniteUntilLocal;

    // ── Stay-awake session state ──
    private bool _isSessionActive;
    private StayAwakeCondition _activeSessionCondition;
    private SessionEndAction _activeEndAction;
    private double _activeThresholdKbps;
    private int _activeIdleTimeoutMinutes;
    private string _activeTaskName = string.Empty;
    private double _activeCpuThresholdPercent;
    private int _activeTaskIdleMinutes;

    // ── Max-duration safety cap (forces the end action if the condition
    //    hasn't finished within a chosen time) ──
    private bool _useMaxDurationCap;
    private string _maxDurationHoursInput = "2";
    private DateTime? _activeMaxDeadlineLocal;

    // ── Download condition inputs ──
    private string _thresholdKbpsInput = "100";
    private string _idleTimeoutInput = "3";

    // ── Task condition inputs / live readout ──
    private RunningTaskInfo? _selectedTask;
    private string _taskCpuThresholdInput = "5";
    private string _taskIdleMinutesInput = "5";
    private string _taskCpuText = "--";
    private string _sessionStatusText = string.Empty;

    // ── Engine status mirror ──
    private double _downloadSpeed;
    private string _engineStateText = "OFF";
    private string _idleTime = "0s";
    private bool _isAwake;

    // ── Power timer ──
    private ScheduledPowerAction _selectedPowerAction = ScheduledPowerAction.Sleep;
    private string _powerAfterMinutesInput = "30";
    private TimeSpan? _powerPausedRemaining;
    private ScheduledPowerAction? _powerPausedAction;

    // ── Wake alarm (settings flyout) ──
    private DateTime _wakeScheduleDate = DateTime.Today;
    private string _wakeScheduleTime = DateTime.Now.AddMinutes(30).ToString("HH:mm", CultureInfo.InvariantCulture);
    private string _wakeScheduleText = "Not scheduled";

    // ── Mouse mover ──
    private string _mouseSimMinInput = "5";
    private string _mouseSimMaxInput = "15";
    private bool _mouseSimRunning;

    // ── Global stop-mouse hotkey ──
    private uint _stopMouseHotkeyModifiers = HotkeyUtil.DefaultModifiers;
    private uint _stopMouseHotkeyVirtualKey = HotkeyUtil.DefaultVirtualKey;

    // ── Settings flyout ──
    private bool _isSettingsOpen;
    private DisplayBehaviorMode _selectedDisplayBehaviorMode = DisplayBehaviorMode.KeepScreenOn;
    private AppThemeMode _selectedTheme = AppThemeMode.System;
    private AccentChoice _selectedAccent = AccentChoice.Terracotta;

    public IReadOnlyList<AppThemeMode> AvailableThemes { get; } = Enum.GetValues<AppThemeMode>();
    public IReadOnlyList<AccentChoice> AvailableAccents { get; } = Enum.GetValues<AccentChoice>();

    /// <summary>Windows high contrast overrides the theme and accent choices while it's on.</summary>
    public bool IsHighContrast => AppThemeService.IsHighContrast;

    public AppThemeMode SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (!Enum.IsDefined(value) || !SetProperty(ref _selectedTheme, value)) return;
            AppThemeService.SetAppearance(_selectedTheme, _selectedAccent);
            PersistSettings();
        }
    }

    public AccentChoice SelectedAccent
    {
        get => _selectedAccent;
        set
        {
            if (!Enum.IsDefined(value) || !SetProperty(ref _selectedAccent, value)) return;
            AppThemeService.SetAppearance(_selectedTheme, _selectedAccent);
            PersistSettings();
        }
    }
    private bool _startWithWindows;
    private bool _showWindowOnStart = true;
    private bool _openMaximizedOnStart;
    private bool _rememberIndefiniteHold;
    private bool _lowMemoryMode;
    private bool _isLoadingTasks;
    private int _taskRefreshGeneration;
    private string _pollIntervalInput = "5";
    private string _cooldownInput = "20";

    // ── Task picker search ──
    private readonly DispatcherTimer _taskSearchDebounce;
    private string _taskSearchText = string.Empty;

    // ── Updates ──
    private bool _isCheckingForUpdates;
    private string _updateStatusText = "Check whether a newer version is available.";

    private string _lastActionMessage = "Ready";

    public MainViewModel()
    {
        // "Apps" / "Background processes" sections, as in Task Manager.
        CollectionViewSource.GetDefaultView(VisibleTasks).GroupDescriptions.Add(
            new PropertyGroupDescription(nameof(RunningTaskInfo.Category)));
        _taskSearchDebounce = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(70) };
        _taskSearchDebounce.Tick += (_, _) => FlushTaskFilter();

        StartStopSessionCommand = new RelayCommand(_ =>
        {
            if (!IsSessionActive) SetMainMode(MainMode.StayAwakeUntilCondition);
            StartStopSession();
        });
        RefreshTasksCommand = new RelayCommand(_ => RefreshRunningTasks());
        CheckForUpdatesCommand = new RelayCommand(_ => _ = CheckForUpdatesAsync());
        ToggleIndefiniteCommand = new RelayCommand(_ =>
        {
            if (!IsIndefiniteActive) SetMainMode(MainMode.StayAwakeIndefinitely);
            ToggleIndefiniteHold();
        });

        StopRunningCommand = new RelayCommand(_ => StopRunningMode());
        SetPowerMinutesCommand = new RelayCommand(minutes => PowerAfterMinutesInput = minutes?.ToString() ?? PowerAfterMinutesInput);
        SchedulePowerAfterCommand = new RelayCommand(_ =>
        {
            SetMainMode(MainMode.PowerTimer);
            SchedulePowerAfter();
        });
        CancelPowerActionCommand = new RelayCommand(_ => CancelPowerAction());
        PauseResumePowerCommand = new RelayCommand(_ => PauseResumePower());

        ScheduleWakeCommand = new RelayCommand(_ => ScheduleWake());
        CancelWakeCommand = new RelayCommand(_ => CancelWake());

        ToggleMouseSimCommand = new RelayCommand(_ => ToggleMouseSimulator());
        ApplyAdvancedSettingsCommand = new RelayCommand(_ => ApplyAdvancedSettings());
        ResetToDefaultsCommand = new RelayCommand(_ => ResetToDefaults());

        _countdownTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _countdownTimer.Tick += (_, _) => OnCountdownTick();

        _detectors =
        [
            new NetworkActivityDetector()
        ];

        _awakeController.ScreenBlackoutRequested += (_, e) => ScreenBlackoutRequested?.Invoke(this, e);

        _engine = new SmartAwakeEngine(_detectors, _awakeController);
        _engine.StatusChanged += OnEngineStatusChanged;

        _taskMonitor.ProgressChanged += OnTaskMonitorProgress;
        _taskMonitor.Completed += OnTaskMonitorCompleted;

        _powerActionScheduler = new PowerActionScheduler();
        _powerActionScheduler.ScheduleChanged += OnScheduleChanged;
        _powerActionScheduler.ActionFailed += OnPowerActionFailed;

        try
        {
            _wakeScheduler = new WakeScheduler();
            _wakeScheduler.ScheduleChanged += OnScheduleChanged;
        }
        catch (Exception ex)
        {
            _wakeScheduler = null;
            _wakeScheduleText = $"Unavailable: {ex.Message}";
            Console.WriteLine($"[WakeScheduler] Disabled: {ex.Message}");
        }

        StartScreensaverCommand = new RelayCommand(_ => ScreensaverStartRequested?.Invoke(this, EventArgs.Empty));

        LoadAndApplySettings();
        // A restored "specific task" condition needs its picker populated; the
        // SelectedCondition setter that normally does this is bypassed on load.
        if (_selectedCondition == StayAwakeCondition.SpecificTaskFinishes)
        {
            RefreshRunningTasks();
        }
        Microsoft.Win32.SystemEvents.TimeChanged += OnSystemTimeChanged;
        AppThemeService.Changed += OnAppearanceChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _engine.Start(_cts.Token);

        ApplyStatus(_engine.GetCurrentStatus());
        RefreshSchedules();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raised (on the engine thread) when the screen should be blacked out.
    /// The view shows the <see cref="ScreenBlackout"/> overlay in response.
    /// </summary>
    public event EventHandler? ScreenBlackoutRequested;

    /// <summary>Raised when the global stop-mouse hotkey changes so the view re-registers it.</summary>
    public event EventHandler? HotkeyChanged;

    public void SetScreenBlackoutActive(bool active) => _awakeController.ScreenBlackoutActive = active;

    public void SetWindowHandle(IntPtr hwnd) => _awakeController.TargetWindowHandle = hwnd;

    public void SetPresentationActive(bool active)
    {
        if (_isPresentationActive == active) return;
        _isPresentationActive = active;
        _engine.SetNetworkMetricsEnabled(active);
        if (active) OnCountdownTick();
        UpdateCountdownTimerState();
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e) => RefreshDeadlines();

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) RefreshDeadlines();
    }

    private void RefreshDeadlines()
    {
        RunOnUi(() =>
        {
            if (_shutdownTask is not null) return;
            _powerActionScheduler.Rearm();
            _engine.RefreshState();
            OnCountdownTick();
            UpdateCountdownTimerState();
        });
    }

    /// <summary>Confirms an armed power timer (action + fire time). Wired by the view.</summary>
    public Func<ScheduledPowerAction, DateTime, bool>? ConfirmPowerActionRequested { get; set; }

    /// <summary>Confirms a risky session end action (hibernate/shutdown). Wired by the view.</summary>
    public Func<string, bool>? ConfirmSessionEndRequested { get; set; }

    public Action<string>? WarningRequested { get; set; }

    /// <summary>Shows a non-warning confirmation (e.g. "You're up to date"). Wired by the view.</summary>
    public Action<string>? InfoRequested { get; set; }

    /// <summary>
    /// Asks the user whether to install an update. The bool says whether this is an
    /// installed copy (run setup) or a portable one (open the download page). Wired by the view.
    /// </summary>
    public Func<UpdateInfo, bool, bool>? ConfirmUpdateRequested { get; set; }

    /// <summary>Raised after the update installer has started; the view exits the app.</summary>
    public event EventHandler? ExitForUpdateRequested;

    // ── Commands ──

    public ICommand StartStopSessionCommand { get; }
    public ICommand RefreshTasksCommand { get; }
    public ICommand CheckForUpdatesCommand { get; }
    public ICommand ToggleIndefiniteCommand { get; }
    public ICommand SchedulePowerAfterCommand { get; }
    /// <summary>Stops whichever mode is running, from the hint on a locked column.</summary>
    public ICommand StopRunningCommand { get; }

    /// <summary>Quick-pick minutes for the power timer (the chip's CommandParameter).</summary>
    public ICommand SetPowerMinutesCommand { get; }
    public ICommand CancelPowerActionCommand { get; }
    public ICommand PauseResumePowerCommand { get; }
    public ICommand ScheduleWakeCommand { get; }
    public ICommand CancelWakeCommand { get; }
    public ICommand ToggleMouseSimCommand { get; }
    public ICommand ApplyAdvancedSettingsCommand { get; }
    public ICommand ResetToDefaultsCommand { get; }

    // ── Choice lists ──

    public IReadOnlyList<StayAwakeCondition> AvailableConditions { get; } = Enum.GetValues<StayAwakeCondition>();

    public IReadOnlyList<SessionEndAction> AvailableEndActions { get; } = Enum.GetValues<SessionEndAction>();

    public IReadOnlyList<ScheduledPowerAction> AvailablePowerActions { get; } = Enum.GetValues<ScheduledPowerAction>();

    public IReadOnlyList<DisplayBehaviorMode> AvailableDisplayBehaviorModes { get; } = Enum.GetValues<DisplayBehaviorMode>();

    /// <summary>Every listed task, groups each followed by their process rows.</summary>
    public ObservableCollection<RunningTaskInfo> RunningTasks { get; } = [];

    /// <summary>
    /// The picker's rows: <see cref="RunningTasks"/> narrowed by the search and expanded
    /// groups. Updated in place (only rows that appear or disappear change), so typing
    /// never rebuilds the whole list the way refreshing a filtered view would.
    /// </summary>
    public ObservableCollection<RunningTaskInfo> VisibleTasks { get; } = [];

    // ══════════ Mode selection (radio buttons) ══════════

    public bool IsStayAwakeModeSelected
    {
        get => _selectedMainMode == MainMode.StayAwakeUntilCondition;
        set { if (value) SetMainMode(MainMode.StayAwakeUntilCondition); }
    }

    public bool IsIndefiniteModeSelected
    {
        get => _selectedMainMode == MainMode.StayAwakeIndefinitely;
        set { if (value) SetMainMode(MainMode.StayAwakeIndefinitely); }
    }

    public bool IsPowerTimerModeSelected
    {
        get => _selectedMainMode == MainMode.PowerTimer;
        set { if (value) SetMainMode(MainMode.PowerTimer); }
    }

    private void SetMainMode(MainMode mode)
    {
        if (_selectedMainMode == mode)
        {
            return;
        }

        _selectedMainMode = mode;
        OnPropertyChanged(nameof(IsStayAwakeModeSelected));
        OnPropertyChanged(nameof(IsIndefiniteModeSelected));
        OnPropertyChanged(nameof(IsPowerTimerModeSelected));
        NotifyHeroProperties();
        PersistSettings();
    }

    /// <summary>Radios lock while a session, an indefinite hold, or the timer is armed.</summary>
    public bool CanChangeMode => !IsSessionActive && !IsPowerCountdownVisible && !IsIndefiniteActive;

    /// <summary>Shown next to the mode radios while they are locked, so the reason is clear.</summary>
    public bool IsModeLocked => !CanChangeMode;

    public string ModeLockHintText
    {
        get
        {
            if (IsSessionActive) return "Stop watching to switch modes.";
            if (IsIndefiniteActive) return "Release the hold to switch modes.";
            if (IsPowerCountdownVisible) return "Cancel the power timer to switch modes.";
            return string.Empty;
        }
    }

    // Hint shown when a locked column is clicked: what's running and how to stop it.
    public string LockHintTitle
    {
        get
        {
            if (IsSessionActive) return "Watching for work to finish";
            if (IsIndefiniteActive) return "Keep awake is on";
            if (IsPowerCountdownVisible) return "The power timer is running";
            return string.Empty;
        }
    }

    public string LockHintBody
    {
        get
        {
            if (IsSessionActive) return "Stop watching first, then you can use this instead.";
            if (IsIndefiniteActive) return "Release the hold first, then you can use this instead.";
            if (IsPowerCountdownVisible) return "Cancel the timer first, then you can use this instead.";
            return string.Empty;
        }
    }

    public string StopRunningButtonText
    {
        get
        {
            if (IsSessionActive) return "Stop watching";
            if (IsIndefiniteActive) return "Release hold";
            return "Cancel timer";
        }
    }

    private void StopRunningMode()
    {
        if (IsSessionActive)
        {
            StopSession("Session stopped");
        }
        else if (IsIndefiniteActive)
        {
            ToggleIndefiniteHold();
        }
        else if (IsPowerCountdownVisible)
        {
            CancelPowerAction();
        }
    }

    // ══════════ "Stay awake until…" card ══════════

    public StayAwakeCondition SelectedCondition
    {
        get => _selectedCondition;
        set
        {
            if (!SetProperty(ref _selectedCondition, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsDownloadConditionSelected));
            OnPropertyChanged(nameof(IsTaskConditionSelected));

            if (value == StayAwakeCondition.SpecificTaskFinishes && RunningTasks.Count == 0)
            {
                RefreshRunningTasks();
            }

            PersistSettings();
        }
    }

    public bool IsDownloadConditionSelected => _selectedCondition == StayAwakeCondition.DownloadsFinish;

    public bool IsTaskConditionSelected => _selectedCondition == StayAwakeCondition.SpecificTaskFinishes;

    public SessionEndAction SelectedEndAction
    {
        get => _selectedEndAction;
        set
        {
            if (SetProperty(ref _selectedEndAction, value))
            {
                PersistSettings();
            }
        }
    }

    public string ThresholdKbpsInput
    {
        get => _thresholdKbpsInput;
        set => SetProperty(ref _thresholdKbpsInput, value);
    }

    public string IdleTimeoutInput
    {
        get => _idleTimeoutInput;
        set => SetProperty(ref _idleTimeoutInput, value);
    }

    public RunningTaskInfo? SelectedTask
    {
        get => _selectedTask;
        set => SetProperty(ref _selectedTask, value);
    }

    /// <summary>Filters the running-task dropdown by app name, executable, window title, or PID.</summary>
    public string TaskSearchText
    {
        get => _taskSearchText;
        set
        {
            if (SetProperty(ref _taskSearchText, value ?? string.Empty))
            {
                // Fast typing coalesces into one update; clearing the box applies at once.
                _taskSearchDebounce.Stop();
                if (string.IsNullOrEmpty(_taskSearchText)) ApplyTaskFilter();
                else _taskSearchDebounce.Start();
            }
        }
    }

    public bool HasTaskSearch => !string.IsNullOrWhiteSpace(_taskSearchText);

    public bool HasNoTaskMatches => HasTaskSearch && RunningTasks.Count > 0 && VisibleTasks.Count == 0;

    public string TaskSearchSummary
    {
        get
        {
            var total = RunningTasks.Count(task => task.IsGroup);
            if (!HasTaskSearch) return $"{total} running";
            var matches = VisibleTasks.Count(task => task.IsGroup);
            return $"{matches} of {total} match";
        }
    }

    private static bool IsTaskVisible(RunningTaskInfo task, string[] terms, bool groupMatches)
    {
        // A group's processes show when it's expanded, or when the search is one of their PIDs.
        return groupMatches && (task.IsGroup || task.Parent!.IsExpanded || task.MatchesPid(terms));
    }

    /// <summary>Raised after the picker's rows change, so the view can keep a row highlighted.</summary>
    public event EventHandler? TaskFilterApplied;

    /// <summary>Applies a search still waiting on the typing debounce (e.g. before Enter picks a row).</summary>
    public void FlushTaskFilter()
    {
        if (_taskSearchDebounce.IsEnabled)
        {
            ApplyTaskFilter();
        }
    }

    /// <summary>Expands or collapses a group's process rows in the picker.</summary>
    public void ToggleTaskExpanded(RunningTaskInfo group)
    {
        if (!group.HasChildren) return;
        group.IsExpanded = !group.IsExpanded;
        ApplyTaskFilter();
    }

    /// <summary>
    /// Re-applies the search filter to the picker's list. The filter only narrows
    /// what's shown in the dropdown; <see cref="SelectedTask"/> changes when the user picks.
    /// </summary>
    private void ApplyTaskFilter()
    {
        _taskSearchDebounce.Stop();

        // Every word must appear somewhere, so "chrome down" finds a Chrome window titled "Downloads".
        var terms = _taskSearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var wanted = new List<RunningTaskInfo>(RunningTasks.Count);
        var groupMatches = false;
        foreach (var task in RunningTasks)
        {
            if (task.IsGroup) groupMatches = task.Matches(terms);
            if (IsTaskVisible(task, terms, groupMatches)) wanted.Add(task);
        }

        // Both lists keep RunningTasks' order, so one merge pass turns the current
        // rows into the wanted ones with the fewest inserts and removals.
        var wantedSet = wanted.ToHashSet();
        var i = 0;
        foreach (var task in wanted)
        {
            while (i < VisibleTasks.Count && VisibleTasks[i] != task && !wantedSet.Contains(VisibleTasks[i]))
            {
                VisibleTasks.RemoveAt(i);
            }

            if (i < VisibleTasks.Count && VisibleTasks[i] == task) i++;
            else VisibleTasks.Insert(i++, task);
        }

        while (VisibleTasks.Count > i)
        {
            VisibleTasks.RemoveAt(VisibleTasks.Count - 1);
        }

        OnPropertyChanged(nameof(HasTaskSearch));
        OnPropertyChanged(nameof(HasNoTaskMatches));
        OnPropertyChanged(nameof(TaskSearchSummary));
        TaskFilterApplied?.Invoke(this, EventArgs.Empty);
    }

    public string TaskCpuThresholdInput
    {
        get => _taskCpuThresholdInput;
        set => SetProperty(ref _taskCpuThresholdInput, value);
    }

    public string TaskIdleMinutesInput
    {
        get => _taskIdleMinutesInput;
        set => SetProperty(ref _taskIdleMinutesInput, value);
    }

    /// <summary>When on, the end action also runs after <see cref="MaxDurationHoursInput"/> hours even if the condition hasn't finished.</summary>
    public bool UseMaxDurationCap
    {
        get => _useMaxDurationCap;
        set
        {
            if (SetProperty(ref _useMaxDurationCap, value))
            {
                PersistSettings();
            }
        }
    }

    public string MaxDurationHoursInput
    {
        get => _maxDurationHoursInput;
        set => SetProperty(ref _maxDurationHoursInput, value);
    }

    /// <summary>True while a session is running with an armed time cap.</summary>
    public bool IsMaxCapArmed => IsSessionActive && _activeMaxDeadlineLocal is not null;

    public string MaxCapStatusText => IsSessionActive && _activeMaxDeadlineLocal is { } deadline
        ? $"Will {DescribeEndAction(_activeEndAction)} in {FormatCountdown(deadline - DateTime.Now)} if not finished."
        : string.Empty;

    public bool IsSessionActive
    {
        get => _isSessionActive;
        private set
        {
            if (SetProperty(ref _isSessionActive, value))
            {
                OnPropertyChanged(nameof(SessionButtonText));
                OnPropertyChanged(nameof(CanEditSessionConfig));
                NotifyHeroProperties();
            }
        }
    }

    public string SessionButtonText => IsSessionActive ? "Stop watching" : "Start watching";

    public bool CanEditSessionConfig => !IsSessionActive;

    /// <summary>Live line under the session controls while armed.</summary>
    public string SessionStatusText
    {
        get => _sessionStatusText;
        private set => SetProperty(ref _sessionStatusText, value);
    }

    /// <summary>Live CPU readout for the hero card while a task session runs.</summary>
    public string TaskCpuText
    {
        get => _taskCpuText;
        private set => SetProperty(ref _taskCpuText, value);
    }

    public bool ShowTaskCpuMetric => IsSessionActive && _activeSessionCondition == StayAwakeCondition.SpecificTaskFinishes;

    // ══════════ "Stay awake indefinitely" card ══════════

    public bool IsIndefiniteActive
    {
        get => _isIndefiniteActive;
        private set
        {
            if (SetProperty(ref _isIndefiniteActive, value))
            {
                OnPropertyChanged(nameof(IndefiniteButtonText));
                OnPropertyChanged(nameof(CanChangeMode));
                OnPropertyChanged(nameof(CanEditHoldConfig));
                OnPropertyChanged(nameof(IndefiniteStatusText));
                NotifyHeroProperties();
                UpdateCountdownTimerState();
            }
        }
    }

    public string IndefiniteButtonText => IsIndefiniteActive ? "Release hold" : "Start holding";

    public string IndefiniteStatusText
    {
        get
        {
            if (!IsIndefiniteActive) return string.Empty;
            if (_indefiniteUntilLocal is { } until)
            {
                return $"Holding awake until {FormatHoldEnd(until)} ({FormatDuration(until - DateTime.Now)} left)";
            }

            return _indefiniteStartedAtLocal is { } startedAt
                ? $"Holding awake since {startedAt:HH:mm} ({FormatDuration(DateTime.Now - startedAt)})"
                : string.Empty;
        }
    }

    /// <summary>When on, the hold releases itself at <see cref="HoldUntilTimeInput"/> instead of running until stopped.</summary>
    public bool UseHoldUntil
    {
        get => _useHoldUntil;
        set
        {
            if (SetProperty(ref _useHoldUntil, value))
            {
                OnPropertyChanged(nameof(HoldIndefinitely));
                OnPropertyChanged(nameof(HoldUntilHintText));
                OnPropertyChanged(nameof(IndefiniteButtonText));
                PersistSettings();
            }
        }
    }

    /// <summary>The "until I turn it off" radio; the other choice is <see cref="UseHoldUntil"/>.</summary>
    public bool HoldIndefinitely
    {
        get => !_useHoldUntil;
        set
        {
            // Radios only report being chosen; unchecking comes from the other radio.
            if (value) UseHoldUntil = false;
        }
    }

    /// <summary>Clock time the hold ends, e.g. "18:30" or "6:30 PM". A time already past today means tomorrow.</summary>
    public string HoldUntilTimeInput
    {
        get => _holdUntilTimeInput;
        set
        {
            if (SetProperty(ref _holdUntilTimeInput, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HoldUntilHintText));
            }
        }
    }

    /// <summary>Settings are locked while holding; release the hold to change them.</summary>
    public bool CanEditHoldConfig => !IsIndefiniteActive;

    /// <summary>Spells out when a timed hold would end, so "07:00" past midnight isn't a surprise.</summary>
    public string HoldUntilHintText
    {
        get
        {
            if (!_useHoldUntil)
            {
                return "The PC stays awake until you press “Release hold”.";
            }

            return TryResolveHoldUntil(_holdUntilTimeInput, DateTime.Now) is { } until
                ? $"The hold ends {(until.Date == DateTime.Today ? "today at " : string.Empty)}{FormatHoldEnd(until)} (in {FormatDuration(until - DateTime.Now)}). After that, the PC sleeps on its normal schedule."
                : "Type a time such as 18:30 or 6:30 PM.";
        }
    }

    // Prompts shown when a mode is selected but its action hasn't been started
    // yet — selecting the radio alone never engages anything; the user still
    // has to press the mode's button.
    public bool ShowIndefinitePrompt => IsIndefiniteModeSelected && !IsIndefiniteActive;

    public bool ShowStayAwakePrompt => IsStayAwakeModeSelected && !IsSessionActive;

    public bool ShowPowerTimerPrompt => IsPowerTimerModeSelected && !IsPowerCountdownVisible;

    private void ToggleIndefiniteHold()
    {
        try
        {
            if (IsIndefiniteActive)
            {
                ReleaseIndefiniteHold();
                SetLastActionMessage("Indefinite hold released");
            }
            else
            {
                DateTime? until = null;
                if (_useHoldUntil)
                {
                    until = TryResolveHoldUntil(_holdUntilTimeInput, DateTime.Now) ??
                        throw new InvalidOperationException("Stop time must be a time like 18:30 or 6:30 PM.");
                }

                StartIndefiniteHold(until);
                SetLastActionMessage(until is { } end
                    ? $"Holding awake until {FormatHoldEnd(end)}"
                    : "Holding awake indefinitely");
            }

            PersistSettings();
        }
        catch (Exception ex)
        {
            Warn($"Unable to change the hold: {ex.Message}");
        }
    }

    private void StartIndefiniteHold(DateTime? untilLocal)
    {
        _indefiniteStartedAtLocal = DateTime.Now;
        _indefiniteUntilLocal = untilLocal;
        IsIndefiniteActive = true;
        _engine.SetKeepAwakeIndefinitely(true);
        NotifyHeroProperties();
        UpdateCountdownTimerState();
    }

    private void ReleaseIndefiniteHold()
    {
        IsIndefiniteActive = false;
        _indefiniteStartedAtLocal = null;
        _indefiniteUntilLocal = null;
        _engine.ClearKeepAwakeOverride();
        NotifyHeroProperties();
        UpdateCountdownTimerState();
    }

    /// <summary>
    /// The next occurrence of a clock time: today if it's still ahead, otherwise
    /// tomorrow. Accepts 24-hour ("18:30", "7:05") and 12-hour ("6:30 PM") forms.
    /// </summary>
    internal static DateTime? TryResolveHoldUntil(string text, DateTime now)
    {
        text = text.Trim();
        TimeSpan time;

        if (TimeSpan.TryParseExact(text, [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out var parsed) && parsed < TimeSpan.FromDays(1))
        {
            time = parsed;
        }
        else if (DateTime.TryParseExact(text, ["h:mm tt", "h:mmtt", "h tt", "htt"], CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var clock) ||
                 DateTime.TryParseExact(text, ["t", "T"], CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out clock))
        {
            time = clock.TimeOfDay;
        }
        else
        {
            return null;
        }

        var until = now.Date + time;
        return until > now ? until : until.AddDays(1);
    }

    /// <summary>"18:30", "tomorrow 07:00", or "Mon 3 Nov 07:00" for a hold's end time.</summary>
    private static string FormatHoldEnd(DateTime when) =>
        when.Date == DateTime.Today ? $"{when:HH:mm}"
        : when.Date == DateTime.Today.AddDays(1) ? $"tomorrow {when:HH:mm}"
        : $"{when:ddd d MMM HH:mm}";

    // ══════════ Power timer card ══════════

    public ScheduledPowerAction SelectedPowerAction
    {
        get => _selectedPowerAction;
        set => SetProperty(ref _selectedPowerAction, value);
    }

    public string PowerAfterMinutesInput
    {
        get => _powerAfterMinutesInput;
        set => SetProperty(ref _powerAfterMinutesInput, value);
    }

    public bool IsPowerCountdownVisible => _powerPausedRemaining.HasValue || _powerActionScheduler.ScheduledAction is not null;

    public bool IsPowerPaused => _powerPausedRemaining.HasValue;

    public TimeSpan? TrayCountdownRemaining => _powerPausedRemaining ??
        (_powerActionScheduler.ScheduledAtLocal is { } deadline ? deadline - DateTime.Now : null);

    public string TrayCountdownAction => (_powerPausedAction ?? _powerActionScheduler.ScheduledAction)?.ToDisplayText()
        ?? "Power timer";

    public string PowerPauseButtonText => IsPowerPaused ? "Resume" : "Pause";

    public string PowerOverlayCaption
    {
        get
        {
            if (IsPowerPaused)
            {
                return "TIMER PAUSED";
            }

            return _powerActionScheduler.ScheduledAction switch
            {
                ScheduledPowerAction.Sleep => "SLEEPING IN",
                ScheduledPowerAction.Hibernate => "HIBERNATING IN",
                ScheduledPowerAction.ShutDown => "SHUTTING DOWN IN",
                _ => "POWERING DOWN IN"
            };
        }
    }

    public string PowerCountdownText => _powerPausedRemaining is { } paused
        ? FormatCountdown(paused)
        : _powerActionScheduler.ScheduledAtLocal is { } runAt
            ? FormatCountdown(runAt - DateTime.Now)
            : "--:--";

    public string PowerOverlayDetail
    {
        get
        {
            if (IsPowerPaused)
            {
                return $"{_powerPausedAction?.ToDisplayText() ?? "Action"} on hold — resume to continue.";
            }

            return _powerActionScheduler.ScheduledAction is { } action &&
                   _powerActionScheduler.ScheduledAtLocal is { } runAt
                ? $"{action.ToDisplayText()} {FormatLocalDateTime(runAt)}"
                : string.Empty;
        }
    }

    // ══════════ One-window layout: status strip, column plans and locks ══════════

    /// <summary>The status strip's single live line: progress while armed, the last outcome otherwise.</summary>
    public string StatusLineText
    {
        get
        {
            if (IsSessionActive)
            {
                return string.IsNullOrEmpty(SessionStatusText) ? StatusDescription : SessionStatusText;
            }

            if (IsIndefiniteActive)
            {
                return IndefiniteStatusText;
            }

            if (IsPowerCountdownVisible)
            {
                return IsPowerPaused
                    ? $"{TrayCountdownAction} is paused with {PowerCountdownText} left."
                    : $"{TrayCountdownAction} in {PowerCountdownText}.";
            }

            return string.IsNullOrEmpty(_lastActionMessage) || _lastActionMessage == "Ready"
                ? "Nothing is running. Pick a column below and press its Start."
                : $"{_lastActionMessage}.";
        }
    }

    /// <summary>
    /// What "Start watching" will do. The end action leads, so a trimmed line
    /// still shows it (a destructive action must always be visible).
    /// </summary>
    public string SessionPlanText
    {
        get
        {
            if (IsSessionActive)
            {
                var cap = _activeMaxDeadlineLocal is { } deadline
                    ? $", or in {FormatCountdown(deadline - DateTime.Now)} at the latest"
                    : string.Empty;
                return $"{DescribeEndActionPlan(_activeEndAction)} when it finishes{cap}.";
            }

            string? when = _selectedCondition == StayAwakeCondition.DownloadsFinish
                ? $"when downloads stay under {_thresholdKbpsInput.Trim()} KB/s for {_idleTimeoutInput.Trim()} min"
                : _selectedTask is { } task
                    ? $"when “{task.WatchName}” exits or stays under {_taskCpuThresholdInput.Trim()}% CPU for {_taskIdleMinutesInput.Trim()} min"
                    : null;

            if (when is null)
            {
                return "Pick a running app to watch.";
            }

            var max = _useMaxDurationCap ? $" ({_maxDurationHoursInput.Trim()} h max)" : string.Empty;
            return $"{DescribeEndActionPlan(_selectedEndAction)} {when}{max}.";
        }
    }

    /// <summary>What "Start timer" will do, action first.</summary>
    public string PowerPlanText => IsPowerCountdownVisible
        ? PowerOverlayDetail
        : $"{_selectedPowerAction switch
        {
            ScheduledPowerAction.Hibernate => "Hibernates the PC",
            ScheduledPowerAction.ShutDown => "Shuts the PC down",
            _ => "Puts the PC to sleep"
        }} {_powerAfterMinutesInput.Trim()} min after you press Start, keeping it awake until then.";

    /// <summary>What the Keep awake hold ends with: when it ends and what the PC does next.</summary>
    public string HoldPlanText
    {
        get
        {
            if (!IsIndefiniteActive)
            {
                return HoldUntilHintText;
            }

            return _indefiniteUntilLocal is { } until
                ? $"At {FormatHoldEnd(until)} the hold ends and the PC sleeps normally."
                : "The hold lasts until you press “Release hold”; then the PC sleeps normally.";
        }
    }

    /// <summary>"Idle for" only means something while downloads are (or are about to be) watched.</summary>
    public bool ShowIdleMetric => IsSessionActive
        ? _activeSessionCondition == StayAwakeCondition.DownloadsFinish
        : CanChangeMode && _selectedCondition == StayAwakeCondition.DownloadsFinish;

    private static string DescribeEndActionPlan(SessionEndAction action) => action switch
    {
        SessionEndAction.Sleep => "Puts the PC to sleep",
        SessionEndAction.Hibernate => "Hibernates the PC",
        SessionEndAction.ShutDown => "Shuts the PC down",
        _ => "Lets the PC sleep normally"
    };

    /// <summary>Mouse mover summary for the status strip, e.g. "Every 5–15 s · Ctrl + Alt + M".</summary>
    public string MouseSimShortText => $"Every {MouseSimMinInput.Trim()}–{MouseSimMaxInput.Trim()} s · {StopMouseHotkeyText}";

    // A column stays usable while nothing runs, or while it's the one running.
    public bool IsSessionColumnEnabled => CanChangeMode || IsSessionActive;

    public bool IsHoldColumnEnabled => CanChangeMode || IsIndefiniteActive;

    public bool IsPowerColumnEnabled => CanChangeMode || IsPowerCountdownVisible;

    // Derived texts re-raised when one of their inputs changes.
    private static readonly Dictionary<string, string[]> DerivedProperties = new()
    {
        [nameof(SessionStatusText)] = [nameof(StatusLineText), nameof(SessionPlanText)],
        [nameof(PowerCountdownText)] = [nameof(StatusLineText)],
        [nameof(LastActionMessage)] = [nameof(StatusLineText)],
        [nameof(StatusIndicatorText)] = [nameof(StatusLineText), nameof(SessionPlanText), nameof(PowerPlanText), nameof(HoldPlanText), nameof(ShowIdleMetric)],
        [nameof(IndefiniteStatusText)] = [nameof(StatusLineText), nameof(HoldPlanText)],
        [nameof(HoldUntilHintText)] = [nameof(HoldPlanText)],
        [nameof(MaxCapStatusText)] = [nameof(SessionPlanText)],
        [nameof(ThresholdKbpsInput)] = [nameof(SessionPlanText)],
        [nameof(IdleTimeoutInput)] = [nameof(SessionPlanText)],
        [nameof(SelectedCondition)] = [nameof(SessionPlanText), nameof(ShowIdleMetric)],
        [nameof(SelectedEndAction)] = [nameof(SessionPlanText)],
        [nameof(SelectedTask)] = [nameof(SessionPlanText)],
        [nameof(TaskCpuThresholdInput)] = [nameof(SessionPlanText)],
        [nameof(TaskIdleMinutesInput)] = [nameof(SessionPlanText)],
        [nameof(UseMaxDurationCap)] = [nameof(SessionPlanText)],
        [nameof(MaxDurationHoursInput)] = [nameof(SessionPlanText)],
        [nameof(SelectedPowerAction)] = [nameof(PowerPlanText)],
        [nameof(PowerAfterMinutesInput)] = [nameof(PowerPlanText)],
        [nameof(PowerOverlayDetail)] = [nameof(PowerPlanText)],
        [nameof(MouseSimMinInput)] = [nameof(MouseSimShortText)],
        [nameof(MouseSimMaxInput)] = [nameof(MouseSimShortText)],
        [nameof(StopMouseHotkeyText)] = [nameof(MouseSimShortText)],
        [nameof(CanChangeMode)] = [nameof(IsSessionColumnEnabled), nameof(IsHoldColumnEnabled), nameof(IsPowerColumnEnabled), nameof(ShowIdleMetric),
            nameof(LockHintTitle), nameof(LockHintBody), nameof(StopRunningButtonText)],
    };

    // ══════════ Hero status card ══════════

    /// <summary>
    /// Raw visual state ("ACTIVE", "FORCED", "IDLE", "OFF") used by the view
    /// to pick storyboards and tray icons; users see <see cref="StatusIndicatorText"/>.
    /// </summary>
    public string VisualStateKey
    {
        get
        {
            if (IsSessionActive)
            {
                if (_activeSessionCondition == StayAwakeCondition.SpecificTaskFinishes)
                {
                    return "FORCED";
                }

                return _engineStateText == "ACTIVE" ? "ACTIVE" : "IDLE";
            }

            return IsIndefiniteActive || IsPowerCountdownVisible ? "FORCED" : "OFF";
        }
    }

    public string StatusIndicatorText
    {
        get
        {
            if (IsSessionActive)
            {
                if (_activeSessionCondition == StayAwakeCondition.SpecificTaskFinishes)
                {
                    return "WATCHING TASK";
                }

                return _engineStateText == "ACTIVE" ? "DOWNLOADING" : "WAITING";
            }

            if (IsIndefiniteActive)
            {
                return "HELD AWAKE";
            }

            if (IsPowerCountdownVisible)
            {
                return IsPowerPaused ? "TIMER PAUSED" : "COUNTDOWN";
            }

            return "READY";
        }
    }

    public string StatusDescription
    {
        get
        {
            if (IsSessionActive)
            {
                if (_activeSessionCondition == StayAwakeCondition.SpecificTaskFinishes)
                {
                    return $"Holding the PC awake while “{_activeTaskName}” works. When it exits or stays under " +
                           $"{_activeCpuThresholdPercent:0.#}% CPU for {_activeTaskIdleMinutes} min, Smart Awake will {DescribeEndAction(_activeEndAction)}.";
                }

                return $"Holding the PC awake while downloads run. When traffic stays below {_activeThresholdKbps:0.#} KB/s " +
                       $"for {_activeIdleTimeoutMinutes} min, Smart Awake will {DescribeEndAction(_activeEndAction)}.";
            }

            if (IsIndefiniteActive)
            {
                return _indefiniteUntilLocal is { } until
                    ? $"Holding the PC awake until {FormatHoldEnd(until)}, then it can sleep normally. Release the hold to stop sooner."
                    : "Holding the PC awake indefinitely. Turn the hold off whenever you're done.";
            }

            if (IsPowerCountdownVisible)
            {
                return IsPowerPaused
                    ? "The power timer is paused. Resume it to continue the countdown."
                    : "The PC is held awake until the timer fires.";
            }

            return "Nothing is armed. Choose what to wait for and press Start, or arm the power timer.";
        }
    }

    public string FormattedSpeed => NetworkActivityDetector.FormatSpeed(_downloadSpeed);

    public string IdleTime
    {
        get => _idleTime;
        private set => SetProperty(ref _idleTime, value);
    }

    public bool IsAwake
    {
        get => _isAwake;
        private set
        {
            if (SetProperty(ref _isAwake, value))
            {
                OnPropertyChanged(nameof(ProtectionSummary));
            }
        }
    }

    public string ProtectionSummary => IsAwake ? "Sleep prevention is ON" : "Sleep prevention is OFF";

    public string ConfigSummaryText =>
        $"{DescribeMainMode(_selectedMainMode)}   ·   {SelectedDisplayBehaviorMode.ToDisplayText()}   ·   Mouse mover {(MouseSimRunning ? "ON" : "OFF")}";

    public string LastActionMessage
    {
        get => _lastActionMessage;
        private set => SetProperty(ref _lastActionMessage, value);
    }

    // ══════════ Mouse mover ══════════

    public string MouseSimMinInput
    {
        get => _mouseSimMinInput;
        set
        {
            if (SetProperty(ref _mouseSimMinInput, value)) OnPropertyChanged(nameof(MouseSimScheduleText));
        }
    }

    public string MouseSimMaxInput
    {
        get => _mouseSimMaxInput;
        set
        {
            if (SetProperty(ref _mouseSimMaxInput, value)) OnPropertyChanged(nameof(MouseSimScheduleText));
        }
    }

    public string MouseSimScheduleText => $"Nudges the cursor every {MouseSimMinInput.Trim()}–{MouseSimMaxInput.Trim()} s";

    public bool MouseSimRunning
    {
        get => _mouseSimRunning;
        private set
        {
            if (SetProperty(ref _mouseSimRunning, value))
            {
                OnPropertyChanged(nameof(MouseSimButtonText));
                OnPropertyChanged(nameof(MouseSimStatusText));
                OnPropertyChanged(nameof(ConfigSummaryText));
            }
        }
    }

    public string MouseSimButtonText => MouseSimRunning ? "Stop" : "Start";

    public string MouseSimStatusText => MouseSimRunning ? "Running" : "Stopped";

    // ── Global stop-mouse hotkey ──

    public uint StopMouseHotkeyModifiers => _stopMouseHotkeyModifiers;

    public uint StopMouseHotkeyVirtualKey => _stopMouseHotkeyVirtualKey;

    public string StopMouseHotkeyText => HotkeyUtil.Format(_stopMouseHotkeyModifiers, _stopMouseHotkeyVirtualKey);

    private bool _isCapturingHotkey;

    /// <summary>True while the view is waiting for the user to press a new shortcut.</summary>
    public bool IsCapturingHotkey
    {
        get => _isCapturingHotkey;
        set
        {
            if (SetProperty(ref _isCapturingHotkey, value))
            {
                OnPropertyChanged(nameof(ChangeHotkeyButtonText));
            }
        }
    }

    public string ChangeHotkeyButtonText => IsCapturingHotkey ? "Press a shortcut… (Esc to cancel)" : "Change shortcut";

    /// <summary>
    /// Updates the global stop-mouse hotkey. The view listens on
    /// <see cref="HotkeyChanged"/> to re-register it with Windows.
    /// </summary>
    public void SetStopMouseHotkey(uint modifiers, uint virtualKey)
    {
        if (_stopMouseHotkeyModifiers == modifiers && _stopMouseHotkeyVirtualKey == virtualKey)
        {
            return;
        }

        _stopMouseHotkeyModifiers = modifiers;
        _stopMouseHotkeyVirtualKey = virtualKey;
        OnPropertyChanged(nameof(StopMouseHotkeyText));
        HotkeyChanged?.Invoke(this, EventArgs.Empty);
        PersistSettings();
        SetLastActionMessage($"Stop-mouse shortcut set to {StopMouseHotkeyText}");
    }

    // ══════════ About & updates ══════════

    public string AppVersionText => $"v{UpdateService.CurrentVersion}";

    public bool IsCheckingForUpdates
    {
        get => _isCheckingForUpdates;
        private set
        {
            if (SetProperty(ref _isCheckingForUpdates, value)) OnPropertyChanged(nameof(CanCheckForUpdates));
        }
    }

    public bool CanCheckForUpdates => !_isCheckingForUpdates;

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingForUpdates || _shutdownTask is not null) return;
        IsCheckingForUpdates = true;

        try
        {
            UpdateStatusText = "Checking for updates…";
            var update = await UpdateService.CheckAsync(_cts.Token);
            if (update is null)
            {
                UpdateStatusText = $"You're up to date ({AppVersionText}).";
                SetLastActionMessage("No updates available");
                InfoRequested?.Invoke(UpdateStatusText);
                return;
            }

            UpdateStatusText = $"Version {update.Version} is available.";
            var installed = UpdateService.IsInstalledCopy();
            if (ConfirmUpdateRequested?.Invoke(update, installed) != true) return;

            if (!installed)
            {
                UpdateService.OpenInBrowser(update.PageUrl ?? update.DownloadUrl);
                return;
            }

            var progress = new Progress<double>(p => UpdateStatusText = $"Downloading version {update.Version}… {p:P0}");
            var installer = await UpdateService.DownloadAsync(update, progress, _cts.Token);

            UpdateStatusText = "Starting the installer…";
            UpdateService.LaunchInstaller(update, installer);
            SetLastActionMessage($"Installing version {update.Version}");
            ExitForUpdateRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // App is shutting down.
        }
        catch (Exception ex)
        {
            UpdateStatusText = ex.Message;
            Warn($"Update check failed: {ex.Message}");
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    // ══════════ Screensaver ══════════

    private bool _screensaverEnabled;
    private int _screensaverMinutes = 5;
    private bool _screensaverKeepsPcOn = true;
    private List<ScreensaverMonitorSettings> _screensaverMonitorSettings = [];

    /// <summary>Raised on the UI thread when an option changed; the view owns the screensaver itself.</summary>
    public event EventHandler? ScreensaverOptionsChanged;
    public event EventHandler? ScreensaverStartRequested;

    /// <summary>Raised when a session ended by letting the PC sleep, so nothing else should keep it on.</summary>
    public event EventHandler? SleepAllowed;

    public ICommand StartScreensaverCommand { get; }

    public IReadOnlyList<int> AvailableScreensaverMinutes { get; } = [1, 2, 3, 5, 10, 15, 30, 60];
    public IReadOnlyList<ScreensaverStyle> AvailableScreensaverStyles { get; } = Enum.GetValues<ScreensaverStyle>();
    public System.Collections.ObjectModel.ObservableCollection<ScreensaverMonitorItem> ScreensaverMonitors { get; } = [];

    public ScreensaverOptions ScreensaverOptions =>
        new(_screensaverEnabled, TimeSpan.FromMinutes(_screensaverMinutes), _screensaverKeepsPcOn, _screensaverMonitorSettings);

    public bool IsHoldingDisplay => _awakeController.IsHoldingDisplay;

    /// <summary>A session turned the screen off for real; a screensaver would only light it up again.</summary>
    public bool IsScreenPoweredOff => IsAwake && SelectedDisplayBehaviorMode == DisplayBehaviorMode.TurnScreenOffNoLock &&
                                      ScreenOffCapability.CanPowerOffWithoutLock;

    public bool ScreensaverEnabled
    {
        get => _screensaverEnabled;
        set { if (SetProperty(ref _screensaverEnabled, value)) OnScreensaverOptionsChanged(); }
    }

    public int ScreensaverMinutes
    {
        get => _screensaverMinutes;
        set { if (SetProperty(ref _screensaverMinutes, value)) OnScreensaverOptionsChanged(); }
    }

    public bool ScreensaverKeepsPcOn
    {
        get => _screensaverKeepsPcOn;
        set { if (SetProperty(ref _screensaverKeepsPcOn, value)) OnScreensaverOptionsChanged(); }
    }

    /// <summary>Warns when Windows' own display timeout would win, which makes the screensaver look broken.</summary>
    public string ScreensaverHint
    {
        get
        {
            var delay = TimeSpan.FromMinutes(_screensaverMinutes);
            foreach (var pluggedIn in new[] { true, false })
            {
                if (!pluggedIn && !HasBattery) continue;
                var timeout = ScreensaverSystem.WindowsDisplayTimeout(pluggedIn);
                if (!ScreensaverPolicy.IsPreempted(delay, timeout, pluggedIn && _screensaverKeepsPcOn)) continue;
                var minutes = timeout.TotalMinutes.ToString("0.#", CultureInfo.CurrentCulture);
                return $"{(pluggedIn ? "Windows" : "On battery, Windows")} turns the display off after {minutes} min, before the screensaver starts. Choose a shorter time to see it.";
            }
            return string.Empty;
        }
    }

    public bool HasScreensaverHint => _screensaverEnabled && ScreensaverHint.Length > 0;

    private static bool HasBattery =>
        (System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) == 0;

    private void OnScreensaverOptionsChanged()
    {
        OnPropertyChanged(nameof(ScreensaverHint));
        OnPropertyChanged(nameof(HasScreensaverHint));
        PersistSettings();
        ScreensaverOptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshScreensaverMonitors()
    {
        ScreensaverMonitors.Clear();
        foreach (var monitor in ScreensaverSystem.GetMonitors())
        {
            var saved = _screensaverMonitorSettings.FirstOrDefault(m => m.DevicePath == monitor.DevicePath);
            ScreensaverMonitors.Add(new ScreensaverMonitorItem(monitor.DevicePath, monitor.Name,
                saved?.IsOled ?? false, saved?.Style ?? ScreensaverStyleExtensions.Suggested(false), OnScreensaverMonitorChanged));
        }
        OnPropertyChanged(nameof(ScreensaverHint));
        OnPropertyChanged(nameof(HasScreensaverHint));
    }

    private void OnScreensaverMonitorChanged(ScreensaverMonitorItem item)
    {
        // Entries of monitors that aren't attached right now stay.
        _screensaverMonitorSettings =
        [
            .. _screensaverMonitorSettings.Where(m => m.DevicePath != item.DevicePath),
            new ScreensaverMonitorSettings { DevicePath = item.DevicePath, IsOled = item.IsOled, Style = item.Style }
        ];
        OnScreensaverOptionsChanged();
    }

    // ══════════ Settings flyout ══════════

    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set
        {
            if (!SetProperty(ref _isSettingsOpen, value) || !value) return;
            RefreshScreensaverMonitors();
            // Task Manager or the installer may have changed it while the app was running.
            _suppressStartupUpdate = true;
            try { StartWithWindows = _startupManager.IsEnabled(); }
            catch (Exception ex) { Console.WriteLine($"[Startup] Couldn't read startup state: {ex.Message}"); }
            finally { _suppressStartupUpdate = false; }
        }
    }

    public DisplayBehaviorMode SelectedDisplayBehaviorMode
    {
        get => _selectedDisplayBehaviorMode;
        set
        {
            if (!SetProperty(ref _selectedDisplayBehaviorMode, value))
            {
                return;
            }

            OnPropertyChanged(nameof(DisplayBehaviorModeDescription));
            OnPropertyChanged(nameof(ConfigSummaryText));

            if (_suppressDisplayModeUpdate)
            {
                return;
            }

            try
            {
                _engine.SetDisplayBehaviorMode(value);
                SetLastActionMessage($"Screen behavior set to: {value.ToDisplayText()}");
                PersistSettings();

                // Be upfront when this PC can't truly power the screen off.
                if (value == DisplayBehaviorMode.TurnScreenOffNoLock &&
                    !ScreenOffCapability.CanPowerOffWithoutLock)
                {
                    WarningRequested?.Invoke(
                        $"True screen power-off is not supported on this PC. {ScreenOffCapability.UnsupportedReason}\n\n" +
                        "Smart Awake will black out the screen instead — same effect, but Windows never locks. " +
                        "Press any key or move the mouse to bring the screen back.\n\n" +
                        "To enable true power-off, set Settings > Accounts > Sign-in options > " +
                        "“If you've been away, when should Windows require you to sign in again?” to Never.");
                }
            }
            catch (Exception ex)
            {
                Warn($"Unable to change screen behavior: {ex.Message}");
                SyncDisplayBehaviorModeFromEngine();
            }
        }
    }

    public string DisplayBehaviorModeDescription =>
        SelectedDisplayBehaviorMode == DisplayBehaviorMode.TurnScreenOffNoLock && !ScreenOffCapability.CanPowerOffWithoutLock
            ? "This PC can't power the screen off without locking, so a black overlay is used instead. Press any key to bring it back."
            : SelectedDisplayBehaviorMode.ToDescription();

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (!SetProperty(ref _startWithWindows, value))
            {
                return;
            }

            if (_suppressStartupUpdate)
            {
                return;
            }

            try
            {
                _startupManager.SetEnabled(value);
                _suppressStartupUpdate = true;
                try { StartWithWindows = _startupManager.IsEnabled(); }
                finally { _suppressStartupUpdate = false; }

                SetLastActionMessage(StartWithWindows
                    ? "Opens when you sign in"
                    : "Won't open when you sign in");
                PersistSettings();
            }
            catch (Exception ex)
            {
                Warn($"Couldn't change “Start with Windows”: {ex.Message}");
                _suppressStartupUpdate = true;
                try { StartWithWindows = _startupManager.IsEnabled(); }
                finally { _suppressStartupUpdate = false; }
            }
        }
    }

    public bool ShowWindowOnStart
    {
        get => _showWindowOnStart;
        set
        {
            if (SetProperty(ref _showWindowOnStart, value))
            {
                PersistSettings();
            }
        }
    }

    /// <summary>Only meaningful when <see cref="ShowWindowOnStart"/> is true.</summary>
    public bool OpenMaximizedOnStart => _openMaximizedOnStart;

    // Three-way startup pills: Show window / Maximized / Start minimized.
    /// <summary>Power timer basis: the Windows clock (default) or elapsed real time.</summary>
    public bool IsPowerTimerFollowingClock
    {
        get => _powerActionScheduler.FollowSystemClock;
        set { if (value) SetPowerTimerFollowsClock(true); }
    }

    public bool IsPowerTimerRealTime
    {
        get => !_powerActionScheduler.FollowSystemClock;
        set { if (value) SetPowerTimerFollowsClock(false); }
    }

    public string PowerTimerClockDescription => _powerActionScheduler.FollowSystemClock
        ? "If you change the PC's time, the countdown moves with it."
        : "Runs once the set time has passed, even if the PC's clock is changed.";

    private void SetPowerTimerFollowsClock(bool followClock)
    {
        if (_powerActionScheduler.FollowSystemClock == followClock) return;
        _powerActionScheduler.FollowSystemClock = followClock;
        OnPropertyChanged(nameof(IsPowerTimerFollowingClock));
        OnPropertyChanged(nameof(IsPowerTimerRealTime));
        OnPropertyChanged(nameof(PowerTimerClockDescription));
        PersistSettings();
    }

    public bool IsStartupModeWindow
    {
        get => _showWindowOnStart && !_openMaximizedOnStart;
        set { if (value) SetStartupMode(showWindow: true, maximized: false); }
    }

    public bool IsStartupModeMaximized
    {
        get => _showWindowOnStart && _openMaximizedOnStart;
        set { if (value) SetStartupMode(showWindow: true, maximized: true); }
    }

    public bool IsStartupModeMinimized
    {
        get => !_showWindowOnStart;
        set { if (value) SetStartupMode(showWindow: false, maximized: false); }
    }

    private void SetStartupMode(bool showWindow, bool maximized)
    {
        if (_showWindowOnStart == showWindow && _openMaximizedOnStart == maximized)
        {
            return;
        }

        _showWindowOnStart = showWindow;
        _openMaximizedOnStart = maximized;
        OnPropertyChanged(nameof(ShowWindowOnStart));
        OnPropertyChanged(nameof(OpenMaximizedOnStart));
        OnPropertyChanged(nameof(IsStartupModeWindow));
        OnPropertyChanged(nameof(IsStartupModeMaximized));
        OnPropertyChanged(nameof(IsStartupModeMinimized));
        PersistSettings();
    }

    /// <summary>
    /// When ticked, an active indefinite hold survives app restarts and
    /// reboots: it is re-engaged automatically on the next launch.
    /// </summary>
    public bool RememberIndefiniteHold
    {
        get => _rememberIndefiniteHold;
        set
        {
            if (SetProperty(ref _rememberIndefiniteHold, value))
            {
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Draws the UI in software instead of on the graphics card, so no GPU device
    /// is created (~10 MB less memory) at the cost of smoother animation. Applied
    /// at startup only: switching a running process doesn't release a device it
    /// already created.
    /// </summary>
    public bool LowMemoryMode
    {
        get => _lowMemoryMode;
        set
        {
            if (SetProperty(ref _lowMemoryMode, value))
            {
                PersistSettings();
            }
        }
    }

    public static void ApplyRenderMode(bool lowMemoryMode) =>
        System.Windows.Media.RenderOptions.ProcessRenderMode = lowMemoryMode
            ? System.Windows.Interop.RenderMode.SoftwareOnly
            : System.Windows.Interop.RenderMode.Default;

    public string PollIntervalInput
    {
        get => _pollIntervalInput;
        set => SetProperty(ref _pollIntervalInput, value);
    }

    public string CooldownInput
    {
        get => _cooldownInput;
        set => SetProperty(ref _cooldownInput, value);
    }

    // ── Wake alarm (flyout) ──

    public DateTime WakeScheduleDate
    {
        get => _wakeScheduleDate;
        set => SetProperty(ref _wakeScheduleDate, value);
    }

    public string WakeScheduleTime
    {
        get => _wakeScheduleTime;
        set => SetProperty(ref _wakeScheduleTime, value);
    }

    public string WakeScheduleText
    {
        get => _wakeScheduleText;
        private set => SetProperty(ref _wakeScheduleText, value);
    }

    public bool WakeSchedulerAvailable => _wakeScheduler is not null;

    public bool IsWakeScheduled => _wakeScheduler?.ScheduledWakeLocal is not null;

    // ══════════ Lifecycle ══════════

    public async Task ShutdownAsync()
    {
        Task shutdownTask;

        lock (_sync)
        {
            _shutdownTask ??= ShutdownCoreAsync();
            shutdownTask = _shutdownTask;
        }

        // Dispose() blocks the UI thread on this task, so don't resume there.
        await shutdownTask.ConfigureAwait(false);
    }

    private void OnAppearanceChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(IsHighContrast));

    public void Dispose()
    {
        try
        {
            ShutdownAsync().Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException ex)
        {
            Console.WriteLine($"[MainViewModel] Dispose error: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    private async Task ShutdownCoreAsync()
    {
        Microsoft.Win32.SystemEvents.TimeChanged -= OnSystemTimeChanged;
        AppThemeService.Changed -= OnAppearanceChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        RunOnUi(_countdownTimer.Stop);

        _engine.StatusChanged -= OnEngineStatusChanged;
        _powerActionScheduler.ScheduleChanged -= OnScheduleChanged;
        _powerActionScheduler.ActionFailed -= OnPowerActionFailed;
        _taskMonitor.ProgressChanged -= OnTaskMonitorProgress;
        _taskMonitor.Completed -= OnTaskMonitorCompleted;

        if (_wakeScheduler is not null)
        {
            _wakeScheduler.ScheduleChanged -= OnScheduleChanged;
        }

        _cts.Cancel();

        try
        {
            await _engine.WaitForStopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MainViewModel] Shutdown warning: {ex.Message}");
        }

        _taskMonitor.Dispose();
        _mouseSimulator.Dispose();
        _powerActionScheduler.Dispose();
        _wakeScheduler?.Dispose();
        _engine.Dispose();
        _cts.Dispose();
    }

    // ══════════ Session control ══════════

    private void StartStopSession()
    {
        if (IsSessionActive)
        {
            StopSession("Session stopped");
            return;
        }

        try
        {
            if (_selectedCondition == StayAwakeCondition.DownloadsFinish)
            {
                StartDownloadSession();
            }
            else
            {
                StartTaskSession();
            }
        }
        catch (Exception ex)
        {
            Warn(ex.Message);
        }
    }

    private void StartDownloadSession()
    {
        var threshold = ParseDouble(ThresholdKbpsInput, "Threshold (KB/s)", 1, 50000);
        var idleMinutes = ParseInt(IdleTimeoutInput, "Idle timeout (min)", 1, 1440);
        var cap = ResolveMaxDuration();

        if (!ConfirmEndAction(SelectedEndAction))
        {
            return;
        }

        var options = _engine.GetBehaviorOptions() with
        {
            DownloadThresholdKbps = threshold,
            IdleTimeoutMinutes = idleMinutes
        };
        _engine.UpdateBehaviorOptions(options);

        _activeSessionCondition = StayAwakeCondition.DownloadsFinish;
        _activeEndAction = SelectedEndAction;
        _activeThresholdKbps = threshold;
        _activeIdleTimeoutMinutes = idleMinutes;
        ArmMaxDurationCap(cap);

        IsSessionActive = true;
        _engine.SetSmartMode(true);

        SessionStatusText = $"Waiting for downloads to drop below {threshold:0.#} KB/s for {idleMinutes} min.";
        SetLastActionMessage("Watching downloads");
        PersistSettings();
    }

    private void StartTaskSession()
    {
        if (SelectedTask is null)
        {
            Warn("Pick a running task to watch first (use Refresh to update the list).");
            return;
        }

        var cpuThreshold = ParseDouble(TaskCpuThresholdInput, "CPU idle threshold (%)", 0.1, 100);
        var idleMinutes = ParseInt(TaskIdleMinutesInput, "Idle for (min)", 1, 1440);
        var cap = ResolveMaxDuration();

        if (!ConfirmEndAction(SelectedEndAction))
        {
            return;
        }

        var task = SelectedTask;

        _activeSessionCondition = StayAwakeCondition.SpecificTaskFinishes;
        _activeEndAction = SelectedEndAction;
        _activeTaskName = task.WatchName;
        _activeCpuThresholdPercent = cpuThreshold;
        _activeTaskIdleMinutes = idleMinutes;
        ArmMaxDurationCap(cap);

        IsSessionActive = true;
        TaskCpuText = "--";
        _engine.SetKeepAwakeIndefinitely(true);
        _taskMonitor.Start(task, cpuThreshold, TimeSpan.FromMinutes(idleMinutes));

        SessionStatusText = task.IsGroup && task.ProcessCount > 1
            ? $"Watching “{task.Name}” ({task.ProcessCount} processes)."
            : $"Watching “{task.WatchName}”.";
        SetLastActionMessage($"Watching task: {task.WatchName}");
        PersistSettings();
    }

    /// <summary>Tears the session down without running the end action.</summary>
    private void StopSession(string message)
    {
        IsSessionActive = false;
        ReleaseSessionHolds();
        SessionStatusText = string.Empty;
        TaskCpuText = "--";
        SetLastActionMessage(message);
        NotifyHeroProperties();
        PersistSettings();
    }

    private void ReleaseSessionHolds()
    {
        _taskMonitor.Stop();
        _engine.SetSmartMode(false);
        _engine.SetKeepAwakeIndefinitely(false);
        _activeMaxDeadlineLocal = null;
        UpdateCountdownTimerState();
    }

    private void ArmMaxDurationCap(TimeSpan? cap)
    {
        _activeMaxDeadlineLocal = cap is { } span ? DateTime.Now + span : null;
        UpdateCountdownTimerState();
    }

    /// <summary>The awaited condition finished — release holds and run the end action.</summary>
    private void CompleteSession(string reason)
    {
        if (!IsSessionActive)
        {
            return;
        }

        var endAction = _activeEndAction;

        IsSessionActive = false;
        ReleaseSessionHolds();
        SessionStatusText = string.Empty;
        TaskCpuText = "--";
        NotifyHeroProperties();

        var scheduledAction = endAction.ToScheduledAction();

        if (scheduledAction is null)
        {
            SetLastActionMessage($"{reason} — the PC may sleep naturally now");
            SleepAllowed?.Invoke(this, EventArgs.Empty);
            PersistSettings();
            return;
        }

        SetLastActionMessage($"{reason} — running: {scheduledAction.Value.ToDisplayText()}");
        PersistSettings();

        // Sleep/hibernate block the calling thread until resume; never run
        // them on the UI thread.
        _ = Task.Run(() =>
        {
            try
            {
                PowerActionScheduler.ExecuteNow(scheduledAction.Value);
            }
            catch (Exception ex)
            {
                RunOnUi(() => Warn($"End action failed: {ex.Message}"));
            }
        });
    }

    /// <summary>Validates and returns the max-duration cap, or null when disabled.</summary>
    private TimeSpan? ResolveMaxDuration()
    {
        if (!_useMaxDurationCap)
        {
            return null;
        }

        var hours = ParseDouble(MaxDurationHoursInput, "Force action after (hours)", 0.05, 168);
        return TimeSpan.FromHours(hours);
    }

    private bool ConfirmEndAction(SessionEndAction action)
    {
        if (action is not (SessionEndAction.Hibernate or SessionEndAction.ShutDown))
        {
            return true;
        }

        var message =
            $"When this finishes, Smart Awake will {DescribeEndAction(action)} — this can interrupt unsaved work.\n\nContinue?";

        return ConfirmSessionEndRequested?.Invoke(message) ?? true;
    }

    /// <summary>Tray "stop everything" — session, power timer, and mouse mover.</summary>
    public void StopAllActivity()
    {
        if (IsSessionActive)
        {
            StopSession("Session stopped");
        }

        if (IsIndefiniteActive)
        {
            ReleaseIndefiniteHold();
        }

        if (IsPowerCountdownVisible)
        {
            CancelPowerAction();
        }

        if (_mouseSimulator.IsRunning)
        {
            _mouseSimulator.Stop();
            MouseSimRunning = false;
        }

        // A deliberate stop must also clear the remembered hold state, or the
        // hold would wrongly resume on the next launch.
        PersistSettings();

        SetLastActionMessage("Everything stopped");
    }

    public bool IsLoadingTasks
    {
        get => _isLoadingTasks;
        private set
        {
            if (SetProperty(ref _isLoadingTasks, value))
            {
                OnPropertyChanged(nameof(TaskPickerPlaceholder));
            }
        }
    }

    public string TaskPickerPlaceholder => _isLoadingTasks ? "Loading running apps…" : "Select a running app";

    /// <summary>
    /// Lists processes on a worker thread so the window never stalls on a busy
    /// machine. Only the newest refresh is applied; an older one that finishes
    /// late is dropped.
    /// </summary>
    public void RefreshRunningTasks()
    {
        var generation = ++_taskRefreshGeneration;
        IsLoadingTasks = true;

        _ = Task.Run(ProcessActivityMonitor.GetRunningTasks).ContinueWith(result => RunOnUi(() =>
        {
            if (generation != _taskRefreshGeneration || _shutdownTask is not null)
            {
                return;
            }

            IsLoadingTasks = false;
            if (result.Exception is { } ex)
            {
                Warn($"Unable to list running tasks: {ex.InnerException?.Message ?? ex.Message}");
                return;
            }

            var previousKey = SelectedTask?.Key;
            var expanded = RunningTasks.Where(t => t.IsExpanded).Select(t => t.Key).ToHashSet();
            var icons = new Dictionary<string, System.Windows.Media.ImageSource?>();
            RunningTasks.Clear();
            VisibleTasks.Clear();

            foreach (var task in result.Result)
            {
                var group = task.Parent ?? task;
                if (!icons.TryGetValue(group.Key, out var icon))
                {
                    icons[group.Key] = icon = RunningTaskInfo.CreateIcon(group.IconPixels);
                }

                task.Icon = icon;
                task.IsExpanded = expanded.Contains(task.Key);
                RunningTasks.Add(task);
            }

            // Keep the chosen task if it's still running; otherwise the user picks again
            // rather than an arbitrary app being watched.
            SelectedTask = RunningTasks.FirstOrDefault(t => t.Key == previousKey);
            ApplyTaskFilter();
        }), TaskScheduler.Default);
    }

    // ══════════ Engine + monitor events ══════════

    private void OnEngineStatusChanged(object? sender, SmartAwakeStatus status)
    {
        RunOnUi(() => ApplyStatus(status));
    }

    private void ApplyStatus(SmartAwakeStatus status)
    {
        var stateChanged = _engineStateText != status.StateText;
        var previousSpeed = FormattedSpeed;
        _engineStateText = status.StateText;
        _downloadSpeed = status.SpeedBytesPerSecond;
        if (FormattedSpeed != previousSpeed) OnPropertyChanged(nameof(FormattedSpeed));

        IdleTime = FormatDuration(status.IdleDuration);
        IsAwake = status.IsAwake;

        // Download-session completion: the engine releases the awake lock only
        // after the idle grace period fully elapses. Requiring IdleDuration to
        // have reached the timeout filters out the transient snapshot published
        // while the session is arming.
        // The status may have been queued by a session that has since been replaced, so
        // the engine's state right now must agree (starting a session resets its idle time).
        if (IsSessionActive &&
            _activeSessionCondition == StayAwakeCondition.DownloadsFinish &&
            IsDownloadSessionDone(status) &&
            IsDownloadSessionDone(_engine.GetCurrentStatus()))
        {
            CompleteSession($"Downloads idle for {_activeIdleTimeoutMinutes} min");
            return;
        }

        if (IsSessionActive && _activeSessionCondition == StayAwakeCondition.DownloadsFinish)
        {
            SessionStatusText = status.StateText == "ACTIVE"
                ? $"Downloading at {status.SpeedText}."
                : !status.SpeedAvailable
                ? "Can't read network speed right now. Staying awake until it can be read again."
                : $"Below threshold — idle {FormatDuration(status.IdleDuration)} of {_activeIdleTimeoutMinutes} min.";
        }

        if (stateChanged) NotifyHeroProperties();
    }

    private bool IsDownloadSessionDone(SmartAwakeStatus status) =>
        status.SmartModeEnabled &&
        !status.IsAwake &&
        status.StateText == "IDLE" &&
        status.IdleDuration >= TimeSpan.FromMinutes(_activeIdleTimeoutMinutes);

    private void OnTaskMonitorProgress(object? sender, TaskMonitorProgress progress)
    {
        RunOnUi(() =>
        {
            if (!IsCurrentTaskWatch(progress.WatchId))
            {
                return;
            }

            if (!progress.CpuAvailable)
            {
                TaskCpuText = "n/a";
                SessionStatusText = $"Watching “{_activeTaskName}” — CPU not readable, waiting for it to exit.";
                return;
            }

            TaskCpuText = $"{progress.CpuPercent:0.0}%";
            var processes = progress.ProcessCount > 1 ? $" ({progress.ProcessCount} processes)" : string.Empty;
            SessionStatusText = progress.IdleFor > TimeSpan.Zero
                ? $"“{_activeTaskName}”{processes} at {progress.CpuPercent:0.0}% CPU — idle {FormatDuration(progress.IdleFor)} of {_activeTaskIdleMinutes} min."
                : $"“{_activeTaskName}”{processes} is busy at {progress.CpuPercent:0.0}% CPU.";
        });
    }

    // Monitor events are queued to the UI thread, so one can arrive after its session was
    // stopped and another started. Acting on it would run the new session's end action.
    private bool IsCurrentTaskWatch(int watchId) =>
        IsSessionActive &&
        _activeSessionCondition == StayAwakeCondition.SpecificTaskFinishes &&
        watchId == _taskMonitor.CurrentWatchId;

    private void OnTaskMonitorCompleted(object? sender, TaskMonitorCompletion completion)
    {
        RunOnUi(() =>
        {
            if (!IsCurrentTaskWatch(completion.WatchId))
            {
                return;
            }

            var reason = completion.Reason == TaskCompletionReason.Exited
                ? $"Task '{completion.ProcessName}' exited"
                : $"Task '{completion.ProcessName}' idle for {_activeTaskIdleMinutes} min";

            CompleteSession(reason);
        });
    }

    private void OnScheduleChanged(object? sender, EventArgs e)
    {
        RunOnUi(() =>
        {
            RefreshSchedules();
            PersistSettings();
        });
    }

    private void OnPowerActionFailed(object? sender, PowerActionFailedEventArgs e)
    {
        RunOnUi(() => Warn($"The power timer couldn't {e.Action.ToDisplayText().ToLowerInvariant()} the PC: {e.Message}"));
    }

    // ══════════ Power timer ══════════

    private void SchedulePowerAfter()
    {
        try
        {
            var minutes = ParseInt(PowerAfterMinutesInput, "Timer (min)", 1, 10080);
            var runAt = DateTime.Now.AddMinutes(minutes);

            if (ConfirmPowerActionRequested?.Invoke(SelectedPowerAction, runAt) == false)
            {
                return;
            }

            ClearPowerPause();
            _powerActionScheduler.ScheduleAfter(SelectedPowerAction, TimeSpan.FromMinutes(minutes));

            // Hold the PC awake until the timer fires, otherwise Windows could
            // sleep first and the action would never run.
            _engine.SetKeepAwakeFor(TimeSpan.FromMinutes(minutes));

            RefreshSchedules();
            PersistSettings();
            SetLastActionMessage($"{SelectedPowerAction.ToDisplayText()} in {minutes} minute(s)");
        }
        catch (Exception ex)
        {
            Warn($"Unable to arm the power timer: {ex.Message}");
        }
    }

    private void CancelPowerAction()
    {
        try
        {
            ClearPowerPause();
            _powerActionScheduler.Cancel();
            _engine.ClearKeepAwakeOverride();
            RefreshSchedules();
            PersistSettings();
            SetLastActionMessage("Power timer canceled");
        }
        catch (Exception ex)
        {
            Warn($"Unable to cancel the power timer: {ex.Message}");
        }
    }

    private void PauseResumePower()
    {
        try
        {
            if (_powerPausedRemaining is { } paused && _powerPausedAction is { } pausedAction)
            {
                ClearPowerPause();
                _powerActionScheduler.ScheduleAfter(pausedAction, paused);
                _engine.SetKeepAwakeFor(paused);
                SetLastActionMessage($"{pausedAction.ToDisplayText()} countdown resumed");
            }
            else if (_powerActionScheduler.ScheduledAction is { } action &&
                     _powerActionScheduler.ScheduledAtLocal is { } runAt)
            {
                var remaining = runAt - DateTime.Now;
                if (remaining <= TimeSpan.Zero)
                {
                    return;
                }

                // Pause = cancel the pending task but remember action + time left.
                _powerPausedRemaining = remaining;
                _powerPausedAction = action;
                _powerActionScheduler.Cancel();
                _engine.ClearKeepAwakeOverride();
                SetLastActionMessage($"{action.ToDisplayText()} countdown paused");
            }

            RefreshSchedules();
            PersistSettings();
        }
        catch (Exception ex)
        {
            Warn($"Unable to pause or resume the power timer: {ex.Message}");
        }
    }

    private void ClearPowerPause()
    {
        _powerPausedRemaining = null;
        _powerPausedAction = null;
    }

    // ══════════ Wake alarm ══════════

    private void ScheduleWake()
    {
        if (_wakeScheduler is null)
        {
            Warn("Wake scheduler is unavailable on this system.");
            return;
        }

        try
        {
            var wakeAt = BuildDateTime(WakeScheduleDate, WakeScheduleTime, "Wake time");
            _wakeScheduler.ScheduleWake(wakeAt);
            RefreshSchedules();
            PersistSettings();
            SetLastActionMessage($"Wake-up set for {wakeAt:yyyy-MM-dd HH:mm}");
        }
        catch (Exception ex)
        {
            Warn($"Unable to set the wake-up time: {ex.Message}");
        }
    }

    private void CancelWake()
    {
        if (_wakeScheduler is null)
        {
            return;
        }

        try
        {
            _wakeScheduler.CancelWake();
            RefreshSchedules();
            PersistSettings();
            SetLastActionMessage("Wake-up canceled");
        }
        catch (Exception ex)
        {
            Warn($"Unable to cancel the wake-up: {ex.Message}");
        }
    }

    // ══════════ Mouse mover ══════════

    private void ToggleMouseSimulator()
    {
        if (_mouseSimulator.IsRunning)
        {
            _mouseSimulator.Stop();
            MouseSimRunning = false;
            SetLastActionMessage("Mouse mover stopped");
            return;
        }

        try
        {
            var min = ParseInt(MouseSimMinInput, "Min interval (sec)", 1, 3600);
            var max = ParseInt(MouseSimMaxInput, "Max interval (sec)", 1, 3600);

            if (max < min)
            {
                Warn("Max interval must be >= min interval.");
                return;
            }

            _mouseSimulator.Start(min, max);
            MouseSimRunning = true;
            PersistSettings();
            SetLastActionMessage($"Mouse mover started ({min}-{max}s)");
        }
        catch (Exception ex)
        {
            Warn(ex.Message);
        }
    }

    // ══════════ Settings flyout actions ══════════

    private void ApplyAdvancedSettings()
    {
        try
        {
            var poll = ParseInt(PollIntervalInput, "Poll interval (sec)", 2, 60);
            var cooldown = ParseInt(CooldownInput, "Cooldown (sec)", 0, 300);

            var options = _engine.GetBehaviorOptions() with
            {
                PollIntervalSeconds = poll,
                DisableCooldownSeconds = cooldown
            };
            _engine.UpdateBehaviorOptions(options);
            PopulateBehaviorInputs(_engine.GetBehaviorOptions());

            PersistSettings();
            SetLastActionMessage("Advanced settings applied");
        }
        catch (Exception ex)
        {
            Warn(ex.Message);
        }
    }

    private void ResetToDefaults()
    {
        try
        {
            if (IsSessionActive)
            {
                StopSession("Session stopped");
            }

            if (IsIndefiniteActive)
            {
                ReleaseIndefiniteHold();
            }

            // Only the selected mode's card is shown, so a timer left running
            // after switching back to the default mode would have no Cancel button.
            if (IsPowerCountdownVisible)
            {
                CancelPowerAction();
            }

            var defaults = SmartAwakeBehaviorOptions.Default;
            SelectedTheme = AppThemeMode.System;
            SelectedAccent = AccentChoice.Terracotta;
            _engine.UpdateBehaviorOptions(defaults);
            PopulateBehaviorInputs(defaults);
            ThresholdKbpsInput = defaults.DownloadThresholdKbps.ToString("0.##", CultureInfo.InvariantCulture);
            IdleTimeoutInput = defaults.IdleTimeoutMinutes.ToString(CultureInfo.InvariantCulture);

            _rememberIndefiniteHold = false;
            OnPropertyChanged(nameof(RememberIndefiniteHold));
            UseHoldUntil = false;
            HoldUntilTimeInput = "18:00";
            LowMemoryMode = false;
            ScreensaverEnabled = false;
            ScreensaverMinutes = 5;
            ScreensaverKeepsPcOn = true;
            _screensaverMonitorSettings = [];
            RefreshScreensaverMonitors();
            SetPowerTimerFollowsClock(true);

            IsStayAwakeModeSelected = true;
            SelectedCondition = StayAwakeCondition.DownloadsFinish;
            SelectedEndAction = SessionEndAction.AllowSleep;
            TaskCpuThresholdInput = "5";
            TaskIdleMinutesInput = "5";
            PowerAfterMinutesInput = "30";
            MouseSimMinInput = "5";
            MouseSimMaxInput = "15";

            _suppressDisplayModeUpdate = true;
            try { SelectedDisplayBehaviorMode = DisplayBehaviorMode.KeepScreenOn; }
            finally { _suppressDisplayModeUpdate = false; }
            _engine.SetDisplayBehaviorMode(DisplayBehaviorMode.KeepScreenOn);

            PersistSettings();
            SetLastActionMessage("All settings reset to defaults");
        }
        catch (Exception ex)
        {
            Warn($"Unable to reset settings: {ex.Message}");
        }
    }

    // ══════════ Settings persistence ══════════

    private void LoadAndApplySettings()
    {
        _isRestoringSettings = true;

        try
        {
            var settings = _settingsStore.Load();
            _selectedTheme = Enum.IsDefined(settings.AppearanceTheme) ? settings.AppearanceTheme : AppThemeMode.System;
            _selectedAccent = Enum.IsDefined(settings.Accent) ? settings.Accent : AccentChoice.Terracotta;
            AppThemeService.SetAppearance(_selectedTheme, _selectedAccent);

            var behavior = new SmartAwakeBehaviorOptions(
                DownloadThresholdKbps: settings.DownloadThresholdKbps,
                PollIntervalSeconds: settings.PollIntervalSeconds,
                IdleTimeoutMinutes: settings.IdleTimeoutMinutes,
                DisableCooldownSeconds: settings.DisableCooldownSeconds);

            _engine.UpdateBehaviorOptions(behavior);
            PopulateBehaviorInputs(_engine.GetBehaviorOptions());

            var applied = _engine.GetBehaviorOptions();
            ThresholdKbpsInput = applied.DownloadThresholdKbps.ToString("0.##", CultureInfo.InvariantCulture);
            IdleTimeoutInput = applied.IdleTimeoutMinutes.ToString(CultureInfo.InvariantCulture);

            var displayMode = Enum.IsDefined(settings.DisplayMode) ? settings.DisplayMode : DisplayBehaviorMode.KeepScreenOn;
            _suppressDisplayModeUpdate = true;
            try { SelectedDisplayBehaviorMode = displayMode; }
            finally { _suppressDisplayModeUpdate = false; }
            _engine.SetDisplayBehaviorMode(displayMode);

            // v2 sessions never auto-arm on startup; the engine idles until the
            // user starts one.
            _engine.SetSmartMode(false);

            _selectedMainMode = Enum.IsDefined(settings.SelectedMainMode) ? settings.SelectedMainMode : MainMode.StayAwakeUntilCondition;
            _selectedCondition = Enum.IsDefined(settings.AwakeCondition) ? settings.AwakeCondition : StayAwakeCondition.DownloadsFinish;
            _selectedEndAction = Enum.IsDefined(settings.EndAction) ? settings.EndAction : SessionEndAction.AllowSleep;
            _taskCpuThresholdInput = settings.TaskCpuThresholdPercent.ToString("0.##", CultureInfo.InvariantCulture);
            _taskIdleMinutesInput = Math.Clamp(settings.TaskIdleMinutes, 1, 1440).ToString(CultureInfo.InvariantCulture);
            _useMaxDurationCap = settings.UseMaxDurationCap;
            _maxDurationHoursInput = Math.Clamp(settings.MaxDurationHours, 0.05, 168).ToString("0.##", CultureInfo.InvariantCulture);
            _powerAfterMinutesInput = Math.Clamp(settings.PowerTimerMinutes, 1, 10080).ToString(CultureInfo.InvariantCulture);

            if (_wakeScheduler is not null && settings.WakeAtLocal.HasValue && settings.WakeAtLocal.Value > DateTime.Now)
            {
                _wakeScheduler.ScheduleWake(settings.WakeAtLocal.Value);
            }

            if (settings.PowerAction.HasValue && settings.PowerActionAtLocal.HasValue && settings.PowerActionAtLocal.Value > DateTime.Now)
            {
                _selectedPowerAction = settings.PowerAction.Value;
                _powerActionScheduler.ScheduleAt(settings.PowerAction.Value, settings.PowerActionAtLocal.Value);
                _engine.SetKeepAwakeFor(settings.PowerActionAtLocal.Value - DateTime.Now);
            }

            // Windows is the source of truth for "Start with Windows": the installer or Task
            // Manager may have changed it since settings.json was saved, so never overwrite it
            // from the file. Only fold an older installer's Startup-folder shortcut into the Run
            // value, keeping its current on/off state.
            if (_startupManager.HasLegacyShortcut)
            {
                try { _startupManager.SetEnabled(_startupManager.IsEnabled()); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    Console.WriteLine($"[Startup] Couldn't replace the old startup shortcut: {ex.Message}");
                }
            }

            _suppressStartupUpdate = true;
            try { StartWithWindows = _startupManager.IsEnabled(); }
            finally { _suppressStartupUpdate = false; }

            _showWindowOnStart = settings.ShowWindowOnStart;
            _openMaximizedOnStart = settings.OpenMaximizedOnStart;
            _rememberIndefiniteHold = settings.RememberIndefiniteHold;
            _useHoldUntil = settings.HoldUntilEnabled;
            _holdUntilTimeInput = string.IsNullOrWhiteSpace(settings.HoldUntilTime) ? "18:00" : settings.HoldUntilTime;
            _lowMemoryMode = settings.LowMemoryMode;
            _screensaverEnabled = settings.ScreensaverEnabled;
            // The picker can only show one of its own values.
            _screensaverMinutes = AvailableScreensaverMinutes.MinBy(m => Math.Abs((long)m - settings.ScreensaverMinutes));
            _screensaverKeepsPcOn = settings.ScreensaverKeepsPcOn;
            _screensaverMonitorSettings = (settings.ScreensaverMonitors ?? [])
                .Where(m => !string.IsNullOrEmpty(m?.DevicePath) && Enum.IsDefined(m.Style)).ToList();
            _powerActionScheduler.FollowSystemClock = settings.PowerTimerFollowsClock;
            _mouseSimMinInput = settings.MouseSimMinSeconds.ToString();
            _mouseSimMaxInput = settings.MouseSimMaxSeconds.ToString();

            _stopMouseHotkeyModifiers = settings.StopMouseHotkeyModifiers;
            _stopMouseHotkeyVirtualKey = settings.StopMouseHotkeyVirtualKey;
            // Guard against a settings file that predates the hotkey (both zero).
            if (_stopMouseHotkeyModifiers == 0 || _stopMouseHotkeyVirtualKey == 0)
            {
                _stopMouseHotkeyModifiers = HotkeyUtil.DefaultModifiers;
                _stopMouseHotkeyVirtualKey = HotkeyUtil.DefaultVirtualKey;
            }

            // Resume a remembered indefinite hold (reboot, crash, or plain
            // app restart) when the user opted in and it was active last run.
            // A timed hold resumes only if its end time hasn't passed meanwhile.
            if (settings.RememberIndefiniteHold && settings.KeepAwakeIndefinitely &&
                (settings.KeepAwakeUntilLocal is null || settings.KeepAwakeUntilLocal > DateTime.Now))
            {
                _selectedMainMode = MainMode.StayAwakeIndefinitely;
                StartIndefiniteHold(settings.KeepAwakeUntilLocal);
                SetLastActionMessage(settings.KeepAwakeUntilLocal is { } until
                    ? $"Resumed hold from last session, until {FormatHoldEnd(until)}"
                    : "Resumed indefinite hold from last session");
            }

            OnPropertyChanged(string.Empty); // refresh every binding once
        }
        catch (Exception ex)
        {
            Warn($"Settings restore warning: {ex.Message}");
        }
        finally
        {
            _isRestoringSettings = false;
        }
    }

    private void PersistSettings()
    {
        if (_isRestoringSettings)
        {
            return;
        }

        var behavior = _engine.GetBehaviorOptions();

        var settings = new SmartAwakeSettings
        {
            AppearanceTheme = _selectedTheme,
            Accent = _selectedAccent,
            SmartModeEnabled = false,
            // Reused v1 field: records whether the hold should be re-engaged
            // on the next launch (only when the user opted in).
            KeepAwakeIndefinitely = _rememberIndefiniteHold && IsIndefiniteActive,
            KeepAwakeUntilLocal = _rememberIndefiniteHold && IsIndefiniteActive ? _indefiniteUntilLocal : null,
            WakeAtLocal = _wakeScheduler?.ScheduledWakeLocal,
            PowerAction = _powerActionScheduler.ScheduledAction,
            PowerActionAtLocal = _powerActionScheduler.ScheduledAtLocal,
            StartWithWindows = _startupManager.IsEnabled(),
            DisplayMode = _engine.GetDisplayBehaviorMode(),
            DownloadThresholdKbps = ParseOr(_thresholdKbpsInput, behavior.DownloadThresholdKbps),
            PollIntervalSeconds = behavior.PollIntervalSeconds,
            IdleTimeoutMinutes = (int)ParseOr(_idleTimeoutInput, behavior.IdleTimeoutMinutes),
            DisableCooldownSeconds = behavior.DisableCooldownSeconds,
            ShowWindowOnStart = _showWindowOnStart,
            OpenMaximizedOnStart = _openMaximizedOnStart,
            RememberIndefiniteHold = _rememberIndefiniteHold,
            HoldUntilEnabled = _useHoldUntil,
            HoldUntilTime = _holdUntilTimeInput,
            LowMemoryMode = _lowMemoryMode,
            ScreensaverEnabled = _screensaverEnabled,
            ScreensaverMinutes = _screensaverMinutes,
            ScreensaverKeepsPcOn = _screensaverKeepsPcOn,
            ScreensaverMonitors = _screensaverMonitorSettings,
            PowerTimerFollowsClock = _powerActionScheduler.FollowSystemClock,
            MouseSimMinSeconds = int.TryParse(_mouseSimMinInput, out var simMin) ? simMin : 5,
            MouseSimMaxSeconds = int.TryParse(_mouseSimMaxInput, out var simMax) ? simMax : 15,
            StopMouseHotkeyModifiers = _stopMouseHotkeyModifiers,
            StopMouseHotkeyVirtualKey = _stopMouseHotkeyVirtualKey,
            SelectedMainMode = _selectedMainMode,
            AwakeCondition = _selectedCondition,
            EndAction = _selectedEndAction,
            TaskCpuThresholdPercent = ParseOr(_taskCpuThresholdInput, 5),
            TaskIdleMinutes = (int)ParseOr(_taskIdleMinutesInput, 5),
            PowerTimerMinutes = (int)ParseOr(_powerAfterMinutesInput, 30),
            UseMaxDurationCap = _useMaxDurationCap,
            MaxDurationHours = ParseOr(_maxDurationHoursInput, 2)
        };

        _settingsStore.Save(settings);
    }

    private static double ParseOr(string value, double fallback)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : fallback;
    }

    private void PopulateBehaviorInputs(SmartAwakeBehaviorOptions options)
    {
        PollIntervalInput = options.PollIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        CooldownInput = options.DisableCooldownSeconds.ToString(CultureInfo.InvariantCulture);
    }

    private void SyncDisplayBehaviorModeFromEngine()
    {
        _suppressDisplayModeUpdate = true;
        try { SelectedDisplayBehaviorMode = _engine.GetDisplayBehaviorMode(); }
        finally { _suppressDisplayModeUpdate = false; }
    }

    // ══════════ Schedules / countdown ══════════

    private void RefreshSchedules()
    {
        WakeScheduleText = _wakeScheduler is null
            ? "Unavailable"
            : _wakeScheduler.ScheduledWakeLocal is { } wakeAt
                ? FormatScheduledTime(wakeAt)
                : "Not scheduled";

        OnPropertyChanged(nameof(IsWakeScheduled));
        NotifyPowerCountdownProperties();
        NotifyHeroProperties();
        UpdateCountdownTimerState();
    }

    /// <summary>
    /// Ticks once per second while a countdown is visible so the overlay
    /// stays current.
    /// </summary>
    private void OnCountdownTick()
    {
        // Max-duration cap: force the end action once the deadline passes even
        // if the download/task condition hasn't finished on its own.
        if (IsSessionActive && _activeMaxDeadlineLocal is { } deadline && DateTime.Now >= deadline)
        {
            var hoursLabel = _maxDurationHoursInput;
            CompleteSession($"Time cap ({hoursLabel}h) reached");
            return;
        }

        if (IsIndefiniteActive && _indefiniteUntilLocal is { } holdUntil && DateTime.Now >= holdUntil)
        {
            ReleaseIndefiniteHold();
            SetLastActionMessage($"Hold ended at {holdUntil:HH:mm} — the PC may sleep naturally now");
            SleepAllowed?.Invoke(this, EventArgs.Empty);
            PersistSettings();
            return;
        }

        if (_isPresentationActive && IsMaxCapArmed) OnPropertyChanged(nameof(MaxCapStatusText));

        // A wake time that has already passed fired the Win32 timer; clear the
        // stale schedule so the status line doesn't show a past time.
        if (_wakeScheduler?.ScheduledWakeLocal is { } wakeAt && wakeAt <= DateTime.Now)
        {
            try
            {
                _wakeScheduler.CancelWake();
                SetLastActionMessage("Wake-up time reached");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MainViewModel] Wake cleanup warning: {ex.Message}");
            }

            return; // CancelWake triggers RefreshSchedules via ScheduleChanged.
        }

        if (_isPresentationActive)
        {
            if (IsPowerCountdownVisible) OnPropertyChanged(nameof(PowerCountdownText));
            if (IsIndefiniteActive) OnPropertyChanged(nameof(IndefiniteStatusText));
            if (IsIndefiniteModeSelected && _useHoldUntil && !IsIndefiniteActive) OnPropertyChanged(nameof(HoldUntilHintText));
        }
        UpdateCountdownTimerState();
    }

    private void NotifyPowerCountdownProperties()
    {
        OnPropertyChanged(nameof(IsPowerCountdownVisible));
        OnPropertyChanged(nameof(IsPowerPaused));
        OnPropertyChanged(nameof(PowerPauseButtonText));
        OnPropertyChanged(nameof(PowerOverlayCaption));
        OnPropertyChanged(nameof(PowerCountdownText));
        OnPropertyChanged(nameof(PowerOverlayDetail));
    }

    private void NotifyHeroProperties()
    {
        OnPropertyChanged(nameof(VisualStateKey));
        OnPropertyChanged(nameof(StatusIndicatorText));
        OnPropertyChanged(nameof(StatusDescription));
        OnPropertyChanged(nameof(ProtectionSummary));
        OnPropertyChanged(nameof(ConfigSummaryText));
        OnPropertyChanged(nameof(ShowTaskCpuMetric));
        OnPropertyChanged(nameof(CanChangeMode));
        OnPropertyChanged(nameof(IsModeLocked));
        OnPropertyChanged(nameof(ModeLockHintText));
        OnPropertyChanged(nameof(IsMaxCapArmed));
        OnPropertyChanged(nameof(MaxCapStatusText));
        OnPropertyChanged(nameof(ShowIndefinitePrompt));
        OnPropertyChanged(nameof(ShowStayAwakePrompt));
        OnPropertyChanged(nameof(ShowPowerTimerPrompt));
    }

    private void UpdateCountdownTimerState()
    {
        var holdDeadline = IsIndefiniteActive ? _indefiniteUntilLocal : null;
        var needsTicking = _wakeScheduler?.ScheduledWakeLocal is not null ||
            _activeMaxDeadlineLocal is not null ||
            holdDeadline is not null ||
            (_isPresentationActive && (_powerActionScheduler.ScheduledAction is not null || IsIndefiniteActive));

        // Hidden windows need only deadline callbacks, not one-second repaint
        // ticks. The power scheduler owns its own cancellable one-shot timer.
        var interval = TimeSpan.FromSeconds(1);
        if (!_isPresentationActive && needsTicking)
        {
            var deadline = _activeMaxDeadlineLocal ?? DateTime.MaxValue;
            if (_wakeScheduler?.ScheduledWakeLocal is { } wakeAt && wakeAt < deadline) deadline = wakeAt;
            if (holdDeadline is { } holdEnd && holdEnd < deadline) deadline = holdEnd;
            interval = TimeSpan.FromMilliseconds(Math.Clamp((deadline - DateTime.Now).TotalMilliseconds, 50, 86400000));
        }
        if (_countdownTimer.Interval != interval) _countdownTimer.Interval = interval;

        if (needsTicking && !_countdownTimer.IsEnabled)
        {
            _countdownTimer.Start();
        }
        else if (!needsTicking && _countdownTimer.IsEnabled)
        {
            _countdownTimer.Stop();
        }
    }

    // ══════════ Helpers ══════════

    private static string DescribeMainMode(MainMode mode) => mode switch
    {
        MainMode.StayAwakeUntilCondition => "Stay-awake mode",
        MainMode.StayAwakeIndefinitely => "Indefinite hold mode",
        MainMode.PowerTimer => "Power timer mode",
        _ => mode.ToString()
    };

    private static string DescribeEndAction(SessionEndAction action)
    {
        return action switch
        {
            SessionEndAction.Sleep => "put the PC to sleep",
            SessionEndAction.Hibernate => "hibernate the PC",
            SessionEndAction.ShutDown => "shut the PC down",
            _ => "let the PC sleep naturally"
        };
    }

    private static string FormatCountdown(TimeSpan remaining)
    {
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        return remaining.TotalDays >= 1
            ? $"{(int)remaining.TotalDays}d {remaining:hh\\:mm\\:ss}"
            : remaining.ToString(@"hh\:mm\:ss");
    }

    private static DateTime BuildDateTime(DateTime date, string timeText, string fieldName)
    {
        if (!TimeSpan.TryParseExact(timeText, @"hh\:mm", CultureInfo.InvariantCulture, out var time) &&
            !TimeSpan.TryParse(timeText, CultureInfo.InvariantCulture, out time))
        {
            throw new InvalidOperationException($"{fieldName} must use HH:mm format.");
        }

        var dateTime = date.Date.Add(time);

        if (dateTime <= DateTime.Now)
        {
            throw new InvalidOperationException($"{fieldName} must be in the future.");
        }

        return dateTime;
    }

    private static int ParseInt(string value, string fieldName, int min, int max)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new InvalidOperationException($"{fieldName} must be a valid number.");
        }

        if (parsed < min || parsed > max)
        {
            throw new InvalidOperationException($"{fieldName} must be between {min} and {max}.");
        }

        return parsed;
    }

    private static double ParseDouble(string value, string fieldName, double min, double max)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new InvalidOperationException($"{fieldName} must be a valid number.");
        }

        if (double.IsNaN(parsed) || double.IsInfinity(parsed) || parsed < min || parsed > max)
        {
            throw new InvalidOperationException($"{fieldName} must be between {min} and {max}.");
        }

        return parsed;
    }

    private static string FormatScheduledTime(DateTime localDateTime)
    {
        var delta = localDateTime - DateTime.Now;

        if (delta <= TimeSpan.Zero)
        {
            return $"{FormatLocalDateTime(localDateTime)} (due now)";
        }

        return $"{FormatLocalDateTime(localDateTime)} ({FormatRelativeDelta(delta)})";
    }

    private static string FormatLocalDateTime(DateTime localDateTime)
    {
        return $"{localDateTime:ddd, dd MMM yyyy} at {localDateTime:HH:mm}";
    }

    private static string FormatRelativeDelta(TimeSpan delta)
    {
        if (delta.TotalDays >= 1)
        {
            var days = (int)Math.Floor(delta.TotalDays);
            var hours = delta.Hours;
            return hours > 0 ? $"in {days}d {hours}h" : $"in {days}d";
        }

        if (delta.TotalHours >= 1)
        {
            return $"in {delta.TotalHours:0.#}h";
        }

        return $"in {Math.Max(1, (int)Math.Ceiling(delta.TotalMinutes))}m";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
        }

        return $"{Math.Max(0, (int)duration.TotalSeconds)}s";
    }

    private void SetLastActionMessage(string message)
    {
        LastActionMessage = message;
        Console.WriteLine($"[MainViewModel] {message}");
    }

    private void Warn(string message)
    {
        LastActionMessage = message;
        Console.WriteLine($"[MainViewModel] {message}");
        WarningRequested?.Invoke(message);
    }

    private void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;

        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _ = dispatcher.BeginInvoke(action);
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        if (propertyName is not null && DerivedProperties.TryGetValue(propertyName, out var derived))
        {
            foreach (var name in derived)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }
    }
}
