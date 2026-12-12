using System.Globalization;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Converter;

public sealed class UnitScopeSelectionConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => values.Length == 2
        && values[0] is string id && !string.IsNullOrWhiteSpace(id)
        && values[1] is string activeId && string.Equals(id, activeId, StringComparison.Ordinal);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => [Binding.DoNothing, Binding.DoNothing];
}
