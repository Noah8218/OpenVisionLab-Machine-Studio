using System.Globalization;
using System.Windows;
using System.Windows.Data;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Converter;

/// <summary>
/// 역할: 비전 설정 왼쪽 목록의 카메라 행을 왼쪽 필터(유닛 · 종류 칩 · 검색)에 맞춰 보이거나 접는다.
/// 흐름: 값 = [카메라 장치 Id, 필터를 거친 장치 목록(EquipmentOutlineDevices), 종류 칩 키, 검색어, 유닛 Id]. 필터가 모두 기본이면 항상 보인다.
/// 상태: 행을 접기만 하고 목록 원본·선택은 건드리지 않는다(선택된 카메라가 걸러져도 선택 카메라는 그대로다).
/// </summary>
public sealed class CameraOutlineFilterVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length != 5 || values[0] is not string deviceId) return Visibility.Visible;
        var allKind = values[2] is not string kind || kind.Length == 0 || kind == EquipmentOutlineKindChip.AllKey;
        var noSearch = values[3] is not string query || string.IsNullOrWhiteSpace(query);
        var noUnit = values[4] is not string unitId || unitId.Length == 0;
        if (allKind && noSearch && noUnit) return Visibility.Visible;
        return values[1] is IEnumerable<EquipmentOutlinePartItem> devices
            && devices.Any(part => string.Equals(part.Item.BehaviorBindingId, deviceId, StringComparison.Ordinal))
            ? Visibility.Visible : Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
