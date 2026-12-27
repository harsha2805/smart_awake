using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SmartAwake;

/// <summary>
/// Fullscreen black overlay used by "Black Out Screen (No Lock)" mode.
/// The panel stays powered (so Modern Standby never engages and the session
/// is never locked); the overlay just paints every monitor black.
/// Dismissed by a key press, a mouse button, or a continuous mouse movement —
/// the single positional jumps produced by the Mouse Jiggler do not dismiss it.
/// </summary>
public sealed class ScreenBlackout : IDisposable
{
    private Window? _window;
    private DateTime _lastMoveUtc = DateTime.MinValue;
    private System.Windows.Point _lastMovePos;
    private bool _disposed;

    public event EventHandler? Dismissed;

    public bool IsActive => _window is not null;

    public void Show()
    {
        if (_disposed || _window is not null)
        {
            return;
        }

        var hint = new TextBlock
        {
            Text = "Screen blacked out — press any key to bring it back",
            FontSize = 13,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3A, 0x46, 0x55)),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 48)
        };

        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Background = System.Windows.Media.Brushes.Black,
            Cursor = System.Windows.Input.Cursors.None,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = SystemParameters.VirtualScreenLeft,
            Top = SystemParameters.VirtualScreenTop,
            Width = SystemParameters.VirtualScreenWidth,
            Height = SystemParameters.VirtualScreenHeight,
            Content = hint
        };

        _window.KeyDown += (_, _) => Close();
        _window.MouseDown += (_, _) => Close();
        _window.MouseMove += OnMouseMove;
        _window.Deactivated += (_, _) => Close();

        _window.Show();
        _window.Activate();
        _ = _window.Focus();

        // Let the hint linger, then fade it away so the screen is truly black.
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(3))
        {
            BeginTime = TimeSpan.FromSeconds(4),
            FillBehavior = FillBehavior.HoldEnd
        };
        hint.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public void Close()
    {
        var window = _window;

        if (window is null)
        {
            return;
        }

        _window = null;
        _lastMoveUtc = DateTime.MinValue;

        try
        {
            window.Close();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ScreenBlackout] Close warning: {ex.Message}");
        }

        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_window is null)
        {
            return;
        }

        var pos = e.GetPosition(_window);
        var now = DateTime.UtcNow;
        var sinceLast = now - _lastMoveUtc;
        var distance = (pos - _lastMovePos).Length;

        _lastMoveUtc = now;
        _lastMovePos = pos;

        // A human drags the cursor as a rapid stream of small moves; the Mouse
        // Jiggler teleports it once every few seconds. Only the stream dismisses.
        if (sinceLast < TimeSpan.FromMilliseconds(500) && distance >= 2)
        {
            Close();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
    }
}
