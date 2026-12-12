using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Converter;

// R40 .simulation-strip CSS: the height media query follows and overrides the width query.
// This presentation-only conversion does not change the shell's Compact state or its other workspaces.
public sealed class SimulationStripMetricsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [double width, double height]) return DependencyProperty.UnsetValue;
        double vertical = height <= 820 ? 8 : width <= 1450 ? 10 : 12;
        double horizontal = width <= 1450 ? 13 : 18;
        return parameter as string == "Padding"
            ? new Thickness(horizontal, vertical, horizontal, vertical)
            : 40 + 2 * vertical;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();
}
