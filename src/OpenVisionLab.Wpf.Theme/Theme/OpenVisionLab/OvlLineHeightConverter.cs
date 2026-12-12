using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 글자 크기마다 시안 글자 상자 높이에 맞는 WPF 절대 LineHeight(DIP)를 돌려준다. 전역 TextBlock 스타일이 FontSize에 바인딩하고 LineStackingStrategy=BlockLineHeight와 함께 쓴다.
/// 상태: 없음(순수 변환). 연관: OpenVisionMachineTheme.xaml 암시적 TextBlock 스타일.
/// 근거: 시안 글자 상자(span 등) 높이는 line-height 1.5가 아니라 글자 크기별로 다르다(spec\screens · 03 · 13 dom.json). 셸 배율 1.15(1920 폭)에서 덤프 높이 = LineHeight × 1.15이므로 LineHeight = 시안 높이 ÷ 1.15.
/// 표(글자 크기 → 시안 높이 px → LineHeight): 10→16→13.9, 10.5→18→15.7, 11→18→15.7, 11.5→19→16.5, 12→19→16.5, 12.5→22→19.1, 13→21→18.3, 14→24→20.9, 15→23→20.0, 20→35→30.4, 29→43→37.4. 표 밖 크기는 FontSize × 1.4.
/// </summary>
internal sealed class OvlLineHeightConverter : IValueConverter
{
    private const double SianScale = 1.15;
    private const double FallbackRatio = 1.4;

    // 글자 크기(px) → 시안 글자 상자 높이(px). 같은 크기에서 두 값이 나온 경우(11: 17 · 19, 13: 20 · 22)는 둘 다 ±1px에 들어오는 가운데 값.
    private static readonly Dictionary<double, double> SianBoxHeights = new()
    {
        [10] = 16, [10.5] = 18, [11] = 18, [11.5] = 19, [12] = 19, [12.5] = 22,
        [13] = 21, [14] = 24, [15] = 23, [20] = 35, [29] = 43,
    };

    public static double GetLineHeight(double fontSize) =>
        fontSize <= 0 ? double.NaN
        : SianBoxHeights.TryGetValue(fontSize, out double height) ? height / SianScale
        : fontSize * FallbackRatio;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double size ? GetLineHeight(size) : double.NaN;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
