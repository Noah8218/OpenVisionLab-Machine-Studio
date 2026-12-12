using System.Globalization;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Converter;

/// <summary>값 × ConverterParameter(0~1 비율). 촬영 화면의 위쪽 띠가 영상 틀 높이를 다 먹지 않도록 최대 높이를 영역 높이의 비율로 정할 때 쓴다.</summary>
public sealed class FractionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double height && double.TryParse(parameter as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) && height > 0
            ? height * ratio
            : double.PositiveInfinity;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
