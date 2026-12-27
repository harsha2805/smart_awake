using System.Collections;
using System.Globalization;
using System.Windows.Data;

namespace SmartAwake;

/// <summary>
/// Section header of the running-task picker, e.g. "Apps (10)". Counts executables
/// only, as Task Manager does, not the process rows of expanded groups.
/// Bindings: the section's Name, ItemCount (only so it re-evaluates when that changes), and Items.
/// </summary>
public sealed class TaskGroupHeaderConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var name = values.Length > 0 ? values[0]?.ToString() ?? string.Empty : string.Empty;
        var count = values.Length > 2 && values[2] is IEnumerable items
            ? items.OfType<RunningTaskInfo>().Count(task => task.IsGroup)
            : 0;
        return $"{name} ({count})";
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
