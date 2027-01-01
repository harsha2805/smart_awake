using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace SmartAwake;

/// <summary>An attached monitor. <see cref="Bounds"/> is in the app's own pixel space.</summary>
public sealed record AttachedMonitor(string DevicePath, string Name, System.Drawing.Rectangle Bounds);

/// <summary>The Windows calls behind the screensaver: idle time, what's in the way, power state and monitors.</summary>
public static class ScreensaverSystem
{
    private const int SystemExecutionStateLevel = 16;
    private const uint EsDisplayRequired = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputSize, out uint output, uint outputSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, in Guid subGroup, in Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr root, IntPtr scheme, in Guid subGroup, in Guid setting, out uint value);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static readonly Guid VideoSubGroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");

    public static uint Now => unchecked((uint)Environment.TickCount);

    /// <summary>Tick of the last real key press, click or mouse movement. Cursor jumps made by SetCursorPos don't count.</summary>
    public static uint LastInputTick
    {
        get
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            return GetLastInputInfo(ref info) ? info.Time : Now;
        }
    }

    public static bool IsPluggedIn =>
        Forms.SystemInformation.PowerStatus.PowerLineStatus != Forms.PowerLineStatus.Offline;

    /// <summary>A fullscreen app, game, presentation or the lock screen is showing.</summary>
    public static bool IsFullscreenAppActive() =>
        // 1 = locked / not present, 2 = busy (fullscreen), 3 = Direct3D fullscreen, 4 = presentation mode.
        SHQueryUserNotificationState(out var state) == 0 && state is >= 1 and <= 4;

    /// <summary>Some program is keeping the display on: a playing video, a call. Includes this app's own requests.</summary>
    public static bool IsDisplayHeldOn() =>
        CallNtPowerInformation(SystemExecutionStateLevel, IntPtr.Zero, 0, out var flags, sizeof(uint)) == 0 &&
        (flags & EsDisplayRequired) != 0;

    /// <summary>How long Windows waits before turning the display off; zero when it never does or can't be read.</summary>
    public static TimeSpan WindowsDisplayTimeout(bool pluggedIn)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var scheme) != 0) return TimeSpan.Zero;
        try
        {
            var status = pluggedIn
                ? PowerReadACValueIndex(IntPtr.Zero, scheme, VideoSubGroup, VideoIdle, out var seconds)
                : PowerReadDCValueIndex(IntPtr.Zero, scheme, VideoSubGroup, VideoIdle, out seconds);
            return status == 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
        }
        finally
        {
            _ = LocalFree(scheme);
        }
    }

    // ── Monitors ──

    private const uint QdcOnlyActivePaths = 2;
    private const int GetSourceName = 1;
    private const int GetTargetName = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public Luid SourceAdapter; public uint SourceId; public uint SourceMode; public uint SourceStatus;
        public Luid TargetAdapter; public uint TargetId; public uint TargetMode; public uint OutputTechnology;
        public uint Rotation; public uint Scaling; public uint RefreshNumerator; public uint RefreshDenominator;
        public uint ScanLineOrdering; public int TargetAvailable; public uint TargetStatus;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct ModeInfo { public uint Type; }

    [StructLayout(LayoutKind.Sequential)]
    private struct InfoHeader { public int Type; public int Size; public Luid Adapter; public uint Id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public InfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public InfoHeader Header;
        public uint Flags; public uint OutputTechnology; public ushort ManufacturerId; public ushort ProductId; public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PathInfo[] paths,
        ref uint modeCount, [Out] ModeInfo[] modes, IntPtr topology);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceName name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetName name);

    /// <summary>The monitors in use, left to right. Falls back to the GDI name where Windows gives no device path.</summary>
    public static IReadOnlyList<AttachedMonitor> GetMonitors()
    {
        var targets = ReadTargets();
        return Forms.Screen.AllScreens
            .OrderBy(screen => screen.Bounds.X).ThenBy(screen => screen.Bounds.Y)
            .Select((screen, index) =>
            {
                var gdi = screen.DeviceName.TrimEnd('\0');
                var found = targets.TryGetValue(gdi, out var target);
                var name = found && target.Name.Length > 0 ? target.Name : $"Display {index + 1}";
                return new AttachedMonitor(found ? target.Path : gdi, name, screen.Bounds);
            })
            .ToList();
    }

    private static Dictionary<string, (string Path, string Name)> ReadTargets()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var pathCount, out var modeCount) != 0) return result;
        var paths = new PathInfo[pathCount];
        var modes = new ModeInfo[modeCount];
        if (QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return result;

        foreach (var path in paths.Take((int)pathCount))
        {
            var source = new SourceName
            {
                Header = new InfoHeader { Type = GetSourceName, Size = Marshal.SizeOf<SourceName>(), Adapter = path.SourceAdapter, Id = path.SourceId }
            };
            var target = new TargetName
            {
                Header = new InfoHeader { Type = GetTargetName, Size = Marshal.SizeOf<TargetName>(), Adapter = path.TargetAdapter, Id = path.TargetId }
            };
            if (DisplayConfigGetDeviceInfo(ref source) != 0 || DisplayConfigGetDeviceInfo(ref target) != 0 ||
                string.IsNullOrEmpty(target.DevicePath)) continue;

            // Laptop panels usually report no name: DISPLAYCONFIG_OUTPUT_TECHNOLOGY internal, or embedded DisplayPort/UDI.
            var builtIn = path.OutputTechnology is 0x80000000 or 11 or 13 or 6;
            var name = !string.IsNullOrWhiteSpace(target.FriendlyName) ? target.FriendlyName : builtIn ? "Built-in display" : string.Empty;
            result.TryAdd(source.GdiName, (target.DevicePath, name));
        }

        return result;
    }
}

/// <summary>
/// The screensaver's own "keep the display and PC on" request. A power request belongs to
/// its handle, not to a thread, so it can't disturb the one <see cref="AwakeController"/> holds.
/// </summary>
public sealed class ScreensaverPowerRequest : IDisposable
{
    private const int DisplayRequired = 0;
    private const int SystemRequired = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Reason;
        // The native union is larger than its string member.
        public IntPtr Reserved1;
        public IntPtr Reserved2;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(IntPtr request, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(IntPtr request, int type);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private IntPtr _handle;
    private bool _disposed;

    public bool IsHeld { get; private set; }

    public void Set(bool hold)
    {
        if (_disposed || hold == IsHeld) return;

        if (_handle == IntPtr.Zero)
        {
            var context = new ReasonContext { Flags = 1, Reason = "Smart Awake screensaver" };
            var handle = PowerCreateRequest(ref context);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                Console.WriteLine($"[Screensaver] Couldn't create a power request (Win32={Marshal.GetLastWin32Error()}).");
                return;
            }
            _handle = handle;
        }

        if (hold)
        {
            IsHeld = PowerSetRequest(_handle, DisplayRequired);
            _ = PowerSetRequest(_handle, SystemRequired);
        }
        else
        {
            _ = PowerClearRequest(_handle, DisplayRequired);
            _ = PowerClearRequest(_handle, SystemRequired);
            IsHeld = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Set(false);
        _disposed = true;
        if (_handle != IntPtr.Zero) _ = CloseHandle(_handle);
    }
}
