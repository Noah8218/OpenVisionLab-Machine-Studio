using System.Globalization;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Modules.Diagnostics.Timing;

/// <summary>
/// 시안 v26 R04: 타이밍 차트 줄 이름에 기록 태그(채널 ID · "축 ID.pos") 대신 장치 이름을 보인다. 원래 태그는 줄 도움말에 남긴다.
/// 값: [0] 줄 태그(string), [1] 차트 화면 모델. 셸 창구(IStudioHost.SignalDisplayName)가 이름을 모르면 태그를 그대로 돌려준다.
/// </summary>
public sealed class TimingTraceTagLabelConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not string tag) return string.Empty;
        return values[1] is TimingChartViewModel { Host: { } host } && host.SignalDisplayName(tag) is { } name ? name : tag;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
