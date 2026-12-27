using Microsoft.Win32;
using SmartAwake;

internal static class StartupManagerTests
{
    // StartupApproved data as written by Task Manager: 0x02 enabled, 0x03 disabled.
    private static readonly byte[] Enabled = [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] Disabled = [0x03, 0, 0, 0, 0x10, 0x20, 0x30, 0x40, 0, 0, 0, 0];

    public static void Run()
    {
        // Scratch registry keys and folder only; the real Run key and Startup folder are never touched.
        var root = $@"Software\SmartAwakeTests\{Guid.NewGuid():N}";
        var run = root + @"\Run";
        var approvedRun = root + @"\ApprovedRun";
        var approvedFolder = root + @"\ApprovedFolder";
        var folder = Path.Combine(Path.GetTempPath(), "SmartAwakeStartupTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var shortcut = Path.Combine(folder, "Smart Awake.lnk");
        var manager = new StartupManager(run, approvedRun, approvedFolder, folder);

        try
        {
            Check(!manager.IsEnabled(), "Nothing registered reads as off");

            // What the installer's "Start with Windows" task writes.
            SetValue(run, "SmartAwake", @"""C:\Apps\SmartAwake\SmartAwake.exe""");
            Check(manager.IsEnabled(), "An installer-written Run value reads as on");

            SetValue(approvedRun, "SmartAwake", Disabled);
            Check(!manager.IsEnabled(), "Disabled in Task Manager reads as off");
            SetValue(approvedRun, "SmartAwake", Enabled);
            Check(manager.IsEnabled(), "Re-enabled in Task Manager reads as on");

            SetValue(approvedRun, "SmartAwake", Disabled);
            manager.SetEnabled(true);
            Check(manager.IsEnabled() && GetValue(approvedRun, "SmartAwake") is null,
                "Turning it on in the app overrides a Task Manager disable");
            Check(GetValue(run, "SmartAwake") is string command && command.StartsWith('"') && command.EndsWith('"'),
                "The Run value is a quoted executable path");

            manager.SetEnabled(false);
            Check(!manager.IsEnabled() && GetValue(run, "SmartAwake") is null, "Turning it off removes the Run value");

            // Installers before 3.0.2 created a Startup-folder shortcut instead.
            File.WriteAllText(shortcut, "");
            Check(manager.HasLegacyShortcut && manager.IsEnabled(), "An old installer's startup shortcut reads as on");
            manager.SetEnabled(manager.IsEnabled());
            Check(manager.IsEnabled() && !File.Exists(shortcut) && GetValue(run, "SmartAwake") is string,
                "Migrating the shortcut keeps it on, as a Run value, without a duplicate launch");

            manager.SetEnabled(false);
            File.WriteAllText(shortcut, "");
            SetValue(approvedFolder, "Smart Awake.lnk", Disabled);
            Check(!manager.IsEnabled(), "A shortcut disabled in Task Manager reads as off");
            manager.SetEnabled(manager.IsEnabled());
            Check(!manager.IsEnabled() && !File.Exists(shortcut) && GetValue(run, "SmartAwake") is null,
                "Migrating a disabled shortcut keeps it off");

            File.WriteAllText(shortcut, "");
            SetValue(run, "SmartAwake", @"""C:\Apps\SmartAwake\SmartAwake.exe""");
            manager.SetEnabled(false);
            Check(!manager.IsEnabled() && !File.Exists(shortcut), "Turning it off removes both the Run value and an old shortcut");

            Console.WriteLine("All startup checks passed.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
            using (var parent = Registry.CurrentUser.OpenSubKey(@"Software\SmartAwakeTests"))
            {
                if (parent is { SubKeyCount: 0, ValueCount: 0 })
                {
                    parent.Close();
                    Registry.CurrentUser.DeleteSubKey(@"Software\SmartAwakeTests", throwOnMissingSubKey: false);
                }
            }
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    private static void SetValue(string keyPath, string name, object value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
        key.SetValue(name, value, value is byte[] ? RegistryValueKind.Binary : RegistryValueKind.String);
    }

    private static object? GetValue(string keyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValue(name);
    }

    private static void Check(bool success, string message)
    {
        Console.WriteLine($"{(success ? "PASS" : "FAIL")}: {message}");
        if (!success) Environment.Exit(1);
    }
}
