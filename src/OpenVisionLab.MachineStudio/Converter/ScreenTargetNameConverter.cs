using System.Globalization;
using System.Windows.Data;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Converter;

/// <summary>
/// 역할: 장치 · 채널 · 축 · 유닛 같은 대상 ID를 화면 이름(<see cref="ScreenNames.Target"/>)으로 보인다. 값 = [대상 ID, MainViewModel(칸의 DataContext)].
/// 대상 ID는 화면 글에 쓰지 않고(사용자 지시 2026-12-03) 같은 칸의 ToolTip에만 둔다. ID가 비면 ConverterParameter(없으면 "—")를 돌려준다.
/// 한계: 대상 ID나 DataContext가 바뀔 때만 다시 계산한다. 같은 대상의 이름만 바꾸면 다음 재계산 전까지 옛 이름이 보인다.
/// </summary>
public sealed class ScreenTargetNameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var id = values.Length > 0 ? values[0] as string : null;
        if (string.IsNullOrWhiteSpace(id)) return parameter as string ?? "—";
        var project = values.Length > 1 && values[1] is MainViewModel main ? main.CurrentProject : null;
        return ScreenNames.Target(project, id);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
