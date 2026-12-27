using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SmartAwake;

internal static class TrayIconTests
{
    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr process, int flags);

    public static void Run()
    {
        (double Seconds, string Key)[] cases =
        [
            (-1, "0s"), (0, "0s"), (0.2, "1s"), (1, "1s"), (59, "59s"),
            (59.5, "1m"), (60, "1m"), (60.2, "2m"), (120, "2m"),
            (1800, "30m"), (5940, "99m"), (5940.1, "2h"),
            (7200, "2h"), (356400, "99h"), (356400.1, "5d"), (604800, "7d")
        ];
        foreach (var (seconds, expected) in cases)
        {
            var remaining = TimeSpan.FromSeconds(seconds);
            var display = TrayCountdownDisplay.Create(remaining, false);
            Assert(display.Key == expected, $"{seconds}s displays {expected}");
            if (display.NextUpdate is { } delay)
            {
                Assert(delay > TimeSpan.Zero, "Positive update delay");
                var next = TrayCountdownDisplay.Create(remaining - delay, false);
                Assert(next.Key != display.Key, $"Timer reaches a new digit/unit after {delay.TotalSeconds:F2}s");
            }
        }
        var paused = TrayCountdownDisplay.Create(TimeSpan.FromHours(2), true);
        Assert(paused.Key == "paused" && paused.NextUpdate is null, "Paused counter stops ticking");
        Assert(TrayCountdownDisplay.Create(TimeSpan.Zero, false).NextUpdate is null, "Expired counter stops ticking");
        Assert(TrayCountdownDisplay.FormatExact(TimeSpan.FromSeconds(90061)) == "25:01:01", "Tooltip supports times over 24 hours");
        Assert(TrayCountdownDisplay.FormatExact(TimeSpan.FromSeconds(-5)) == "00:00:00", "Expired tooltip never goes negative");

        using var process = Process.GetCurrentProcess();
        using (var warmup = TrayIconRenderer.CreateCountdown(paused)) { }
        var gdiBefore = GetGuiResources(process.Handle, 0);
        var userBefore = GetGuiResources(process.Handle, 1);
        for (var i = 0; i < 500; i++)
        {
            using var icon = TrayIconRenderer.CreateCountdown(
                TrayCountdownDisplay.Create(TimeSpan.FromSeconds(i % 60), false));
            Assert(icon.Width == 32 && icon.Height == 32, "Native icon is 32px");
        }
        Assert(GetGuiResources(process.Handle, 0) <= gdiBefore + 2, "No GDI handle growth after 500 redraws");
        Assert(GetGuiResources(process.Handle, 1) <= userBefore + 2, "No USER/icon handle growth after 500 redraws");
        SavePreview();
        Console.WriteLine("PASS: 16 countdown boundary cases, exact tooltip, pause/expiry, 500 redraws without native handle growth.");
    }

    private static void SavePreview()
    {
        var samples = new[]
        {
            ("30 minutes", TrayCountdownDisplay.Create(TimeSpan.FromMinutes(30), false)),
            ("2 hours", TrayCountdownDisplay.Create(TimeSpan.FromHours(2), false)),
            ("59 seconds", TrayCountdownDisplay.Create(TimeSpan.FromSeconds(59), false)),
            ("9 seconds", TrayCountdownDisplay.Create(TimeSpan.FromSeconds(9), false)),
            ("Paused", TrayCountdownDisplay.Create(TimeSpan.FromMinutes(30), true))
        };
        using var preview = new Bitmap(720, 250);
        using var graphics = Graphics.FromImage(preview);
        graphics.Clear(Color.FromArgb(20, 27, 38));
        using var titleFont = new Font("Segoe UI", 16, FontStyle.Bold);
        using var font = new Font("Segoe UI", 10);
        using var text = new SolidBrush(Color.FromArgb(226, 232, 240));
        graphics.DrawString("Smart Awake · live tray countdown", titleFont, text, 22, 14);
        graphics.DrawString("Actual 16px size above; enlarged detail below", font, text, 22, 48);
        for (var i = 0; i < samples.Length; i++)
        {
            var x = 30 + i * 140;
            using var bitmap = TrayIconRenderer.RenderCountdown(samples[i].Item2);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(bitmap, new Rectangle(x + 24, 82, 16, 16));
            graphics.DrawImage(bitmap, new Rectangle(x, 110, 64, 64));
            graphics.DrawString(samples[i].Item1, font, text, x, 190);
        }
        var path = Path.GetFullPath("SmartAwake/Assets/Brand/tray-countdown-preview.png");
        preview.Save(path, ImageFormat.Png);
        Console.WriteLine("Preview: " + path);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + message);
    }
}
