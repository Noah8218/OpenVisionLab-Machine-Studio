using System.Globalization;
using System.Windows.Data;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Converter;

/// <summary>
/// 유닛 자리 카드의 제품 줄을 제품 번호 규칙(R〈실행 번호〉-WP〈순번〉)으로 만든다(시각 QA S-04, 2026-12-05).
/// 값: [0] 자리 제품 ID(EquipmentUnitSlotItem.InstanceId), [1] 실행 중인지(MainViewModel.HasActiveSimulationRun),
/// [2] 진행 중 실행이 받을 번호(RunHistory.ActiveRunNumber), [3] 이번 세션 마지막 실행 번호 글("#3", RunHistory.SessionRunNumberText).
/// 실행 중이면 진행 중 번호, 끝난 뒤에는 이번 세션 마지막 실행 번호를 붙인다. 번호를 모르면 "WP001"만 보인다(ScreenNames.Product와 같은 규칙).
/// </summary>
public sealed class SlotProductNumberConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var instanceId = values.Length > 0 ? values[0] as string : null;
        var run = EquipmentUnitSlotItem.ProductRunNumber(values.Length > 1 && values[1] is true, values.Length > 2 && values[2] is int active ? active : 0,
            values.Length > 3 ? values[3] as string : null);
        return EquipmentUnitSlotItem.ProductNumber(instanceId, run);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => targetTypes.Select(_ => Binding.DoNothing).ToArray();
}
