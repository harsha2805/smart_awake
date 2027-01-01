using System.Globalization;
using System.Windows.Data;

namespace SmartAwake;

/// <summary>
/// Renders any of the app's enums with their friendly display text so
/// ComboBox item templates don't need one converter per enum type.
/// </summary>
public sealed class EnumDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value switch
        {
            StayAwakeCondition condition => condition.ToDisplayText(),
            SessionEndAction endAction => endAction.ToDisplayText(),
            ScheduledPowerAction powerAction => powerAction.ToDisplayText(),
            DisplayBehaviorMode displayMode => displayMode.ToDisplayText(),
            ScreensaverStyle style => style.ToDisplayText(),
            null => string.Empty,
            _ => value.ToString() ?? string.Empty
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
