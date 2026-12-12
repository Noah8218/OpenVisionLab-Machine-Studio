using System.Globalization;
using System.Windows.Data;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Converter;

/// <summary>
/// 역할: 비전 설정 왼쪽 카메라 행의 꼬리표(CAM-01)를 보인다. 저장된 장치 Id는 바꾸지 않는다.
/// 흐름: 값 = [카메라 장치 Id, 장비 목록(EquipmentOutlineDevices)]. 목록에서 같은 장치의 DisplayTag를 찾고, 없으면 빈 글이다(장치 ID는 보이지 않는다, 사용자 지시 2026-12-03).
/// </summary>
public sealed class CameraDisplayTagConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length != 2 || values[0] is not string deviceId) return string.Empty;
        var tag = (values[1] as IEnumerable<EquipmentOutlinePartItem>)?
            .FirstOrDefault(part => string.Equals(part.Item.BehaviorBindingId, deviceId, StringComparison.Ordinal))?.DisplayTag;
        return tag ?? string.Empty;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
