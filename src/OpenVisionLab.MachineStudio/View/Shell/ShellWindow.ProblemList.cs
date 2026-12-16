using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 시안 v24 [문제 목록]: 활동 막대의 단추와 상태 줄 "문제 n건"이 같은 팝업을 연다(S08).
/// 바깥을 누르거나 Esc를 누르면 닫히고(StaysOpen=false), 항목을 누르면 이동한 뒤 닫힌다.
/// </summary>
public partial class ShellWindow
{
    private Popup? _problemPopup;
    private DateTime _problemPopupClosedAt;

    internal bool IsProblemListOpen => _problemPopup?.IsOpen == true;

    /// <param name="anchor">누른 단추. 활동 막대면 오른쪽, 상태 줄이면 위에 연다.</param>
    internal void OpenProblemList(UIElement anchor, PlacementMode placement)
    {
        if (DataContext is not MainViewModel main) return;
        // 열린 채 같은 단추를 다시 누르면 닫는다. StaysOpen=false라 그 누름에서 팝업이 먼저 닫히므로 방금 닫힌 경우도 닫힌 채로 둔다.
        if (_problemPopup is { } existing && ReferenceEquals(existing.PlacementTarget, anchor)
            && (existing.IsOpen || DateTime.UtcNow - _problemPopupClosedAt < TimeSpan.FromMilliseconds(250)))
        {
            existing.IsOpen = false;
            return;
        }
        if (_problemPopup is null || _problemPopup.IsOpen)
        {
            CloseProblemList();
            var content = new ShellProblemListView { Focusable = true };
            KeyboardNavigation.SetTabNavigation(content, KeyboardNavigationMode.Cycle);
            _problemPopup = new Popup { StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.None, Child = content };
            _problemPopup.Closed += (_, _) => _problemPopupClosedAt = DateTime.UtcNow;
            OvlAnchoredPopup.Attach(_problemPopup);
        }
        // 행 상태(문제 있음 · 적용하면 해결 · 해결됨)는 지금 장비 속성 초안과 비교해 열 때마다 다시 만든다(E17). 팝업은 다른 곳을 누르면 닫히므로 열린 동안 초안이 바뀌지 않는다.
        main.RefreshProblemListRows();
        ((FrameworkElement)_problemPopup.Child).DataContext = main;
        _problemPopup.PlacementTarget = anchor;
        _problemPopup.Placement = placement;
        _problemPopup.IsOpen = true;
    }

    internal void CloseProblemList()
    {
        if (_problemPopup is not null) _problemPopup.IsOpen = false;
    }
}
