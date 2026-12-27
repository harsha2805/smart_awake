using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Application = System.Windows.Application;
using Color = System.Windows.Media.Color;

namespace SmartAwake;

public static class AppThemeService
{
    private static bool _initialized;
    private static string? _appliedThemeKey;
    private static string? _appliedPaletteKey;
    private static ResourceDictionary? _palette;
    public static AppThemeMode Mode { get; private set; } = AppThemeMode.System;
    public static AccentChoice Accent { get; private set; } = AccentChoice.Terracotta;
    /// <summary>True while Windows high contrast is on; the palette then follows system colors instead of Mode/Accent.</summary>
    public static bool IsHighContrast { get; private set; }
    public static event EventHandler? Changed;

    public static void Initialize(AppThemeMode mode, AccentChoice accent)
    {
        if (!_initialized)
        {
            var resources = Application.Current.Resources;
            resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
            resources.MergedDictionaries.Add(new ControlsDictionary());
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            Application.Current.Exit += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _initialized = true;
        }
        SetAppearance(mode, accent);
    }

    public static void SetAppearance(AppThemeMode mode, AccentChoice accent)
    {
        Mode = Enum.IsDefined(mode) ? mode : AppThemeMode.System;
        Accent = Enum.IsDefined(accent) ? accent : AccentChoice.Terracotta;
        if (Application.Current is null || !_initialized) return;
        Apply();
    }

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value == 0;
        }
        catch { return true; }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // Light/dark (System mode) and high contrast both arrive here; Apply is a no-op when nothing changed.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        _ = dispatcher.BeginInvoke(Apply);
    }

    private static void Apply()
    {
        // Read live from Win32: WPF's SystemParameters/SystemColors caches may not be refreshed yet
        // when UserPreferenceChanged arrives.
        var highContrast = System.Windows.Forms.SystemInformation.HighContrast;
        IReadOnlyDictionary<string, string> colors;
        string themeKey, paletteKey;
        if (highContrast)
        {
            colors = AppearancePalette.CreateHighContrast(
                SysColorHex(COLOR_WINDOW), SysColorHex(COLOR_WINDOWTEXT), SysColorHex(COLOR_HIGHLIGHT), SysColorHex(COLOR_HIGHLIGHTTEXT));
            // Switching between contrast themes changes the colors without toggling high contrast.
            themeKey = paletteKey = "hc:" + string.Concat(colors["Window"], colors["TextPrimary"], colors["Primary"], colors["OnAccent"]);
        }
        else
        {
            var dark = Mode == AppThemeMode.Dark || (Mode == AppThemeMode.System && IsSystemDark());
            colors = AppearancePalette.Create(dark, Accent);
            themeKey = dark ? "dark" : "light";
            paletteKey = themeKey + ":" + Accent;
        }
        if (_appliedPaletteKey == paletteKey) return;

        // An accent-only change keeps WPF-UI's light/dark dictionary.
        if (_appliedThemeKey != themeKey)
        {
            var theme = highContrast ? ApplicationTheme.HighContrast : themeKey == "dark" ? ApplicationTheme.Dark : ApplicationTheme.Light;
            ApplicationThemeManager.Apply(theme, highContrast ? WindowBackdropType.None : WindowBackdropType.Mica, updateAccent: false);
        }
        var resources = Application.Current.Resources;
        // Swap the palette as one merged dictionary: each top-level key write re-resolves
        // every dynamic reference in open windows (~80 ms for 42 keys vs ~5 ms for one swap).
        // WPF-UI replaces its theme dictionary in place, so this one stays last and wins.
        var palette = new ResourceDictionary();
        foreach (var (name, hex) in colors)
        {
            var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            palette[name + "Color"] = color;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            palette[name + "Brush"] = brush;
        }
        var index = _palette is null ? -1 : resources.MergedDictionaries.IndexOf(_palette);
        if (index >= 0) resources.MergedDictionaries[index] = palette;
        else resources.MergedDictionaries.Add(palette);
        _palette = palette;
        var primary = (Color)palette["PrimaryColor"];
        // Supply the chosen palette rather than deriving it from Windows blue.
        ApplicationAccentColorManager.Apply(primary, primary, primary, primary);
        // Accent keys stay top-level: the accent manager writes them there, above merged dictionaries.
        resources["AccentFillColorDefaultBrush"] = palette["PrimaryBrush"];
        resources["AccentFillColorSecondaryBrush"] = palette["PrimaryDarkBrush"];
        resources["TextOnAccentFillColorPrimaryBrush"] = palette["OnAccentBrush"];
        _appliedThemeKey = themeKey;
        _appliedPaletteKey = paletteKey;
        IsHighContrast = highContrast;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private const int COLOR_WINDOW = 5;
    private const int COLOR_WINDOWTEXT = 8;
    private const int COLOR_HIGHLIGHT = 13;
    private const int COLOR_HIGHLIGHTTEXT = 14;

    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);

    // COLORREF is 0x00BBGGRR.
    private static string SysColorHex(int index)
    {
        var value = GetSysColor(index);
        return $"#{value & 0xFF:X2}{(value >> 8) & 0xFF:X2}{(value >> 16) & 0xFF:X2}";
    }
}
