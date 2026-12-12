using System.Globalization;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Converter;

public sealed class CommandBarDensityConverter : IValueConverter
{
    // The command bar compacts below 1000 px; a numeric ConverterParameter sets another width threshold for the same check.
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double width && width < (double.TryParse(parameter as string, NumberStyles.Float, CultureInfo.InvariantCulture, out double threshold) ? threshold : 1000);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
