using System.Windows;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>미리 보기용 고정 상태. None이면 실제 입력 상태(IsMouseOver · IsPressed · IsKeyboardFocused)만 쓴다.</summary>
public enum OvlPreviewState { None, Hover, Pressed, Focused }

/// <summary>
/// 역할: 컨트롤 모음 창과 상태 시험이 마우스 · 키보드 없이 올림 · 누름 · 포커스 모양을 가만히 보이게 하는 디버그용 첨부 속성.
/// 테마 템플릿 트리거가 IsMouseOver 등과 함께 이 값도 본다(템플릿 한 벌). 제품 화면 XAML에서는 쓰지 않는다.
/// 상태 흐름: 값을 바꾸면 해당 트리거가 켜지고, None으로 돌리면 실제 입력 상태로 돌아간다. 동작 줄이기와 무관하게 덧씌움층 전환(OvlMotion)은 평소와 같다.
/// 자동 숨김 스크롤 막대(OvlScroll.AutoHide)를 건 목록에 None이 아닌 값을 걸면 막대가 계속 보인다.
/// 연관: OpenVisionLab.Controls.Buttons.xaml · Inputs.xaml · Containers.xaml · Implicit.xaml, OvlScroll, OvlControlStateTests.
/// </summary>
public static class OvlPreview
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(OvlPreviewState), typeof(OvlPreview), new FrameworkPropertyMetadata(OvlPreviewState.None, (d, _) => OvlScroll.OnPreviewStateChanged(d)));

    public static OvlPreviewState GetState(DependencyObject element) => (OvlPreviewState)element.GetValue(StateProperty);
    public static void SetState(DependencyObject element, OvlPreviewState value) => element.SetValue(StateProperty, value);
}
