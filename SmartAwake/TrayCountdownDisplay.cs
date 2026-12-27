using System.Globalization;

namespace SmartAwake;

/// <summary>At most two digits and a unit, legible in a 16px notification icon.</summary>
public sealed record TrayCountdownDisplay(string Digits, char Unit, bool IsPaused, TimeSpan? NextUpdate)
{
    public string Key => IsPaused ? "paused" : Digits + Unit;

    public static TrayCountdownDisplay Create(TimeSpan remaining, bool paused)
    {
        if (paused) return new("", ' ', true, null);
        var seconds = Math.Max(0, remaining.TotalSeconds);
        var roundedSeconds = Math.Ceiling(seconds);
        double unitSeconds;
        double lowerBoundary;
        char unit;
        if (roundedSeconds < 60)
            (unitSeconds, lowerBoundary, unit) = (1, 0, 's');
        else if (roundedSeconds <= 99 * 60)
            (unitSeconds, lowerBoundary, unit) = (60, 59, 'm');
        else if (roundedSeconds <= 99 * 3600)
            (unitSeconds, lowerBoundary, unit) = (3600, 99 * 60, 'h');
        else
            (unitSeconds, lowerBoundary, unit) = (86400, 99 * 3600, 'd');

        var value = Math.Ceiling(seconds / unitSeconds);
        // Wake at the next digit OR unit boundary, not every second for hours.
        var boundary = Math.Max((value - 1) * unitSeconds, lowerBoundary);
        var next = seconds > 0
            ? TimeSpan.FromSeconds(Math.Clamp(seconds - boundary + 0.02, 0.05, 86400))
            : (TimeSpan?)null;
        return new(Math.Min(99, value).ToString("0", CultureInfo.InvariantCulture), unit, false, next);
    }

    public static string FormatExact(TimeSpan remaining)
    {
        var seconds = Math.Max(0, (long)Math.Ceiling(remaining.TotalSeconds));
        return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }
}
