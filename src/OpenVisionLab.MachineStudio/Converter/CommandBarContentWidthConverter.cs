using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Converter;

public sealed class CommandBarContentWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values is [double width, Thickness margin] ? Math.Max(0, width - margin.Left - margin.Right) : DependencyProperty.UnsetValue;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => [Binding.DoNothing, Binding.DoNothing];
}
