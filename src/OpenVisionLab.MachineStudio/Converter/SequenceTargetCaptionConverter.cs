using System.Globalization;
using System.Windows.Data;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Converter;

/// <summary>
/// 스텝 대상(축 · 카메라 · 신호 …) 콤보 항목 글. 화면에는 이름과 화면 태그만 보인다(예: "카메라 이송 축 · AX-01", 사용자 지시 2026-12-03).
/// 예전 "axis-1 — 카메라 이송 축"처럼 내부 ID를 앞에 붙이지 않는다. 신호 꼬리표의 끝말(".run")은 내부 키라 장치 태그(CV-01)만 붙인다.
/// ConverterParameter="Tip"이면 도움말용으로 내부 ID를 돌려준다(지원 · 진단용, 화면 본문에는 쓰지 않는다).
/// </summary>
public sealed class SequenceTargetCaptionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not SequenceAuthoringTarget target) return string.Empty;
        if (parameter is "Tip") return target.Id;
        string name = SequenceAuthoringTargetCatalog.GetName(target);
        string tag = SequenceStepEditorItem.ScreenTag(target.DisplayTag);
        if (string.IsNullOrWhiteSpace(name)) return tag;
        return tag.Length == 0 || name.Contains(tag, StringComparison.Ordinal) ? name : $"{name} · {tag}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
