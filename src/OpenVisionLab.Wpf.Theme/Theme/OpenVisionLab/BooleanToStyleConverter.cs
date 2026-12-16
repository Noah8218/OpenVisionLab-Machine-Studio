using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>상태에 따라 기존 스타일 두 개 중 하나를 선택한다. 색과 상호작용은 선택된 스타일이 처리한다.</summary>
public sealed class BooleanToStyleConverter : IValueConverter
{
    public Style WhenTrue { get; set; } = null!;
    public Style WhenFalse { get; set; } = null!;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? WhenTrue : WhenFalse;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
