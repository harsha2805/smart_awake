using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using SmartAwake;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppThemeService.Initialize(AppThemeMode.Dark, AccentChoice.Terracotta);
        foreach (var dark in new[] { false, true })
        foreach (var accent in Enum.GetValues<AccentChoice>())
        {
            var palette = AppearancePalette.Create(dark, accent);
            foreach (var foreground in new[] { "TextPrimary", "TextSecondary", "TextMuted" })
            foreach (var background in new[] { "Window", "Card", "SubtleFill" })
                CheckContrast(palette, foreground, background);
            CheckContrast(palette, "Primary", "Card");
            CheckContrast(palette, "OnAccent", "Primary");
            CheckContrast(palette, "OnAccent", "PrimaryDark");
            CheckContrast(palette, "Success", "SuccessSoft");
            CheckContrast(palette, "Warning", "WarningSoft");
            // Surfaces that carry text in specific states: the ACTIVE hero card,
            // FORCED status text, hover labels/badges, and the power overlay.
            foreach (var foreground in new[] { "TextPrimary", "TextSecondary", "TextMuted" })
                CheckContrast(palette, foreground, "SuccessSoft");
            CheckContrast(palette, "Primary", "SubtleFill");
            CheckContrast(palette, "TextSecondary", "Hover");
            CheckContrast(palette, "TextPrimary", "Hover");
            CheckContrast(palette, "Warning", "Overlay");
            CheckContrast(palette, "Danger", "DangerSoft");
            AppThemeService.SetAppearance(dark ? AppThemeMode.Dark : AppThemeMode.Light, accent);
            if (accent == AccentChoice.Terracotta)
            {
                RenderWindow(dark, false);
                RenderWindow(dark, true);
            }
        }
        // High contrast maps onto system colors; check the built-in contrast themes stay readable.
        foreach (var (window, text, highlight, highlightText) in new[]
                 {
                     ("#000000", "#FFFFFF", "#1AEBFF", "#000000"), // High Contrast Black (Windows 10)
                     ("#FFFFFF", "#000000", "#37006E", "#FFFFFF"), // High Contrast White (Windows 10)
                     ("#000000", "#FFFFFF", "#D6B4FD", "#2B2B2B"), // Night sky
                     ("#202020", "#FFFFFF", "#8EE3F0", "#263B50"), // Aquatic
                     ("#FFFAEF", "#3D3D3D", "#903909", "#FFF5E3"), // Desert
                 })
        {
            var hc = AppearancePalette.CreateHighContrast(window, text, highlight, highlightText);
            if (!hc.Keys.ToHashSet().SetEquals(AppearancePalette.Create(true, AccentChoice.Terracotta).Keys)) throw new Exception("High-contrast palette keys differ");
            foreach (var foreground in new[] { "TextPrimary", "TextSecondary", "TextMuted", "Success", "Warning", "Danger", "Primary" })
            foreach (var background in new[] { "Window", "Card", "SubtleFill", "Hover", "SuccessSoft", "PrimarySoft", "Overlay" })
                CheckContrast(hc, foreground, background);
            CheckContrast(hc, "OnAccent", "Primary");
        }
        // Existing dynamic references must also update when a theme is changed.
        var probe = new TextBlock();
        var probeHost = new Border { Child = probe };
        var probeWindow = new Window { Content = probeHost };
        probe.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
        AppThemeService.SetAppearance(AppThemeMode.Light, AccentChoice.Sage);
        app.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        probeHost.Measure(new Size(100, 100));
        probeHost.Arrange(new Rect(0, 0, 100, 100));
        var expected = (Color)ColorConverter.ConvertFromString(AppearancePalette.Create(false, AccentChoice.Sage)["Primary"]);
        if (((SolidColorBrush)probe.Foreground).Color != expected) throw new Exception("Live resource did not update");
        probeWindow.Close();
        // The palette must still win over WPF-UI's dictionaries after light/dark swaps.
        AppThemeService.SetAppearance(AppThemeMode.Dark, AccentChoice.Plum);
        AppThemeService.SetAppearance(AppThemeMode.Dark, AccentChoice.Sage);
        foreach (var (name, hex) in AppearancePalette.Create(true, AccentChoice.Sage))
        {
            var resolved = (SolidColorBrush)app.FindResource(name + "Brush");
            if (resolved.Color != (Color)ColorConverter.ConvertFromString(hex)) throw new Exception($"{name}Brush is shadowed after a theme swap");
        }
        if (app.Resources.MergedDictionaries.Count != 3) throw new Exception("Palette dictionaries accumulated across swaps");
        var settings = new SmartAwakeSettings { AppearanceTheme = AppThemeMode.Light, Accent = AccentChoice.Plum };
        var roundtrip = System.Text.Json.JsonSerializer.Deserialize<SmartAwakeSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        if (roundtrip.AppearanceTheme != settings.AppearanceTheme || roundtrip.Accent != settings.Accent) throw new Exception("Appearance persistence failed");
        var legacy = System.Text.Json.JsonSerializer.Deserialize<SmartAwakeSettings>("{}")!;
        if (legacy.AppearanceTheme != AppThemeMode.System || legacy.Accent != AccentChoice.Terracotta) throw new Exception("Legacy defaults failed");
        AppThemeService.SetAppearance((AppThemeMode)999, (AccentChoice)999);
        if (AppThemeService.Mode != AppThemeMode.System || AppThemeService.Accent != AccentChoice.Terracotta) throw new Exception("Invalid appearance values not sanitized");
        Console.WriteLine("PASS: six palettes + five high-contrast schemes, readable text contrast, live resources, settings roundtrip/legacy defaults, four WPF renders.");
        app.Shutdown();
    }

    private static void CheckContrast(IReadOnlyDictionary<string, string> palette, string foreground, string background)
    {
        static double Luma(string hex)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            static double Linear(byte value) { var v = value / 255d; return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
            return .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        }
        var a = Luma(palette[foreground]); var b = Luma(palette[background]);
        var contrast = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        if (contrast < 4.5) throw new Exception($"Contrast {foreground}/{background}: {contrast:F2} ({palette[foreground]}/{palette[background]})");
    }

    private static void RenderWindow(bool dark, bool settings)
    {
        // Render the real XAML without its code-behind. This never constructs
        // MainViewModel, reads user settings, registers hotkeys, or arms power actions.
        var doc = XDocument.Load("SmartAwake/MainWindow.xaml");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        doc.Root!.Attribute(x + "Class")!.Remove();
        foreach (var attribute in doc.Descendants().Attributes().ToArray())
        {
            if (attribute.Value.Contains("_On")) attribute.Remove();
            else if (attribute.Name.LocalName == "Source" && attribute.Value == "Styles.xaml")
                attribute.Value = "/SmartAwake;component/Styles.xaml";
            else if (attribute.Value.StartsWith("{Binding "))
                attribute.Value = attribute.Value.Contains("Mode=")
                    ? attribute.Value.Replace("Mode=TwoWay", "Mode=OneWay")
                    : attribute.Value[..^1] + ", Mode=OneWay}";
        }
        doc.Root.Attribute("Icon")?.Remove();
        var window = (Window)XamlReader.Parse(doc.ToString().Replace("clr-namespace:SmartAwake", "clr-namespace:SmartAwake;assembly=SmartAwake"));
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        content.Resources = window.Resources;
        content.DataContext = new PreviewData(settings);
        var surface = new Border { Background = (Brush)Application.Current.Resources["WindowBrush"], Child = content };
        surface.Measure(new Size(820, 880));
        surface.Arrange(new Rect(0, 0, 820, 880));
        surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap(820, 880, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var directory = Path.GetFullPath(".buildtmp/theme-previews");
        Directory.CreateDirectory(directory);
        var filename = $"{(dark ? "dark" : "light")}-{(settings ? "settings" : "main")}.png";
        using var stream = File.Create(Path.Combine(directory, filename));
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(stream);
        Console.WriteLine("Rendered " + filename);
    }
}

public sealed class PreviewData(bool settings)
{
    public bool IsSettingsOpen => settings;
    public bool IsHighContrast => false;
    public bool ScreensaverEnabled => true;
    public bool ScreensaverKeepsPcOn => true;
    public int ScreensaverMinutes => 5;
    public int[] AvailableScreensaverMinutes => [5];
    public bool HasScreensaverHint => true;
    public string ScreensaverHint => "On battery, Windows turns the display off after 5 min, before the screensaver starts. Choose a shorter time to see it.";
    public Array AvailableScreensaverStyles => Enum.GetValues<ScreensaverStyle>();
    public ScreensaverMonitorItem[] ScreensaverMonitors =>
    [
        new("a", "Built-in display", true, ScreensaverStyle.Black, _ => { }),
        new("b", "DELL U2720Q", false, ScreensaverStyle.Shapes, _ => { })
    ];
    public bool IsStayAwakeModeSelected => true;
    public bool IsIndefiniteModeSelected => false;
    public bool IsPowerTimerModeSelected => false;
    public bool IsDownloadConditionSelected => true;
    public bool IsTaskConditionSelected => false;
    public bool ShowStayAwakePrompt => true;
    public bool CanChangeMode => true;
    public bool CanEditSessionConfig => true;
    public bool MouseSimRunning => false;
    public string AppVersionText => "Theme preview";
    public string StatusIndicatorText => "READY";
    public string StatusDescription => "Choose what to wait for, then start watching.";
    public string FormattedSpeed => "0.0 KB/s";
    public string IdleTime => "0s";
    public string LastActionMessage => "Ready";
    public string ConfigSummaryText => "Until work finishes";
    public string ProtectionSummary => "Sleep prevention is OFF";
    public string SessionButtonText => "Start watching";
    public string ThresholdKbpsInput => "100";
    public string IdleTimeoutInput => "3";
    public string MaxDurationHoursInput => "2";
    public string SessionStatusText => "Ready to watch downloads";
    public string MouseSimButtonText => "Start";
    public string MouseSimStatusText => "Off";
    public string DisplayBehaviorModeDescription => "Let Windows manage the display.";
    public AppThemeMode SelectedTheme => AppThemeService.Mode;
    public AccentChoice SelectedAccent => AppThemeService.Accent;
    public Array AvailableThemes => Enum.GetValues<AppThemeMode>();
    public Array AvailableAccents => Enum.GetValues<AccentChoice>();
    public Array AvailableConditions => Enum.GetValues<StayAwakeCondition>();
    public StayAwakeCondition SelectedCondition => StayAwakeCondition.DownloadsFinish;
    public Array AvailableEndActions => Enum.GetValues<SessionEndAction>();
    public SessionEndAction SelectedEndAction => SessionEndAction.AllowSleep;
    public Array AvailableDisplayBehaviorModes => Enum.GetValues<DisplayBehaviorMode>();
    public DisplayBehaviorMode SelectedDisplayBehaviorMode => DisplayBehaviorMode.Default;
}
