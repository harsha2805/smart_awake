namespace SmartAwake;

public enum ScreensaverStyle
{
    Black,
    Clock,
    Shapes
}

public static class ScreensaverStyleExtensions
{
    public static string ToDisplayText(this ScreensaverStyle style) => style switch
    {
        ScreensaverStyle.Black => "Black screen",
        ScreensaverStyle.Clock => "Drifting clock",
        ScreensaverStyle.Shapes => "Floating shapes",
        _ => style.ToString()
    };

    /// <summary>Black pixels are off on an OLED panel; any other panel keeps its backlight on, so motion is the better default.</summary>
    public static ScreensaverStyle Suggested(bool isOled) => isOled ? ScreensaverStyle.Black : ScreensaverStyle.Shapes;
}

/// <summary>What one monitor shows, keyed by its device path so the choice survives re-plugging and renumbering.</summary>
public sealed class ScreensaverMonitorSettings
{
    public string DevicePath { get; set; } = string.Empty;
    public bool IsOled { get; set; }
    public ScreensaverStyle Style { get; set; } = ScreensaverStyle.Shapes;
}

public sealed record ScreensaverOptions(
    bool Enabled,
    TimeSpan Delay,
    bool KeepPcOn,
    IReadOnlyList<ScreensaverMonitorSettings> Monitors);
