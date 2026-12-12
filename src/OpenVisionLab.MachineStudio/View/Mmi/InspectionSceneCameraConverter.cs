using System.Globalization;
using System.Windows.Data;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.View.Mmi;

public sealed class InspectionSceneCameraConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [string cameraId, IEnumerable<LayoutItem> items]
            ? items.FirstOrDefault(item => item.Kind == LayoutItemKind.Camera && item.BehaviorBindingId == cameraId)
            : null;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
