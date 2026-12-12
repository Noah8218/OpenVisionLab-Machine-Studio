using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.View.Common;

/// <summary>
/// 단추 아래에 여는 팝업을 소유 창(셸 창) 안에 둔다. WPF 기본 배치(Placement=Bottom)는 화면 밖으로 나갈 때만 밀어 넣으므로,
/// 창이 최대화가 아니면 창 오른쪽 끝 단추의 팝업이 창 밖 바탕 화면 위에 뜬다(팝업 QA P2-02, [유닛 설정]).
/// 이 배치는 팝업 오른쪽 끝을 단추 오른쪽 끝에 맞추고, 창 안쪽 여백(Margin) 안으로 좌우를 당긴다. 아래 자리가 모자라면 단추 위로 연다.
/// 계산은 창 내용(Window.Content) 좌표로 하고, 배치 콜백의 단위는 단추 크기 비율로 환산한다(창 배율 LayoutTransform · 모니터 배율이 있어도 같은 비율).
/// 창을 찾지 못하면(시험용 분리 트리 등) 오른쪽 끝 맞춤만 한다. UI 스레드에서 Popup이 열릴 때 WPF가 부른다.
/// </summary>
internal static class WindowBoundPopupPlacement
{
    private const double Margin = 8;

    /// <summary>팝업을 Placement=Custom으로 바꾸고 이 배치를 건다. target은 팝업을 여는 단추다.</summary>
    internal static void Attach(Popup popup, FrameworkElement target)
    {
        popup.Placement = PlacementMode.Custom;
        popup.PlacementTarget = target;
        popup.CustomPopupPlacementCallback = (popupSize, targetSize, _) => [new CustomPopupPlacement(Place(target, popupSize, targetSize), PopupPrimaryAxis.Horizontal)];
    }

    internal static Point Place(FrameworkElement target, Size popupSize, Size targetSize)
    {
        var rightAligned = new Point(targetSize.Width - popupSize.Width, targetSize.Height);
        if (Window.GetWindow(target)?.Content is not FrameworkElement root || root.ActualWidth <= 0 || root.ActualHeight <= 0
            || target.ActualWidth <= 0 || targetSize.Width <= 0 || !root.IsAncestorOf(target)) return rightAligned;

        Rect bounds = target.TransformToAncestor(root).TransformBounds(new Rect(target.RenderSize));
        if (bounds.Width <= 0) return rightAligned;
        double scale = targetSize.Width / bounds.Width;
        double width = popupSize.Width / scale, height = popupSize.Height / scale;

        double left = bounds.Right - width;
        left = Math.Max(Margin, Math.Min(left, root.ActualWidth - Margin - width));
        double top = bounds.Bottom;
        if (top + height > root.ActualHeight - Margin && bounds.Top - height >= Margin) top = bounds.Top - height;
        top = Math.Max(Margin, Math.Min(top, root.ActualHeight - Margin - height));
        return new Point((left - bounds.Left) * scale, (top - bounds.Top) * scale);
    }
}
