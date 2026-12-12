using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning;

/// <summary>참이면 Visible, 거짓이면 Collapsed. ConverterParameter가 "invert"면 반대로 한다(셸 변환기와 같은 규칙).</summary>
public sealed class BooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value is true;
        if (string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase)) visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility.Visible ^ string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase);
}
