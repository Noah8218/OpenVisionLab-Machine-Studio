using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 시안 `.chev .ico { transition: transform .15s }` · `.chev.collapsed .ico { transform: rotate(-90deg) }`의 펼침 화살표(아래 꺾쇠) 회전을 화면마다 Setter/DataTrigger로 따로 쓰지 않고 한 곳에서 처리하는 공용 첨부 속성 Expanded.
/// 사용: 화살표 OvlIcon 또는 그것을 감싸는 요소에 `ovl:OvlChevron.Expanded="{Binding IsExpanded}"`를 건다. 기존 RenderTransform Setter · Trigger는 지운다. true는 0도, false는 -90도이다.
/// 흐름: 값이 바뀌면 요소의 RenderTransform을 쓰기 가능한 RotateTransform으로 맞춘다(없음 · 동결 · 다른 종류이면 현재 각도로 새로 만들고 RenderTransformOrigin을 (0.5, 0.5)로 둔다). 로드 전이거나 동작 줄이기(OvlMotion.IsReduced)이면 진행 중 애니메이션을 지우고 각도를 즉시 대입한다. 그 외에는 현재 각도에서 목표 각도까지 dur-1(150ms) · ease(시안 기본 가감속)로 회전한다. 전환 중 값이 또 바뀌면 현재 각도에서 새 목표로 이어진다.
/// 상태: 요소별 값은 RotateTransform에만 둔다. UI 스레드 전용.
/// 연관 클래스: OvlMotion(IsReduced · Timing). 모션 표: motion-wpf-map.md `.chev .ico`.
/// </summary>
public static class OvlChevron
{
    public static readonly DependencyProperty ExpandedProperty = DependencyProperty.RegisterAttached(
        "Expanded", typeof(bool), typeof(OvlChevron), new PropertyMetadata(true, OnExpandedChanged));

    public static bool GetExpanded(DependencyObject element) => (bool)element.GetValue(ExpandedProperty);

    public static void SetExpanded(DependencyObject element, bool value) => element.SetValue(ExpandedProperty, value);

    private static void OnExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        var rotate = EnsureRotate(element);
        double target = (bool)e.NewValue ? 0 : -90;
        if (!element.IsLoaded || OvlMotion.IsReduced)
        {
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            rotate.Angle = target;
            return;
        }
        double from = rotate.Angle; // 진행 중이면 애니메이션이 반영된 현재 값이다.
        rotate.Angle = target; // 기본값을 먼저 목표로 바꿔 두면 애니메이션이 끝난 뒤에도 목표에 머문다.
        var (duration, spline) = OvlMotion.Timing(element, "Ovl.Duration.dur-1", "Ovl.Ease.ease", 150, new KeySpline(0.25, 0.1, 0.25, 1));
        var animation = new DoubleAnimationUsingKeyFrames { Duration = duration };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(target, KeyTime.FromPercent(1), spline));
        rotate.BeginAnimation(RotateTransform.AngleProperty, animation);
    }

    private static RotateTransform EnsureRotate(FrameworkElement element)
    {
        if (element.RenderTransform is RotateTransform { IsFrozen: false } existing) return existing;
        var rotate = new RotateTransform(element.RenderTransform is RotateTransform old ? old.Angle : 0);
        element.RenderTransform = rotate;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        return rotate;
    }
}
