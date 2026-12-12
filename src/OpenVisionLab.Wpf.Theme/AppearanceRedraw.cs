using System.Windows;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.View.Common;

/// <summary>
/// OnRender에서 테마 색(강조색 등)을 TryFindResource로 읽어 직접 그리는 요소를, 테마 모드나 색상 팔레트가 바뀌면 다시 그리게 한다.
/// 이런 요소는 DynamicResource 참조가 없어 자원이 바뀌어도 WPF가 다시 그리지 않는다. OvlTheme.AppearanceChanged(모드 · 팔레트 변경마다 한 번)에 InvalidateVisual을 건다.
/// 정적 이벤트이므로 요소가 Loaded인 동안만 구독하고 Unloaded에서 푼다(닫힌 화면의 요소를 이벤트가 붙잡지 않게 한다). UI 스레드에서 부른다.
/// </summary>
public static class AppearanceRedraw
{
    public static void Attach(FrameworkElement element)
    {
        EventHandler handler = (_, _) => element.InvalidateVisual();
        element.Loaded += (_, _) =>
        {
            OvlTheme.AppearanceChanged -= handler;
            OvlTheme.AppearanceChanged += handler;
        };
        element.Unloaded += (_, _) => OvlTheme.AppearanceChanged -= handler;
        if (element.IsLoaded) OvlTheme.AppearanceChanged += handler;
    }
}
