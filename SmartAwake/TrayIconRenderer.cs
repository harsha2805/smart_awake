using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;

namespace SmartAwake;

/// <summary>Small, cached-by-caller tray graphics; every native handle is released.</summary>
public static class TrayIconRenderer
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public static Icon CreateBrand(Stream png, Color statusColor)
    {
        using var source = new Bitmap(png);
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(source, new Rectangle(0, 0, 32, 32));
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var border = new SolidBrush(Color.FromArgb(27, 27, 25));
            using var badge = new SolidBrush(statusColor);
            graphics.FillEllipse(border, 21, 21, 11, 11);
            graphics.FillEllipse(badge, 23, 23, 7, 7);
        }
        return ToIcon(bitmap);
    }

    public static Icon CreateCountdown(TrayCountdownDisplay display, Color? accent = null)
    {
        using var bitmap = RenderCountdown(display, accent);
        return ToIcon(bitmap);
    }

    public static Bitmap RenderCountdown(TrayCountdownDisplay display, Color? accent = null)
    {
        var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        // Grayscale antialiasing avoids ClearType color fringes in shell icons.
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var background = new SolidBrush(Color.FromArgb(33, 29, 24));
        graphics.FillRectangle(background, 0, 0, 32, 32);
        using var foreground = new SolidBrush(display.IsPaused ? Color.FromArgb(203, 213, 225)
            : display.Unit == 's' ? Color.FromArgb(251, 191, 36) : accent ?? Color.FromArgb(233, 162, 123));
        if (display.IsPaused)
        {
            graphics.FillRectangle(foreground, 8, 6, 6, 20);
            graphics.FillRectangle(foreground, 18, 6, 6, 20);
        }
        else
        {
            // Native Windows typography; fonts are allocated only when the cached
            // counter changes and disposed with each render, not on every tick.
            using var numberFont = new Font("Segoe UI", 22, FontStyle.Bold, GraphicsUnit.Pixel);
            using var unitFont = new Font("Segoe UI", 9, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat(StringFormat.GenericTypographic);
            format.FormatFlags |= StringFormatFlags.NoWrap;
            DrawCenteredText(graphics, foreground, display.Digits, numberFont,
                new RectangleF(1, 0, 30, 23), format);
            DrawCenteredText(graphics, foreground, char.ToUpperInvariant(display.Unit).ToString(), unitFont,
                new RectangleF(1, 22, 30, 10), format);
        }
        return bitmap;
    }

    private static void DrawCenteredText(Graphics graphics, Brush brush, string text,
        Font font, RectangleF bounds, StringFormat format)
    {
        var size = graphics.MeasureString(text, font, PointF.Empty, format);
        graphics.DrawString(text, font, brush,
            new PointF(bounds.X + (bounds.Width - size.Width) / 2,
                bounds.Y + (bounds.Height - size.Height) / 2), format);
    }

    private static Icon ToIcon(Bitmap bitmap)
    {
        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally { _ = DestroyIcon(handle); }
    }
}
