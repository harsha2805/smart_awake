using System.ComponentModel;

namespace SmartAwake;

/// <summary>One monitor's row in the screensaver settings.</summary>
public sealed class ScreensaverMonitorItem(
    string devicePath, string name, bool isOled, ScreensaverStyle style, Action<ScreensaverMonitorItem> changed) : INotifyPropertyChanged
{
    private bool _isOled = isOled;
    private ScreensaverStyle _style = style;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DevicePath { get; } = devicePath;
    public string Name { get; } = name;

    /// <summary>Windows doesn't say what kind of panel a monitor has, so this is the user's to set. Changing it picks the style that suits the panel.</summary>
    public bool IsOled
    {
        get => _isOled;
        set
        {
            if (_isOled == value) return;
            _isOled = value;
            _style = ScreensaverStyleExtensions.Suggested(value);
            Notify();
        }
    }

    public ScreensaverStyle Style
    {
        get => _style;
        set
        {
            if (_style == value) return;
            _style = value;
            Notify();
        }
    }

    public string Advice => (_isOled, _style) switch
    {
        (true, ScreensaverStyle.Black) => "Black pixels are off on an OLED screen: the least power and no burn-in.",
        (true, _) => "Shown dimmed and always moving to avoid burn-in. Black uses less power.",
        (false, ScreensaverStyle.Black) => "The backlight stays on behind a black picture, so this saves little power.",
        (false, _) => "Keeps the picture moving so nothing stays on the screen."
    };

    private void Notify()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        changed(this);
    }
}
