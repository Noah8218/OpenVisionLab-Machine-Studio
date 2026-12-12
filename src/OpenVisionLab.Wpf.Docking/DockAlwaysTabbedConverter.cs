using System.Globalization;
using System.Windows.Data;

namespace OpenVisionLab.Wpf.Docking;

/// <summary>
/// 칸 하나뿐인 묶음도 탭 줄을 보일지 정한다. 기본(다른 단계)은 탭 줄을 숨기고 6px 손잡이만 둔다.
/// 2. 시퀀스 편집(시안 v24)은 3D · 장치별 트랙처럼 혼자인 칸도 탭이 끌어 옮기는 손잡이라 늘 보인다.
/// 판정은 칸 ID(ContentId)로 하므로 사용자가 끌어 새 묶음을 만들어도 그대로 적용된다.
/// </summary>
public sealed class DockAlwaysTabbedConverter : IValueConverter
{
    public static readonly DockAlwaysTabbedConverter Instance = new();

    /// <summary>탭 줄을 늘 보일 칸 ID 판정. 호스트를 쓰는 앱이 정한다(없으면 모두 거짓).</summary>
    public static Func<string, bool>? IsAlwaysTabbed { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string id && IsAlwaysTabbed?.Invoke(id) == true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
