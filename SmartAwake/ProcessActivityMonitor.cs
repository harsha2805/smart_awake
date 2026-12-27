using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SmartAwake;

/// <summary>Raw BGRA pixels of an app icon, read off the UI thread and turned into an image on it.</summary>
public sealed record TaskIconPixels(int Width, int Height, byte[] Pixels);

/// <summary>
/// One row of the "specific task" picker, laid out like Task Manager's Processes tab:
/// a group per executable ("Visual Studio Code (27)") under "Apps" or "Background
/// processes", whose individual processes are child rows shown when it's expanded.
/// Watching a group covers all of its processes (including ones it starts later);
/// watching a child covers that one process.
/// </summary>
public sealed class RunningTaskInfo : INotifyPropertyChanged
{
    public const string AppsCategory = "Apps";
    public const string BackgroundCategory = "Background processes";
    public const string WindowsCategory = "Windows processes";

    private readonly List<RunningTaskInfo> _children = [];
    private bool _isExpanded;
    private ImageSource? _icon;

    internal RunningTaskInfo(
        string name,
        string processName,
        string? imagePath,
        IReadOnlyList<int> processIds,
        string windowTitle,
        bool isApp,
        TaskIconPixels? iconPixels,
        RunningTaskInfo? parent = null)
    {
        Name = name;
        ProcessName = processName;
        ImagePath = imagePath;
        ProcessIds = processIds;
        WindowTitle = windowTitle;
        IsApp = isApp;
        IconPixels = iconPixels;
        Parent = parent;
        Key = parent is null
            ? "exe:" + (imagePath ?? processName).ToLowerInvariant()
            : $"pid:{processIds[0]}:{parent.Key}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Stable identity across refreshes, used to keep the user's pick.</summary>
    public string Key { get; }

    /// <summary>Task Manager's name: the executable's file description, e.g. "Visual Studio Code".</summary>
    public string Name { get; }

    /// <summary>Executable name without ".exe", e.g. "Code".</summary>
    public string ProcessName { get; }

    public string? ImagePath { get; }

    public IReadOnlyList<int> ProcessIds { get; }

    public string WindowTitle { get; }

    public bool IsApp { get; }

    public TaskIconPixels? IconPixels { get; }

    /// <summary>Set by the view model on the UI thread from <see cref="IconPixels"/>.</summary>
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
        }
    }

    /// <summary>The group a single-process row belongs to; null for a group row.</summary>
    public RunningTaskInfo? Parent { get; }

    public IReadOnlyList<RunningTaskInfo> Children => _children;

    public bool IsGroup => Parent is null;

    public bool IsChild => Parent is not null;

    public bool HasChildren => _children.Count > 0;

    public int ProcessCount => ProcessIds.Count;

    public string Category => (Parent ?? this).SectionOrder switch
    {
        0 => AppsCategory,
        1 => BackgroundCategory,
        _ => WindowsCategory
    };

    /// <summary>
    /// Apps, then background processes, then Windows processes: protected system
    /// processes (csrss, dwm, …) whose executable can't even be located.
    /// </summary>
    internal int SectionOrder => IsApp ? 0 : ImagePath is null ? 2 : 1;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    /// <summary>Main text of the list row.</summary>
    public string RowTitle => IsGroup
        ? Name
        : !string.IsNullOrWhiteSpace(WindowTitle) ? WindowTitle : $"{ProcessName}.exe";

    /// <summary>"(27)" beside a group with several processes, like Task Manager.</summary>
    public string RowCount => IsGroup && ProcessCount > 1 ? $"({ProcessCount})" : string.Empty;

    /// <summary>Muted text at the end of the row: the window title, or the PID.</summary>
    public string RowDetail
    {
        get
        {
            if (IsChild || ProcessCount == 1)
            {
                return $"PID {ProcessIds[0]}";
            }

            return IsApp && !string.IsNullOrWhiteSpace(WindowTitle) && WindowTitle != Name ? WindowTitle : string.Empty;
        }
    }

    /// <summary>What the closed picker shows once this row is chosen.</summary>
    public string DisplayName => IsGroup
        ? ProcessCount > 1 ? $"{Name}  ({ProcessCount} processes)" : $"{Name}  (PID {ProcessIds[0]})"
        : $"{Name}  —  {RowTitle} (PID {ProcessIds[0]})";

    /// <summary>Short name used in status lines while it's being watched.</summary>
    public string WatchName => IsGroup ? Name : $"{Name} (PID {ProcessIds[0]})";

    /// <summary>Full name, executable, PIDs and window title, for tooltips.</summary>
    public string Details
    {
        get
        {
            var text = new StringBuilder(Name);
            text.Append('\n').Append(ImagePath ?? ProcessName + ".exe");
            if (ProcessCount == 1)
            {
                text.Append("\nPID ").Append(ProcessIds[0]);
            }
            else
            {
                text.Append('\n').Append(ProcessCount).Append(" processes: PIDs ")
                    .Append(string.Join(", ", ProcessIds.Take(12)));
                if (ProcessCount > 12) text.Append(", …");
            }

            if (!string.IsNullOrWhiteSpace(WindowTitle))
            {
                text.Append('\n').Append(WindowTitle);
            }

            text.Append(IsGroup
                ? "\nWatching it covers all of its processes, including ones it starts later."
                : "\nWatching it covers only this one process.");
            return text.ToString();
        }
    }

    internal void AddChild(RunningTaskInfo child) => _children.Add(child);

    /// <summary>True when every search word appears in a name, window title or PID of this row (or a group's processes).</summary>
    public bool Matches(IReadOnlyList<string> terms)
    {
        if (terms.Count == 0)
        {
            return true;
        }

        // Built once per row, so a keystroke costs one substring check per row and word.
        _searchText ??= BuildSearchText();
        foreach (var term in terms)
        {
            if (!_searchText.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private string? _searchText;
    private string? _pidText;

    private string BuildSearchText()
    {
        // Fields are joined with a separator that search words (split on spaces) can't contain.
        var text = new StringBuilder();
        foreach (var row in IsGroup ? _children.Prepend(this) : [this])
        {
            text.Append(row.Name).Append('\n').Append(row.ProcessName).Append('\n').Append(row.WindowTitle).Append('\n');
        }

        foreach (var pid in ProcessIds)
        {
            text.Append(pid).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>True when a search term is (part of) this single process's PID.</summary>
    public bool MatchesPid(IReadOnlyList<string> terms)
    {
        if (!IsChild || terms.Count == 0)
        {
            return false;
        }

        _pidText ??= ProcessIds[0].ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var term in terms)
        {
            if (term.All(char.IsAsciiDigit) && _pidText.Contains(term, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Builds a frozen image from the icon pixels. UI thread.</summary>
    public static ImageSource? CreateIcon(TaskIconPixels? pixels)
    {
        if (pixels is null) return null;
        var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.Pixels, pixels.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }
}

public enum TaskCompletionReason
{
    Exited,
    IdleTimeout
}

public sealed record TaskMonitorProgress(double CpuPercent, TimeSpan IdleFor, bool CpuAvailable, int ProcessCount, int WatchId);

public sealed record TaskMonitorCompletion(TaskCompletionReason Reason, string ProcessName, int WatchId);

/// <summary>
/// Watches a task and reports when it is "finished": either it exited, or its CPU
/// usage stayed below a threshold for a continuous idle window. A group (all
/// processes of one executable) is finished when its last process exits, and its
/// CPU is the sum of its processes', as in Task Manager. CPU usage is sampled
/// from TotalProcessorTime deltas, so no PerformanceCounter overhead (same
/// reasoning as NetworkActivityDetector).
///
/// If CPU time cannot be read (elevated process), the monitor degrades to
/// exit-only detection and reports CPU as unavailable.
/// </summary>
public sealed class ProcessActivityMonitor : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    // Executable details barely change while the app runs; reading version
    // resources and shell icons for ~100 files on every refresh would be wasteful.
    private static readonly Dictionary<string, (string? Description, TaskIconPixels? Icon)> ImageInfoCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private Task? _task;
    private int _watchId;
    private bool _disposed;

    /// <summary>Raised (on a background thread) after every CPU sample.</summary>
    public event EventHandler<TaskMonitorProgress>? ProgressChanged;

    /// <summary>Raised (on a background thread) once, when the task is done.</summary>
    public event EventHandler<TaskMonitorCompletion>? Completed;

    /// <summary>
    /// Identifies the current watch, and changes on every Start and Stop. Events carry
    /// the id of the watch that raised them, so a handler that runs later (queued to the
    /// UI thread) can drop one from a watch that has since been stopped or replaced.
    /// </summary>
    public int CurrentWatchId
    {
        get
        {
            lock (_sync)
            {
                return _watchId;
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _cts is not null && !_cts.IsCancellationRequested;
            }
        }
    }

    /// <summary>
    /// Lists the current user session's processes the way Task Manager does: one
    /// group per executable, apps (anything with a real window) first, then
    /// background processes, each alphabetical. Groups of several processes
    /// carry a child row per process. Call off the UI thread.
    /// </summary>
    public static IReadOnlyList<RunningTaskInfo> GetRunningTasks()
    {
        using var currentProcess = Process.GetCurrentProcess();
        var currentSessionId = currentProcess.SessionId;
        var currentPid = Environment.ProcessId;
        var snapshots = new List<ProcessSnapshot>();
        var appWindows = GetAppWindowTitles();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == currentPid || process.Id == 0 || process.Id == 4)
                {
                    continue;
                }

                // Session filter keeps services and other users' processes out.
                if (process.SessionId != currentSessionId)
                {
                    continue;
                }

                var isApp = appWindows.TryGetValue(process.Id, out var title);

                snapshots.Add(new ProcessSnapshot(
                    process.Id,
                    process.ProcessName,
                    GetImagePath(process.Id),
                    title ?? string.Empty,
                    isApp));
            }
            catch (Exception)
            {
                // Process exited mid-enumeration or access denied — skip it.
            }
            finally
            {
                process.Dispose();
            }
        }

        var groups = new List<RunningTaskInfo>();

        foreach (var members in snapshots.GroupBy(s => s.ImagePath ?? s.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            // Windowed processes first, so the group shows the main window's title.
            var ordered = members.OrderByDescending(s => s.IsApp).ThenBy(s => s.ProcessId).ToList();
            var first = ordered[0];
            var (description, icon) = GetImageInfo(first.ImagePath);
            var name = string.IsNullOrWhiteSpace(description) ? first.ProcessName : description!;
            var title = ordered.Select(s => s.WindowTitle).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? string.Empty;

            var group = new RunningTaskInfo(
                name, first.ProcessName, first.ImagePath, ordered.Select(s => s.ProcessId).ToList(), title,
                isApp: ordered.Any(s => s.IsApp), icon);

            if (ordered.Count > 1)
            {
                foreach (var member in ordered)
                {
                    group.AddChild(new RunningTaskInfo(
                        name, member.ProcessName, member.ImagePath, [member.ProcessId], member.WindowTitle,
                        member.IsApp, icon, group));
                }
            }

            groups.Add(group);
        }

        groups.Sort((a, b) =>
        {
            var byCategory = a.SectionOrder.CompareTo(b.SectionOrder);
            return byCategory != 0 ? byCategory : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });

        var result = new List<RunningTaskInfo>(snapshots.Count + groups.Count);
        foreach (var group in groups)
        {
            result.Add(group);
            result.AddRange(group.Children);
        }

        return result;
    }

    public void Start(RunningTaskInfo task, double cpuIdleThresholdPercent, TimeSpan idleDuration)
    {
        ArgumentNullException.ThrowIfNull(task);

        lock (_sync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(ProcessActivityMonitor));
            }

            if (_cts is not null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var watchId = ++_watchId;

            _task = Task.Run(() => RunMonitorLoopAsync(task, cpuIdleThresholdPercent, idleDuration, watchId, token), token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? task;

        lock (_sync)
        {
            cts = _cts;
            task = _task;
            _cts = null;
            _task = null;
            _watchId++;
        }

        if (cts is not null)
        {
            cts.Cancel();

            try
            {
                task?.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore
            }

            cts.Dispose();
        }
    }

    private async Task RunMonitorLoopAsync(
        RunningTaskInfo taskInfo,
        double cpuIdleThresholdPercent,
        TimeSpan idleDuration,
        int watchId,
        CancellationToken token)
    {
        Console.WriteLine(
            $"[ProcessMonitor] Watching '{taskInfo.WatchName}' ({taskInfo.ProcessCount} process(es)): " +
            $"done when it exits or stays under {cpuIdleThresholdPercent:0.#}% CPU for {idleDuration.TotalMinutes:0.#} min");

        // Open handles keep a watched PID from being reused by an unrelated process.
        var tracked = new Dictionary<int, TrackedProcess>();

        try
        {
            AddProcesses(taskInfo, tracked);

            if (tracked.Count == 0)
            {
                // Already gone before we started watching.
                RaiseCompleted(TaskCompletionReason.Exited, taskInfo.WatchName, watchId);
                return;
            }

            var lastSample = Stopwatch.GetTimestamp();
            var idleFor = TimeSpan.Zero;

            while (!token.IsCancellationRequested)
            {
                await Task.Delay(PollInterval, token);

                var now = Stopwatch.GetTimestamp();
                var elapsed = Stopwatch.GetElapsedTime(lastSample, now);
                lastSample = now;

                var cpuMs = 0.0;
                var cpuReadable = 0;

                foreach (var (pid, entry) in tracked.ToList())
                {
                    if (!IsAlive(entry.Process))
                    {
                        entry.Process.Dispose();
                        tracked.Remove(pid);
                        continue;
                    }

                    if (entry.LastCpu is not { } lastCpu)
                    {
                        continue;
                    }

                    try
                    {
                        var cpuTime = entry.Process.TotalProcessorTime;
                        cpuMs += (cpuTime - lastCpu).TotalMilliseconds;
                        entry.LastCpu = cpuTime;
                        cpuReadable++;
                    }
                    catch (InvalidOperationException)
                    {
                        // Exited between the liveness check and the CPU read.
                        entry.Process.Dispose();
                        tracked.Remove(pid);
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        // Access can change after monitoring starts. Keep watching
                        // for exit rather than silently abandoning an armed task.
                        entry.LastCpu = null;
                    }
                }

                // A group also picks up processes it started since the last sample;
                // their CPU counts from the next one.
                if (taskInfo.IsGroup)
                {
                    AddProcesses(taskInfo, tracked);
                }

                if (tracked.Count == 0)
                {
                    RaiseCompleted(TaskCompletionReason.Exited, taskInfo.WatchName, watchId);
                    return;
                }

                if (cpuReadable == 0 && tracked.Values.All(entry => entry.LastCpu is null))
                {
                    ProgressChanged?.Invoke(this, new TaskMonitorProgress(double.NaN, TimeSpan.Zero, CpuAvailable: false, tracked.Count, watchId));
                    continue;
                }

                var cpuPercent = elapsed.TotalMilliseconds <= 0
                    ? 0
                    : cpuMs / (elapsed.TotalMilliseconds * Environment.ProcessorCount) * 100;

                idleFor = cpuPercent < cpuIdleThresholdPercent
                    ? idleFor + elapsed
                    : TimeSpan.Zero;

                ProgressChanged?.Invoke(this, new TaskMonitorProgress(cpuPercent, idleFor, CpuAvailable: true, tracked.Count, watchId));

                if (idleFor >= idleDuration)
                {
                    RaiseCompleted(TaskCompletionReason.IdleTimeout, taskInfo.WatchName, watchId);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user.
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ProcessMonitor] Loop error: {ex.Message}");
        }
        finally
        {
            foreach (var entry in tracked.Values)
            {
                entry.Process.Dispose();
            }

            Console.WriteLine("[ProcessMonitor] Stopped.");
        }
    }

    /// <summary>
    /// Adds the task's live processes that aren't tracked yet: for a group, every
    /// process of its executable in this session; for a single process, just its PID.
    /// </summary>
    private static void AddProcesses(RunningTaskInfo taskInfo, Dictionary<int, TrackedProcess> tracked)
    {
        using var current = Process.GetCurrentProcess();
        var sessionId = current.SessionId;
        var candidates = taskInfo.IsGroup
            ? Process.GetProcessesByName(taskInfo.ProcessName)
            : TryGetProcess(taskInfo.ProcessIds[0]) is { } single ? [single] : [];

        foreach (var process in candidates)
        {
            var keep = false;

            try
            {
                keep = !tracked.ContainsKey(process.Id) &&
                       process.SessionId == sessionId &&
                       process.ProcessName.Equals(taskInfo.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                       (taskInfo.ImagePath is null ||
                        string.Equals(GetImagePath(process.Id), taskInfo.ImagePath, StringComparison.OrdinalIgnoreCase)) &&
                       IsAlive(process);

                if (keep)
                {
                    TimeSpan? cpu = null;
                    try
                    {
                        cpu = process.TotalProcessorTime;
                    }
                    catch (System.ComponentModel.Win32Exception ex)
                    {
                        Console.WriteLine($"[ProcessMonitor] CPU time unavailable for PID {process.Id} ({ex.Message}); watching it for exit only.");
                    }

                    tracked[process.Id] = new TrackedProcess(process) { LastCpu = cpu };
                }
            }
            catch (Exception)
            {
                keep = false;
            }
            finally
            {
                if (!keep) process.Dispose();
            }
        }
    }

    private static Process? TryGetProcess(int pid)
    {
        try
        {
            return Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool IsAlive(Process process)
    {
        try
        {
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // No handle access (elevated or protected): fall back to "is the PID still listed".
            using var again = TryGetProcess(process.Id);
            return again is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void RaiseCompleted(TaskCompletionReason reason, string processName, int watchId)
    {
        Console.WriteLine($"[ProcessMonitor] Task '{processName}' finished: {reason}");
        Completed?.Invoke(this, new TaskMonitorCompletion(reason, processName, watchId));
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
        }

        Stop();
    }

    // ── Process details ──

    private sealed record ProcessSnapshot(int ProcessId, string ProcessName, string? ImagePath, string WindowTitle, bool IsApp);

    private sealed class TrackedProcess(Process process)
    {
        public Process Process { get; } = process;

        /// <summary>CPU time at the last sample; null while it can't be read.</summary>
        public TimeSpan? LastCpu { get; set; }
    }

    /// <summary>Full executable path. Works for most elevated processes too, unlike Process.MainModule.</summary>
    private static string? GetImagePath(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static (string? Description, TaskIconPixels? Icon) GetImageInfo(string? imagePath)
    {
        if (imagePath is null)
        {
            return (null, null);
        }

        lock (ImageInfoCache)
        {
            if (ImageInfoCache.TryGetValue(imagePath, out var cached))
            {
                return cached;
            }
        }

        string? description = null;
        try
        {
            var version = FileVersionInfo.GetVersionInfo(imagePath);
            description = !string.IsNullOrWhiteSpace(version.FileDescription) ? version.FileDescription.Trim()
                : !string.IsNullOrWhiteSpace(version.ProductName) ? version.ProductName.Trim()
                : null;
        }
        catch (Exception)
        {
            // Unreadable file: fall back to the process name.
        }

        var info = (description, ReadSmallIcon(imagePath));
        lock (ImageInfoCache)
        {
            ImageInfoCache[imagePath] = info;
        }

        return info;
    }

    private static TaskIconPixels? ReadSmallIcon(string imagePath)
    {
        var info = new ShFileInfo();
        if (SHGetFileInfo(imagePath, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon | ShgfiSmallIcon) == IntPtr.Zero ||
            info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            using var icon = System.Drawing.Icon.FromHandle(info.hIcon);
            using var bitmap = icon.ToBitmap();
            var rect = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new byte[bitmap.Width * bitmap.Height * 4];
                for (var y = 0; y < bitmap.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * bitmap.Width * 4, bitmap.Width * 4);
                }

                return new TaskIconPixels(bitmap.Width, bitmap.Height, pixels);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    /// <summary>
    /// Title of the first app window per process, for the windows Task Manager
    /// counts as apps (the ones Alt+Tab shows): visible, top-level, unowned, not a
    /// tool window and not hidden by DWM. A UWP app's window belongs to
    /// ApplicationFrameHost, so it's credited to the app process inside the frame.
    /// </summary>
    private static Dictionary<int, string> GetAppWindowTitles()
    {
        var titles = new Dictionary<int, string>();

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero ||
                (GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() & WsExToolWindow) != 0 ||
                (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0))
            {
                return true;
            }

            var length = GetWindowTextLength(hwnd);
            if (length == 0)
            {
                return true;
            }

            var className = new StringBuilder(64);
            GetClassName(hwnd, className, className.Capacity);
            if (className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd")
            {
                return true; // The desktop and taskbar don't make Explorer an app.
            }

            var owner = hwnd;
            if (className.ToString() == "ApplicationFrameWindow")
            {
                owner = FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (owner == IntPtr.Zero)
                {
                    return true;
                }
            }

            var title = new StringBuilder(length + 1);
            GetWindowText(hwnd, title, title.Capacity);
            GetWindowThreadProcessId(owner, out var pid);
            titles.TryAdd((int)pid, title.ToString());
            return true;
        }, IntPtr.Zero);

        return titles;
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ShgfiIcon = 0x100;
    private const uint ShgfiSmallIcon = 0x1;
    private const int DwmwaCloaked = 14;
    private const uint GwOwner = 4;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint fileAttributes, ref ShFileInfo info, uint size, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
