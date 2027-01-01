using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using Wpf.Ui.Controls;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using WpfApplication = System.Windows.Application;
// Custom dark dialogs replace WpfMessageBox

namespace SmartAwake;

public partial class MainWindow : FluentWindow
{
    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_STOP_MOUSE_SIM = 1;

    private bool _hotkeyRegistered;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, nint minimumWorkingSetSize, nint maximumWorkingSetSize);

    private readonly MainViewModel _viewModel;
    private Snackbar? _snackbar;

    private readonly Drawing.Icon _activeIcon;
    private readonly Drawing.Icon _forcedIcon;
    private readonly Drawing.Icon _idleIcon;
    private readonly Drawing.Icon _offIcon;

    private readonly Forms.ContextMenuStrip _trayMenu;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Forms.ToolStripMenuItem _trayMouseMoverItem;
    private readonly System.Windows.Threading.DispatcherTimer _trayCountdownTimer =
        new(System.Windows.Threading.DispatcherPriority.Background);
    private Drawing.Icon? _countdownIcon;
    private string? _countdownIconKey;
    private readonly ScreenBlackout _screenBlackout = new();
    private readonly ScreensaverService _screensaver;

    private bool _isExiting;
    private bool _isDisposed;
    private string? _lastVisualState;
    private bool? _lastPresentationActive;
    private readonly System.Windows.Threading.DispatcherTimer _memoryTrimTimer =
        new(System.Windows.Threading.DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(5) };

    public MainWindow()
    {
        InitializeComponent();

        // Clamp before the HWND exists: an initial size that exceeds the
        // work area makes the shell show the window maximized on small screens.
        if (Height > SystemParameters.WorkArea.Height - 20)
        {
            Height = SystemParameters.WorkArea.Height - 20;
        }

        if (Width > SystemParameters.WorkArea.Width - 20)
        {
            Width = SystemParameters.WorkArea.Width - 20;
        }


        _viewModel = new MainViewModel();
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.WarningRequested = OnWarningRequested;
        _viewModel.TaskFilterApplied += OnTaskFilterApplied;
        _viewModel.ConfirmPowerActionRequested = ConfirmRiskyPowerAction;
        _viewModel.ConfirmSessionEndRequested = ConfirmRiskySessionEndAction;
        _viewModel.ConfirmUpdateRequested = ConfirmUpdate;
        _viewModel.InfoRequested = OnInfoRequested;
        _viewModel.ExitForUpdateRequested += (_, _) => _ = ExitApplicationAsync();
        _viewModel.ScreenBlackoutRequested += OnScreenBlackoutRequested;
        _viewModel.HotkeyChanged += (_, _) => RegisterConfiguredHotkey();
        _screenBlackout.Dismissed += (_, _) => _viewModel.SetScreenBlackoutActive(false);
        _screensaver = new ScreensaverService(
            () => _viewModel.ScreensaverOptions,
            () => _viewModel.IsHoldingDisplay,
            () => _isExiting || _screenBlackout.IsActive || _viewModel.IsScreenPoweredOff);
        _viewModel.ScreensaverOptionsChanged += (_, _) => _screensaver.Refresh();
        _viewModel.ScreensaverStartRequested += (_, _) => _screensaver.StartNow();
        _viewModel.SleepAllowed += (_, _) => _screensaver.AllowSleep();
        _screensaver.Refresh();

        DataContext = _viewModel;

        _activeIcon = CreateBrandIcon(Drawing.Color.FromArgb(34, 197, 94));
        _forcedIcon = CreateBrandIcon(Drawing.Color.FromArgb(233, 162, 123));
        _idleIcon = CreateBrandIcon(Drawing.Color.FromArgb(148, 163, 184));
        _offIcon = CreateBrandIcon(Drawing.Color.FromArgb(71, 85, 105));

        _trayMenu = new Forms.ContextMenuStrip();
        _trayMenu.Items.Add(new Forms.ToolStripMenuItem("Open Smart Awake", null, (_, _) => ShowFromTray()));
        _trayMouseMoverItem = new Forms.ToolStripMenuItem("Mouse mover", null, (_, _) => ToggleMouseMoverFromTray())
        {
            Checked = _viewModel.MouseSimRunning
        };
        _trayMenu.Items.Add(_trayMouseMoverItem);
        _trayMenu.Items.Add(new Forms.ToolStripMenuItem("Start screensaver", null, (_, _) => _screensaver.StartNow()));
        _trayMenu.Items.Add(new Forms.ToolStripMenuItem("Stop everything", null, (_, _) => StopEverythingFromTray()));
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add(new Forms.ToolStripMenuItem("Exit", null, (_, _) => _ = ExitApplicationAsync()));

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _idleIcon,
            Text = "Smart Awake | Starting...",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };

        // Open on a single left click; the context menu stays on right click.
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                ShowFromTray();
            }
        };
        _trayIcon.DoubleClick += (_, _) => ShowFromTray();
        AppThemeService.Changed += OnAppearanceChanged;
        _trayCountdownTimer.Tick += (_, _) => UpdateTrayState();
        _memoryTrimTimer.Tick += (_, _) => TrimMemory();
        // Exact time is refreshed on hover; the icon itself only redraws when
        // its compact digits change (once/minute, then once/second near zero).
        _trayIcon.MouseMove += (_, _) => UpdateTrayState();
        IsVisibleChanged += (_, _) => UpdatePresentationActivity();
        StateChanged += (_, _) => UpdatePresentationActivity();

        if (_viewModel.ShowWindowOnStart && _viewModel.OpenMaximizedOnStart)
        {
            WindowState = WindowState.Maximized;
        }

        // If starting minimized to tray, prevent the window from ever
        // appearing on screen by hiding it before the first render.
        if (!_viewModel.ShowWindowOnStart)
        {
            WindowState = WindowState.Minimized;
            ShowInTaskbar = false;
            Visibility = Visibility.Hidden;
        }

        SizeChanged += (_, _) => ApplyModeLayout();
        _lockHintTimer.Tick += (_, _) => HideLockHint();

        Loaded += (_, _) =>
        {
            ApplyModeLayout();
            UpdatePresentationActivity();
            UpdateStatusVisualState();
            UpdateTrayState();

            // A DatePicker grabs keyboard focus during initialization, which
            // scrolls the page down. Snap back to the top once layout settles.
            _ = Dispatcher.BeginInvoke(MainScroll.ScrollToTop, System.Windows.Threading.DispatcherPriority.ContextIdle);

            if (!_viewModel.ShowWindowOnStart)
            {
                Hide();
                // Restore defaults so the window looks normal when opened from tray
                WindowState = WindowState.Normal;
                ShowInTaskbar = true;
            }
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        var hwndSource = HwndSource.FromHwnd(hwnd);
        hwndSource?.AddHook(WndProc);

        _viewModel.SetWindowHandle(hwnd);

        RegisterConfiguredHotkey();

        CenterOnScreen(Forms.Screen.FromHandle(hwnd));
    }

    /// <summary>
    /// Registers the user-configured global stop-mouse hotkey, replacing any
    /// previously registered one. Warns non-blockingly if Windows rejects it
    /// (e.g. the combo is already claimed by another app).
    /// </summary>
    private void RegisterConfiguredHotkey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (_hotkeyRegistered)
        {
            UnregisterHotKey(hwnd, HOTKEY_STOP_MOUSE_SIM);
            _hotkeyRegistered = false;
        }

        var modifiers = _viewModel.StopMouseHotkeyModifiers;
        var vk = _viewModel.StopMouseHotkeyVirtualKey;

        if (RegisterHotKey(hwnd, HOTKEY_STOP_MOUSE_SIM, modifiers, vk))
        {
            _hotkeyRegistered = true;
        }
        else
        {
            Console.WriteLine($"[MainWindow] WARNING: Failed to register hotkey {_viewModel.StopMouseHotkeyText} — it may be in use by another application.");

            // Only surface this once the window is up; a failure during startup
            // (still hidden in the tray) would otherwise raise a modal dialog.
            if (IsLoaded)
            {
                OnWarningRequested($"Couldn't register the shortcut {_viewModel.StopMouseHotkeyText}. Another app may already use it — pick a different combination.");
            }
        }
    }

    /// <summary>
    /// Clamps the window to the given screen's work area and centers it there.
    /// </summary>
    private void CenterOnScreen(Forms.Screen screen)
    {
        var source = PresentationSource.FromVisual(this);
        var dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        var dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;

        var workHeight = screen.WorkingArea.Height / dpiY;
        var workWidth = screen.WorkingArea.Width / dpiX;

        if (Height > workHeight - 20)
        {
            Height = workHeight - 20;
        }

        if (Width > workWidth - 20)
        {
            Width = workWidth - 20;
        }

        Left = (workWidth - Width) / 2 + screen.WorkingArea.Left / dpiX;
        Top = (workHeight - Height) / 2 + screen.WorkingArea.Top / dpiY;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_STOP_MOUSE_SIM)
        {
            // Toggle: start the mouse mover if it's stopped, stop it if running.
            _viewModel.ToggleMouseSimCommand.Execute(null);

            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.VisualStateKey) or "")
        {
            UpdateStatusVisualState();
        }

        if (e.PropertyName is nameof(MainViewModel.VisualStateKey) or nameof(MainViewModel.StatusIndicatorText)
            or nameof(MainViewModel.FormattedSpeed) or nameof(MainViewModel.IsPowerCountdownVisible)
            or nameof(MainViewModel.IsPowerPaused) or nameof(MainViewModel.PowerOverlayDetail) or "")
        {
            UpdateTrayState();
        }

        if (e.PropertyName is nameof(MainViewModel.CanChangeMode) && _viewModel.CanChangeMode)
        {
            HideLockHint(animate: false);
        }

        if (e.PropertyName is nameof(MainViewModel.IsStayAwakeModeSelected) or nameof(MainViewModel.IsIndefiniteModeSelected)
            or nameof(MainViewModel.IsPowerTimerModeSelected) or "")
        {
            ApplyModeLayout();
        }

        if (e.PropertyName is nameof(MainViewModel.MouseSimRunning) or "")
        {
            _trayMouseMoverItem.Checked = _viewModel.MouseSimRunning;
        }

        // The blackout only makes sense while awake is held in blackout mode.
        if (e.PropertyName is nameof(MainViewModel.IsAwake) or nameof(MainViewModel.SelectedDisplayBehaviorMode))
        {
            if (_screenBlackout.IsActive &&
                (!_viewModel.IsAwake || _viewModel.SelectedDisplayBehaviorMode != DisplayBehaviorMode.TurnScreenOffNoLock))
            {
                _screenBlackout.Close();
            }
        }
    }

    private void OnScreenBlackoutRequested(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => OnScreenBlackoutRequested(sender, e));
            return;
        }

        if (_isExiting || _screenBlackout.IsActive)
        {
            return;
        }

        _screensaver.Stop();
        _viewModel.SetScreenBlackoutActive(true);
        _screenBlackout.Show();
    }

    private void OnWarningRequested(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => OnWarningRequested(message));
            return;
        }

        // Non-blocking snackbar while the window is on screen; a warning
        // raised while hidden in the tray still needs a real dialog.
        if (IsVisible)
        {
            ShowSnackbar(message, "Warning", SymbolRegular.Warning24, TimeSpan.FromSeconds(5));
            return;
        }

        SmartAwakeDialog.ShowWarning(this, message);
    }

    private bool ConfirmRiskyPowerAction(ScheduledPowerAction action, DateTime runAt)
    {
        if (action == ScheduledPowerAction.Sleep)
        {
            return true;
        }

        return SmartAwakeDialog.ShowConfirmation(
            this,
            $"You are scheduling '{action.ToDisplayText()}' at {runAt:yyyy-MM-dd HH:mm:ss}.\n\nThis can interrupt active work. Continue?",
            "Confirm Power Action",
            "Continue",
            "Cancel");
    }

    private bool ConfirmRiskySessionEndAction(string message)
    {
        return SmartAwakeDialog.ShowConfirmation(
            this,
            message,
            "Confirm End Action",
            "Continue",
            "Cancel");
    }

    private bool ConfirmUpdate(UpdateInfo update, bool isInstalledCopy)
    {
        var notes = update.Notes.Length > 400 ? update.Notes[..397] + "…" : update.Notes;
        var header = $"Smart Awake {update.Version} is available (you have {_viewModel.AppVersionText}).";
        if (notes.Length > 0) header += $"\n\n{notes}";

        return isInstalledCopy
            ? SmartAwakeDialog.ShowConfirmation(
                this,
                $"{header}\n\nSmart Awake will close, install the update, and reopen. Anything running (a watch, hold, or power timer) will stop.",
                "Update Available",
                "Update now",
                "Later")
            : SmartAwakeDialog.ShowConfirmation(
                this,
                $"{header}\n\nThis is a portable copy, so the update can't be installed automatically. Open the download page?",
                "Update Available",
                "Open download page",
                "Later");
    }

    // ── Running-task picker (select2-style: search box inside the dropdown) ──
    // The list highlight is separate from SelectedTask, so filtering never changes
    // the chosen task; only a click or Enter commits.

    private void TaskPickerToggle_OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is System.Windows.Input.Key.Down or System.Windows.Input.Key.F4)
        {
            TaskPickerPopup.IsOpen = true;
            e.Handled = true;
        }
    }

    private void TaskPickerToggle_OnPreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        // Typing on the closed picker opens it and starts the search with that text.
        if (string.IsNullOrWhiteSpace(e.Text))
        {
            return;
        }

        TaskPickerPopup.IsOpen = true;
        TaskSearchBox.Text = e.Text;
        TaskSearchBox.CaretIndex = TaskSearchBox.Text.Length;
        e.Handled = true;
    }

    private void TaskPickerPopup_OnOpened(object? sender, EventArgs e)
    {
        TaskList.SelectedItem = _viewModel.SelectedTask;
        if (TaskList.SelectedItem is null && TaskList.Items.Count > 0)
        {
            TaskList.SelectedIndex = 0;
        }

        if (TaskList.SelectedItem is { } item)
        {
            TaskList.ScrollIntoView(item);
        }

        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => TaskSearchBox.Focus());

        // Windows 11 rounds the opaque popup's corners like its own menus; older Windows keeps them square.
        if (PresentationSource.FromVisual(TaskPickerPopup.Child) is System.Windows.Interop.HwndSource source)
        {
            var round = 2; // DWMWCP_ROUND
            _ = DwmSetWindowAttribute(source.Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void TaskPickerPopup_OnClosed(object? sender, EventArgs e)
    {
        _viewModel.TaskSearchText = string.Empty;
        if (TaskPickerToggle.IsKeyboardFocusWithin || TaskSearchBox.IsKeyboardFocusWithin || System.Windows.Input.Keyboard.FocusedElement is null)
        {
            TaskPickerToggle.Focus();
        }
    }

    private void TaskPickerPanel_OnMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        // A popup's events bubble on to its owner in the window. Without this, a wheel
        // turn the list can't use (already at the top or bottom) scrolled the page
        // behind it, which closed the dropdown.
        e.Handled = true;
    }

    private void MainScroll_OnScrollChanged(object sender, System.Windows.Controls.ScrollChangedEventArgs e)
    {
        // A Popup doesn't follow its anchor when the page scrolls, so close it rather than
        // leave it floating. The list's own scrolling bubbles here too; ignore that.
        if (e.OriginalSource == MainScroll && e.VerticalChange != 0 && TaskPickerPopup.IsOpen)
        {
            TaskPickerPopup.IsOpen = false;
        }
    }

    private void OnTaskFilterApplied(object? sender, EventArgs e)
    {
        // After the search narrows the rows, keep a visible row highlighted.
        if (!TaskPickerPopup.IsOpen)
        {
            return;
        }

        if (TaskList.SelectedItem is null && TaskList.Items.Count > 0)
        {
            TaskList.SelectedIndex = 0;
        }

        if (TaskList.SelectedItem is { } item)
        {
            TaskList.ScrollIntoView(item);
        }
    }

    private void TaskSearchBox_OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Navigation acts on what's typed so far, even inside the typing debounce.
        if (e.Key is System.Windows.Input.Key.Down or System.Windows.Input.Key.Up or System.Windows.Input.Key.Enter
            or System.Windows.Input.Key.Right or System.Windows.Input.Key.Left)
        {
            _viewModel.FlushTaskFilter();
        }

        switch (e.Key)
        {
            case System.Windows.Input.Key.Down:
                MoveTaskHighlight(+1);
                e.Handled = true;
                break;
            case System.Windows.Input.Key.Up:
                MoveTaskHighlight(-1);
                e.Handled = true;
                break;
            // Right/Left expand and collapse the highlighted app, like Task Manager,
            // once the caret is at the end of the search text.
            case System.Windows.Input.Key.Right when TaskSearchBox.CaretIndex == TaskSearchBox.Text.Length &&
                                                     TaskList.SelectedItem is RunningTaskInfo { HasChildren: true, IsExpanded: false } group:
                _viewModel.ToggleTaskExpanded(group);
                TaskList.SelectedItem = group;
                e.Handled = true;
                break;
            case System.Windows.Input.Key.Left when TaskSearchBox.CaretIndex == TaskSearchBox.Text.Length &&
                                                    TaskList.SelectedItem is RunningTaskInfo { Parent: var parent } row &&
                                                    (row.IsExpanded || parent is not null):
                var collapse = parent ?? row;
                if (collapse.IsExpanded) _viewModel.ToggleTaskExpanded(collapse);
                TaskList.SelectedItem = collapse;
                TaskList.ScrollIntoView(collapse);
                e.Handled = true;
                break;
            case System.Windows.Input.Key.Enter:
                CommitTaskPick(TaskList.SelectedItem);
                e.Handled = true;
                break;
            case System.Windows.Input.Key.Escape:
                TaskPickerPopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void TaskList_OnPreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (System.Windows.Controls.ItemsControl.ContainerFromElement(TaskList, e.OriginalSource as DependencyObject) is not System.Windows.Controls.ListBoxItem container)
        {
            return;
        }

        // The chevron expands or collapses the app's processes instead of picking it.
        if (container.DataContext is RunningTaskInfo { HasChildren: true } group && IsInsideExpandGlyph(e.OriginalSource as DependencyObject, container))
        {
            _viewModel.ToggleTaskExpanded(group);
            TaskList.SelectedItem = group;
            e.Handled = true;
            return;
        }

        CommitTaskPick(container.DataContext);
    }

    private static bool IsInsideExpandGlyph(DependencyObject? element, DependencyObject container)
    {
        for (var current = element; current is not null && current != container;
             current = current is System.Windows.Media.Visual
                 ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                 : LogicalTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { Name: "ExpandGlyph" })
            {
                return true;
            }
        }

        return false;
    }

    private void MoveTaskHighlight(int delta)
    {
        var count = TaskList.Items.Count;
        if (count == 0)
        {
            return;
        }

        TaskList.SelectedIndex = Math.Clamp(TaskList.SelectedIndex + delta, 0, count - 1);
        TaskList.ScrollIntoView(TaskList.SelectedItem);
    }

    private void CommitTaskPick(object? item)
    {
        if (item is not RunningTaskInfo task)
        {
            return;
        }

        _viewModel.SelectedTask = task;
        TaskPickerPopup.IsOpen = false;
    }

    private void OnInfoRequested(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => OnInfoRequested(message));
            return;
        }

        if (IsVisible)
        {
            ShowSnackbar(message, "Success", SymbolRegular.CheckmarkCircle24, TimeSpan.FromSeconds(4));
        }
    }

    /// <summary>
    /// Shows a snackbar tinted from the app palette (<paramref name="tone"/> is a palette name such as
    /// "Warning"). WPF-UI's own Caution/Success appearances use fixed orange/green fills that ignore
    /// the theme, so the colors are set as resource references and follow live theme changes.
    /// </summary>
    private void ShowSnackbar(string message, string tone, SymbolRegular icon, TimeSpan timeout)
    {
        _snackbar ??= new Snackbar(RootSnackbar) { Title = "Smart Awake" };
        // Transparent keeps the close button unfilled; the local brushes below replace the card's fill.
        _snackbar.SetCurrentValue(Snackbar.AppearanceProperty, ControlAppearance.Transparent);
        _snackbar.SetResourceReference(BackgroundProperty, tone + "SoftBrush");
        _snackbar.SetResourceReference(BorderBrushProperty, tone + "Brush");
        _snackbar.SetResourceReference(ForegroundProperty, tone + "Brush");
        _snackbar.SetResourceReference(Snackbar.ContentForegroundProperty, "TextPrimaryBrush");
        _snackbar.SetCurrentValue(ContentProperty, message);
        _snackbar.SetCurrentValue(Snackbar.IconProperty, new SymbolIcon(icon));
        _snackbar.SetCurrentValue(Snackbar.TimeoutProperty, timeout);
        _snackbar.Show(true);
    }

    private void ToggleMouseMoverFromTray()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(ToggleMouseMoverFromTray);
            return;
        }

        _viewModel.ToggleMouseSimCommand.Execute(null);
    }

    // Below this window width the three mode columns get too narrow to use,
    // so they collapse to one column behind a mode switch.
    private const double ThreeColumnMinWidth = 860;

    private void ApplyModeLayout()
    {
        var wide = ActualWidth >= ThreeColumnMinWidth || ActualWidth == 0;
        ModeTabs.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;

        PlaceModeColumn(SessionColumn, 0, _viewModel.IsStayAwakeModeSelected, wide);
        PlaceModeColumn(HoldColumn, 2, _viewModel.IsIndefiniteModeSelected, wide);
        PlaceModeColumn(PowerColumn, 4, _viewModel.IsPowerTimerModeSelected, wide);
    }

    private void PlaceModeColumn(FrameworkElement column, int wideColumn, bool selected, bool wide)
    {
        System.Windows.Controls.Grid.SetColumn(column, wide ? wideColumn : 0);
        System.Windows.Controls.Grid.SetColumnSpan(column, wide ? 1 : 5);

        var show = wide || selected;
        var appearing = show && column.Visibility != Visibility.Visible;
        column.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        // Switching tabs in the narrow layout: the incoming column eases in from
        // the side of its tab.
        if (appearing && !wide && IsLoaded)
        {
            var from = wideColumn > _lastNarrowColumn ? 18 : -18;
            AnimateIn(column, fromX: from, fromY: 0);
        }

        if (show && !wide) _lastNarrowColumn = wideColumn;
    }

    private int _lastNarrowColumn;

    /// <summary>Fades an element in while sliding it from an offset, if Windows animations are on.</summary>
    private static void AnimateIn(FrameworkElement element, double fromX, double fromY, double durationMs = 220)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            element.Opacity = 1;
            return;
        }

        var shift = element.RenderTransform as System.Windows.Media.TranslateTransform;
        if (shift is null || shift.IsFrozen)
        {
            shift = new System.Windows.Media.TranslateTransform();
            element.RenderTransform = shift;
        }

        var duration = TimeSpan.FromMilliseconds(durationMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        shift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, duration) { EasingFunction = ease });
        shift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, duration) { EasingFunction = ease });
    }

    // ── Locked-column hint ──
    // A column locked by another running mode can't be edited; a click on it
    // pops a short hint naming what's running, with a button that stops it.

    private readonly System.Windows.Threading.DispatcherTimer _lockHintTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private FrameworkElement? _openLockHint;

    private void LockedColumn_OnMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.Border { Child: FrameworkElement hint })
        {
            return;
        }

        if (_openLockHint is { } open && open != hint)
        {
            HideLockHint(animate: false);
        }

        _openLockHint = hint;
        var wasOpen = hint.Visibility == Visibility.Visible;
        hint.Visibility = Visibility.Visible;
        if (!wasOpen)
        {
            AnimateIn(hint, fromX: 0, fromY: 10, durationMs: 200);
        }

        _lockHintTimer.Stop();
        _lockHintTimer.Start();
        e.Handled = true;
    }

    private void HideLockHint(bool animate = true)
    {
        _lockHintTimer.Stop();
        if (_openLockHint is not { } hint)
        {
            return;
        }

        _openLockHint = null;
        if (!animate || !SystemParameters.ClientAreaAnimation || hint.Visibility != Visibility.Visible)
        {
            hint.BeginAnimation(OpacityProperty, null);
            hint.Visibility = Visibility.Collapsed;
            return;
        }

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) =>
        {
            if (_openLockHint != hint)
            {
                hint.Visibility = Visibility.Collapsed;
            }
        };
        hint.BeginAnimation(OpacityProperty, fade);
    }

    private void UpdateStatusVisualState()
    {
        if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized)
        {
            return;
        }

        var state = _viewModel.VisualStateKey;
        if (_lastVisualState == state) return;
        _lastVisualState = state;
        var colorKey = state switch { "ACTIVE" or "FORCED" => "SuccessColor", _ => "TextMutedColor" };
        var fillKey = state switch { "ACTIVE" => "SuccessSoftColor", "FORCED" => "SubtleFillColor", _ => "CardColor" };
        var color = (System.Windows.Media.Color)FindResource(colorKey);
        AnimateStatusColor(StatusCardBrush, (System.Windows.Media.Color)FindResource(fillKey));
        AnimateStatusColor(StatusStateBrush, color);
        AnimateStatusColor(StatusDotBrush, color);
        AnimateStatusColor(StatusRingBrush, color);
        if (state is "ACTIVE" or "FORCED") StartPulse();
        else StopPulse();
    }

    private static void AnimateStatusColor(System.Windows.Media.SolidColorBrush brush, System.Windows.Media.Color color)
    {
        var from = brush.Color;
        brush.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty, null);
        brush.Color = color;
        if (SystemParameters.ClientAreaAnimation)
            brush.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty,
                new ColorAnimation(from, color, TimeSpan.FromMilliseconds(200)) { FillBehavior = FillBehavior.Stop });
    }

    private void OnAppearanceChanged(object? sender, EventArgs e)
    {
        _lastVisualState = null;
        _countdownIconKey = null;
        UpdateStatusVisualState();
        UpdateTrayState();
    }

    private void UpdateTrayState()
    {
        if (_isDisposed || _trayIcon is null) return;
        _trayCountdownTimer.Stop();
        if (_viewModel.TrayCountdownRemaining is { } remaining)
        {
            var display = TrayCountdownDisplay.Create(remaining, _viewModel.IsPowerPaused);
            if (_countdownIconKey != display.Key)
            {
                var previous = _countdownIcon;
                var accent = Drawing.ColorTranslator.FromHtml(AppearancePalette.Create(true, AppThemeService.Accent)["Primary"]);
                _countdownIcon = TrayIconRenderer.CreateCountdown(display, accent);
                _trayIcon.Icon = _countdownIcon;
                _countdownIconKey = display.Key;
                previous?.Dispose();
            }
            var state = display.IsPaused ? $"{_viewModel.TrayCountdownAction} paused" : _viewModel.TrayCountdownAction;
            var countdownText = $"Smart Awake | {state} | {TrayCountdownDisplay.FormatExact(remaining)} left";
            if (_trayIcon.Text != countdownText) _trayIcon.Text = countdownText;
            if (display.NextUpdate is { } interval)
            {
                _trayCountdownTimer.Interval = interval;
                _trayCountdownTimer.Start();
            }
            return;
        }

        var icon = _viewModel.VisualStateKey switch
        {
            "ACTIVE" => _activeIcon,
            "FORCED" => _forcedIcon,
            "OFF" => _offIcon,
            _ => _idleIcon
        };

        if (!ReferenceEquals(_trayIcon.Icon, icon)) _trayIcon.Icon = icon;
        _countdownIcon?.Dispose();
        _countdownIcon = null;
        _countdownIconKey = null;
        var text = _viewModel.IsSessionActive && _viewModel.IsDownloadConditionSelected
            ? BuildTrayText(_viewModel.StatusIndicatorText, _viewModel.FormattedSpeed)
            : $"Smart Awake | {_viewModel.StatusIndicatorText}";
        if (_trayIcon.Text != text) _trayIcon.Text = text;
    }

    private void UpdatePresentationActivity()
    {
        if (_isDisposed) return;
        var active = IsVisible && WindowState != WindowState.Minimized;
        var changed = _lastPresentationActive != active;
        _lastPresentationActive = active;
        _viewModel.SetPresentationActive(active);
        if (active)
        {
            UpdateStatusVisualState();
            return;
        }
        StopPulse();
        _lastVisualState = null;
        if (changed) ScheduleMemoryTrim();
    }

    /// <summary>
    /// Once the window leaves the screen, hand back what showing it cost: a
    /// compacting GC returns freed managed memory to Windows, and the working
    /// set is trimmed so idle UI pages stop occupying RAM (they fault back in
    /// when the window is reopened). Runs once per hide, after a short delay
    /// so the render thread has finished with the last frame.
    /// </summary>
    private void ScheduleMemoryTrim()
    {
        _memoryTrimTimer.Stop();
        _memoryTrimTimer.Start();
    }

    private void TrimMemory()
    {
        _memoryTrimTimer.Stop();
        if (_isDisposed || _lastPresentationActive != false) return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    private void BeginStoryboard(string resourceKey)
    {
        if (Resources[resourceKey] is Storyboard storyboard)
        {
            storyboard.Begin(this, true);
        }
    }

    private void StopStoryboard(string resourceKey)
    {
        if (Resources[resourceKey] is Storyboard storyboard)
        {
            storyboard.Stop(this);
        }
    }

    private void StartPulse()
    {
        if (SystemParameters.ClientAreaAnimation) BeginStoryboard("PulseStoryboard");
    }

    private void StopPulse()
    {
        StopStoryboard("PulseStoryboard");
        // Leave the dot fully lit when idle/off rather than mid-breath.
        StatusCoreDot.Opacity = 1;
    }

    private static string BuildTrayText(string state, string speedText)
    {
        var text = $"Smart Awake | {state} | {speedText}";
        return text.Length <= 63 ? text : text[..63];
    }

    private void StopEverythingFromTray()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(StopEverythingFromTray);
            return;
        }

        _viewModel.StopAllActivity();
    }

    private void ShowFromTray()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(ShowFromTray);
            return;
        }

        var wasHidden = !IsVisible || WindowState == WindowState.Minimized;

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        if (!IsVisible)
        {
            Show();
        }

        // Re-center on the monitor the tray was clicked on, so the window
        // never reopens off in a corner or on another screen. This runs after
        // Show() so DPI is read from the realized window — while the window is
        // hidden PresentationSource is null and the math falls back to 1.0 DPI,
        // which is what pinned the window near the tray on scaled displays.
        if (wasHidden && WindowState == WindowState.Normal)
        {
            CenterOnScreen(Forms.Screen.FromPoint(Forms.Cursor.Position));
        }

        Activate();

        // Nudge the window above other topmost-ish windows once.
        Topmost = true;
        Topmost = false;
    }

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e)
    {
        _viewModel.IsSettingsOpen = !_viewModel.IsSettingsOpen;
    }

    private void SettingsCloseButton_OnClick(object sender, RoutedEventArgs e)
    {
        _viewModel.IsSettingsOpen = false;
    }

    private void AboutWebsite_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://holostack.in",
                UseShellExecute = true
            });
        }
        catch (System.Exception ex)
        {
            System.Console.WriteLine($"Failed to open About link: {ex.Message}");
        }
    }

    private void SettingsScrim_OnMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _viewModel.IsSettingsOpen = false;
    }

    private void ChangeHotkeyButton_OnClick(object sender, RoutedEventArgs e)
    {
        // Toggle capture: a second click cancels an in-progress capture.
        _viewModel.IsCapturingHotkey = !_viewModel.IsCapturingHotkey;
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (_viewModel.IsCapturingHotkey)
        {
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;

            if (key == System.Windows.Input.Key.Escape)
            {
                _viewModel.IsCapturingHotkey = false;
                e.Handled = true;
                return;
            }

            if (HotkeyUtil.TryFromKeyPress(System.Windows.Input.Keyboard.Modifiers, key, out var modifiers, out var vk))
            {
                _viewModel.IsCapturingHotkey = false;
                _viewModel.SetStopMouseHotkey(modifiers, vk);
                e.Handled = true;
                return;
            }

            // Modifier-only press: keep waiting for a real key, but swallow it
            // so it doesn't leak into the UI underneath.
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private async Task ExitApplicationAsync()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        _screensaver.Stop();

        try
        {
            await _viewModel.ShutdownAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MainWindow] Exit warning: {ex.Message}");
        }

        Close();
        WpfApplication.Current.Shutdown();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExiting)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        DisposeResources();
        base.OnClosed(e);
    }

    private void DisposeResources()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        AppThemeService.Changed -= OnAppearanceChanged;
        _trayCountdownTimer.Stop();
        _memoryTrimTimer.Stop();

        UnregisterHotKey(new WindowInteropHelper(this).Handle, HOTKEY_STOP_MOUSE_SIM);

        _screensaver.Dispose();
        _screenBlackout.Dispose();
        _viewModel.ScreenBlackoutRequested -= OnScreenBlackoutRequested;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.WarningRequested = null;
        _viewModel.TaskFilterApplied -= OnTaskFilterApplied;
        _viewModel.ConfirmPowerActionRequested = null;
        _viewModel.Dispose();

        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _countdownIcon?.Dispose();
        _trayMenu.Dispose();

        _activeIcon.Dispose();
        _forcedIcon.Dispose();
        _idleIcon.Dispose();
        _offIcon.Dispose();
    }

    private static Drawing.Icon CreateBrandIcon(Drawing.Color color)
    {
        using var stream = WpfApplication.GetResourceStream(
            new Uri("pack://application:,,,/Assets/Brand/smart-awake-tray-v4-32.png"))!.Stream;
        return TrayIconRenderer.CreateBrand(stream, color);
    }
}
