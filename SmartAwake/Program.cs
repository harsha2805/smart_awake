using System.IO;
using System.Threading;
using System.Windows.Threading;
using WpfApplication = System.Windows.Application;
using WpfMessageBox = System.Windows.MessageBox;
using WpfMessageBoxButton = System.Windows.MessageBoxButton;
using WpfMessageBoxImage = System.Windows.MessageBoxImage;

namespace SmartAwake;

internal static class Program
{
    // Held for the winning process's lifetime so a second launch is blocked.
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    private static void Main()
    {
        // Single-instance guard: if another Smart Awake is already running
        // (e.g. a duplicate copy started at Windows sign-in), exit silently
        // so we never end up with two instances / two tray icons.
        _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Local\SmartAwake_SingleInstance", out bool isNewInstance);
        if (!isNewInstance)
        {
            return;
        }

        // Immediately reset the Windows idle timer to prevent sleep
        // during application initialization. The engine loop thread
        // will establish proper continuous awake state once running.
        AwakeController.ResetSystemIdleTimer();

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            HandleUnhandledException("Unhandled Exception", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString() ?? "Unknown"));

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            HandleUnhandledException("Background Task Exception", args.Exception);
            args.SetObserved();
        };

        var app = new WpfApplication();
        app.DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Apply the saved appearance before constructing a window to avoid a
        // dark/blue flash at startup. Native controls and custom surfaces share it.
        var appearance = new AppSettingsStore().Load();
        AppThemeService.Initialize(appearance.AppearanceTheme, appearance.Accent);
        MainViewModel.ApplyRenderMode(appearance.LowMemoryMode);

        try
        {
            Console.WriteLine("Smart Awake launching...");
            var window = new MainWindow();
            app.Run(window);
        }
        catch (Exception ex)
        {
            HandleUnhandledException("Startup Exception", ex);
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        HandleUnhandledException("UI Thread Exception", args.Exception);
        args.Handled = true;
    }

    private static void HandleUnhandledException(string title, Exception exception)
    {
        var logPath = GetErrorLogPath();

        try
        {
            var payload =
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {title}{Environment.NewLine}" +
                $"{exception}{Environment.NewLine}" +
                $"{new string('-', 80)}{Environment.NewLine}";

            File.AppendAllText(logPath, payload);
        }
        catch
        {
            // Ignore log-write failures to avoid secondary crashes.
        }

        try
        {
            WpfMessageBox.Show(
                $"{title}\n\n{exception.Message}\n\nDetails saved to:\n{logPath}",
                "Smart Awake Error",
                WpfMessageBoxButton.OK,
                WpfMessageBoxImage.Error);
        }
        catch
        {
            // Ignore UI failures if message box cannot be shown.
        }
    }

    private static string GetErrorLogPath()
    {
        var settingsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SmartAwake");

        Directory.CreateDirectory(settingsDir);
        return Path.Combine(settingsDir, "error.log");
    }
}
