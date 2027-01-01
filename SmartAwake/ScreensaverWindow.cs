using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace SmartAwake;

/// <summary>
/// The screensaver on one monitor. Everything that moves uses WPF animations at a capped
/// frame rate over a flat black background, with no blur, shadow or transparency layers;
/// the black style runs no animation or timer at all.
/// </summary>
public sealed class ScreensaverWindow : Window
{
    private const uint SwpNoActivate = 0x0010;
    private static readonly IntPtr HwndTopmost = new(-1);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    private readonly System.Drawing.Rectangle _bounds;
    private readonly ScreensaverStyle _style;
    private readonly bool _isOled;
    private readonly bool _reduced;
    private readonly Canvas _canvas = new() { ClipToBounds = true, IsHitTestVisible = false };
    private DispatcherTimer? _clockTimer;

    /// <param name="reduced">Fewer shapes at a lower frame rate, for when the UI is drawn by the CPU.</param>
    public ScreensaverWindow(System.Drawing.Rectangle bounds, ScreensaverStyle style, bool isOled, bool reduced)
    {
        _bounds = bounds;
        _style = style;
        _isOled = isOled;
        _reduced = reduced;

        Title = "Smart Awake screensaver";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = System.Windows.Media.Brushes.Black;
        Cursor = System.Windows.Input.Cursors.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = _canvas;
        Loaded += (_, _) => Build(ActualWidth, ActualHeight);
        Closed += (_, _) => _clockTimer?.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Placed in pixels: WPF's Left/Top are scaled by one monitor's DPI and miss the others.
        _ = SetWindowPos(new WindowInteropHelper(this).Handle, HwndTopmost,
            _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height, SwpNoActivate);
    }

    private void Build(double width, double height)
    {
        switch (_style)
        {
            case ScreensaverStyle.Clock:
                BuildClock(width, height);
                break;
            case ScreensaverStyle.Shapes:
                BuildShapes(width, height);
                break;
        }
    }

    // ── Clock ──

    private void BuildClock(double width, double height)
    {
        var time = new TextBlock
        {
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontWeight = FontWeights.Light,
            FontSize = Math.Clamp(height / 6, 56, 200),
            // Never full white: a dimmer clock wears an OLED panel less.
            Foreground = Frozen(_isOled ? Color.FromRgb(0x8C, 0x86, 0x80) : Color.FromRgb(0xD8, 0xD2, 0xCB)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var date = new TextBlock
        {
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = time.FontSize / 6,
            Foreground = Frozen(_isOled ? Color.FromRgb(0x6B, 0x66, 0x61) : Color.FromRgb(0x9A, 0x94, 0x8D)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var panel = new StackPanel { Children = { time, date }, CacheMode = new BitmapCache() };

        void Update()
        {
            var now = DateTime.Now;
            time.Text = now.ToString("t", CultureInfo.CurrentCulture);
            date.Text = now.ToString("dddd, d MMMM", CultureInfo.CurrentCulture);
            // Wakes once a minute, just after it changes.
            _clockTimer!.Interval = TimeSpan.FromMilliseconds(60_050 - now.Second * 1000 - now.Millisecond);
        }

        _clockTimer = new DispatcherTimer(DispatcherPriority.Background);
        _clockTimer.Tick += (_, _) => Update();
        Update();
        _clockTimer.Start();

        panel.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        // Room for a wider time or date later on ("11:11" to "20:00").
        var size = new System.Windows.Size(panel.DesiredSize.Width * 1.1, panel.DesiredSize.Height);
        var move = new TranslateTransform();
        panel.RenderTransform = move;
        _canvas.Children.Add(panel);

        // Straight lines at two unrelated speeds: it covers the whole screen and doesn't linger at the edges.
        var random = new Random();
        Drift(move, TranslateTransform.XProperty, 0, width - size.Width, 97, random, easing: null);
        Drift(move, TranslateTransform.YProperty, 0, height - size.Height, 61, random, easing: null);
    }

    // ── Shapes: a few sleepy characters that wander, wobble and blink ──

    private static readonly Color[] ShapeColors =
    [
        Color.FromRgb(0xE9, 0xA2, 0x7B), // terracotta
        Color.FromRgb(0x8F, 0xB9, 0x96), // sage
        Color.FromRgb(0xB5, 0x8D, 0xC4), // plum
        Color.FromRgb(0xF2, 0xC9, 0x6D), // honey
        Color.FromRgb(0x7F, 0xB2, 0xD1), // sky
        Color.FromRgb(0xE2, 0x8A, 0x97)  // rose
    ];

    private void BuildShapes(double width, double height)
    {
        var random = new Random();
        var count = _reduced ? 4 : 8;
        var unit = Math.Min(width, height);

        for (var i = 0; i < count; i++)
        {
            var size = unit * (0.10 + 0.11 * random.NextDouble());
            var color = ShapeColors[i % ShapeColors.Length];
            var character = CreateCharacter(i % 4, size, color, random);
            if (_isOled) character.Opacity = 0.6;

            var move = new TranslateTransform();
            var scale = new ScaleTransform(1, 1);
            var tilt = new RotateTransform();
            character.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            character.RenderTransform = new TransformGroup { Children = { scale, tilt, move } };
            _canvas.Children.Add(character);

            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            // Tilted and stretched, a shape reaches past its own box.
            var inset = size * 0.16;
            Drift(move, TranslateTransform.XProperty, inset, width - size - inset, 22 + 16 * random.NextDouble(), random, ease);
            Drift(move, TranslateTransform.YProperty, inset, height - size - inset, 15 + 12 * random.NextDouble(), random, ease);
            Drift(tilt, RotateTransform.AngleProperty, -16, 16, 3.5 + 3 * random.NextDouble(), random, ease);
            // Squash and stretch: one axis grows while the other shrinks.
            var breath = 1.6 + 1.2 * random.NextDouble();
            var phase = random.NextDouble();
            Drift(scale, ScaleTransform.ScaleXProperty, 0.94, 1.06, breath, phase, ease);
            Drift(scale, ScaleTransform.ScaleYProperty, 1.06, 0.94, breath, phase, ease);
        }
    }

    private Grid CreateCharacter(int kind, double size, Color color, Random random)
    {
        var fill = Frozen(color);
        Shape body = kind switch
        {
            0 => new Ellipse { Fill = fill },
            1 => new System.Windows.Shapes.Rectangle { Fill = fill, RadiusX = size * 0.28, RadiusY = size * 0.28 },
            2 => new Path { Fill = fill, Data = Geometry.Parse("M50,6 C58,6 62,11 66,18 L94,70 C100,82 95,94 80,94 L20,94 C5,94 0,82 6,70 L34,18 C38,11 42,6 50,6 Z"), Stretch = Stretch.Fill },
            _ => new Path { Fill = fill, Data = Geometry.Parse("M50,4 C60,4 62,16 71,20 C80,24 92,18 96,28 C100,38 88,44 88,54 C88,64 98,72 91,81 C84,90 74,82 64,86 C56,89 56,98 46,96 C36,94 38,84 29,80 C20,76 8,80 4,70 C0,60 12,56 13,46 C14,36 4,28 11,19 C18,10 28,18 37,14 C44,11 42,4 50,4 Z"), Stretch = Stretch.Fill }
        };

        var ink = Frozen(Color.FromRgb(0x2A, 0x22, 0x1F));
        var eyeSize = size * 0.11;
        var blink = new ScaleTransform(1, 1);
        var eyes = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, kind == 2 ? size * 0.14 : 0, 0, size * 0.06),
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
            RenderTransform = blink,
            Children =
            {
                new Ellipse { Width = eyeSize, Height = eyeSize * 1.25, Fill = ink, Margin = new Thickness(0, 0, size * 0.16, 0) },
                new Ellipse { Width = eyeSize, Height = eyeSize * 1.25, Fill = ink }
            }
        };
        var smile = new Path
        {
            Data = Geometry.Parse("M0,0 Q5,6 10,0"),
            Stretch = Stretch.Uniform,
            Stroke = ink,
            StrokeThickness = size * 0.025,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = size * 0.16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, size * (kind == 2 ? 0.44 : 0.3), 0, 0)
        };

        // Two quick blinks in a cycle of several seconds; the value only changes while blinking.
        var cycle = 5 + 5 * random.NextDouble();
        var blinks = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromSeconds(cycle),
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = TimeSpan.FromSeconds(-cycle * random.NextDouble())
        };
        foreach (var at in new[] { cycle * 0.45, cycle * 0.45 + 0.4 })
        {
            blinks.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromSeconds(at)));
            blinks.KeyFrames.Add(new LinearDoubleKeyFrame(0.1, TimeSpan.FromSeconds(at + 0.1)));
            blinks.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromSeconds(at + 0.22)));
        }
        Timeline.SetDesiredFrameRate(blinks, FrameRate);
        blink.BeginAnimation(ScaleTransform.ScaleYProperty, blinks);

        return new Grid { Width = size, Height = size, Children = { body, eyes, smile } };
    }

    // ── Helpers ──

    private int FrameRate => _reduced ? 15 : 30;

    private void Drift(Animatable target, DependencyProperty property, double from, double to, double seconds, Random random, IEasingFunction? easing) =>
        Drift(target, property, from, to, seconds, random.NextDouble(), easing);

    /// <summary>Goes back and forth forever, starting partway through (<paramref name="phase"/> 0–1).</summary>
    private void Drift(Animatable target, DependencyProperty property, double from, double to, double seconds, double phase, IEasingFunction? easing)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = TimeSpan.FromSeconds(-2 * seconds * phase),
            EasingFunction = easing
        };
        Timeline.SetDesiredFrameRate(animation, FrameRate);
        target.BeginAnimation(property, animation);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
