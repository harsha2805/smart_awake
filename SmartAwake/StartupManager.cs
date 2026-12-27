using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SmartAwake;

/// <summary>
/// "Start with Windows" is the <c>SmartAwake</c> value under the current user's Run key —
/// the same value the installer's task writes, so both always agree. Windows is the
/// source of truth: Task Manager's Startup apps page can disable the entry
/// (StartupApproved), and installers before 3.0.2 used a Startup-folder shortcut instead,
/// which is still recognised and replaced by the Run value when the setting is saved.
/// </summary>
public sealed class StartupManager
{
    private const string StartupEntryName = "SmartAwake";
    private const string LegacyShortcutName = "Smart Awake.lnk";

    private readonly string _runKeyPath;
    private readonly string _approvedRunKeyPath;
    private readonly string _approvedFolderKeyPath;
    private readonly string _startupFolder;

    public StartupManager()
        : this(@"Software\Microsoft\Windows\CurrentVersion\Run",
               @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
               @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
               Environment.GetFolderPath(Environment.SpecialFolder.Startup))
    {
    }

    /// <summary>Uses the given HKCU key paths and Startup folder (tests use scratch locations).</summary>
    public StartupManager(string runKeyPath, string approvedRunKeyPath, string approvedFolderKeyPath, string startupFolder)
    {
        _runKeyPath = runKeyPath;
        _approvedRunKeyPath = approvedRunKeyPath;
        _approvedFolderKeyPath = approvedFolderKeyPath;
        _startupFolder = startupFolder;
    }

    private string LegacyShortcutPath => Path.Combine(_startupFolder, LegacyShortcutName);

    /// <summary>True when a Startup-folder shortcut from an older installer exists.</summary>
    public bool HasLegacyShortcut => File.Exists(LegacyShortcutPath);

    /// <summary>True when Windows will actually start the app at sign-in.</summary>
    public bool IsEnabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: false);
        if (run?.GetValue(StartupEntryName) is string { Length: > 0 } && !IsDisabledInTaskManager(_approvedRunKeyPath, StartupEntryName))
        {
            return true;
        }

        return HasLegacyShortcut && !IsDisabledInTaskManager(_approvedFolderKeyPath, LegacyShortcutName);
    }

    public void SetEnabled(bool enabled)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true)
            ?? throw new InvalidOperationException("Unable to open startup registry key."))
        {
            if (enabled)
            {
                key.SetValue(StartupEntryName, BuildStartupCommand(), RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(StartupEntryName, throwOnMissingValue: false);
            }
        }

        // Turning it on (or off) here is an explicit choice, so it overrides a "Disabled"
        // set in Task Manager, and the old shortcut must not keep launching a second copy.
        DeleteApproval(_approvedRunKeyPath, StartupEntryName);
        DeleteApproval(_approvedFolderKeyPath, LegacyShortcutName);
        if (HasLegacyShortcut)
        {
            File.Delete(LegacyShortcutPath);
        }

        Console.WriteLine(enabled ? "[Startup] Enabled startup with Windows." : "[Startup] Disabled startup with Windows.");
    }

    /// <summary>
    /// StartupApproved values are 12 bytes; Windows marks an entry disabled with an odd
    /// first byte (0x03) and enabled with an even one (0x02).
    /// </summary>
    private static bool IsDisabledInTaskManager(string approvedKeyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(approvedKeyPath, writable: false);
        return key?.GetValue(name) is byte[] { Length: > 0 } data && (data[0] & 1) == 1;
    }

    private static void DeleteApproval(string approvedKeyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(approvedKeyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    private static string BuildStartupCommand()
    {
        var processPath = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("Unable to resolve process path.");

        if (processPath.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var dllPath = Path.Combine(AppContext.BaseDirectory, "SmartAwake.dll");
            return File.Exists(dllPath)
                ? $"\"{processPath}\" \"{dllPath}\""
                : $"\"{processPath}\"";
        }

        return $"\"{processPath}\"";
    }
}
