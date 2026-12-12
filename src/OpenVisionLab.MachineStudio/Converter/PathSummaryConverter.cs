using System.Globalization;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Converter;

// Display only: the TextBox retains the complete bound path for editing and copying.
public sealed class PathSummaryConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string path = value as string ?? string.Empty;
        string trimmed = path.TrimEnd('\\', '/');
        int separator = trimmed.LastIndexOfAny(['\\', '/']);
        return separator < 0 ? path : "…" + trimmed[separator..];
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
