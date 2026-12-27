using System.Globalization;
using System.Windows.Data;

namespace SmartAwake;

public sealed class DisplayBehaviorModeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is DisplayBehaviorMode mode
            ? mode.ToDisplayText()
            : string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return System.Windows.Data.Binding.DoNothing;
    }
}

