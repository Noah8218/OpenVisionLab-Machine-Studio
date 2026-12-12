using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 셸 공용 알림(토스트) 자리 규칙. 기본 자리는 시안대로 아래 가운데(아래 여백 34)다.
/// 그 자리에 보이는 단추(적용 줄의 [변경 취소] · [변경 적용], 아래 칸 탭, 시퀀스 아래 줄 단추 등)가 있으면 그 단추 위로 알림을 올린다.
/// 역할 실습 R1(트레이 · 렌즈)에서 장치를 넣은 직후 알림이 1. 장비 배치 속성 열의 적용 줄을 덮어 눌러야 하는 단추가 보이지 않았다.
/// 화면마다 여백을 따로 두지 않고, 알림이 떠 있는 동안 셸이 실제로 보이는 단추 위치를 읽어 정한다.
/// 알림이 떠 있는 동안 적용 줄이 새로 나타나는 경우(알림 뒤 값을 고침)도 있어 300 ms마다 다시 본다. 알림이 없으면 타이머를 멈춘다.
/// </summary>
public partial class ShellWindow
{
    private const double ToastBaseBottom = 34;
    private const double ToastObstacleGap = 8;
    private DispatcherTimer? _toastPlacementTimer;

    private void InitializeToastPlacement()
    {
        ShellToast.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                // 처음 보일 때는 크기가 정해진 뒤(Loaded 차례) 바로 자리를 정해, 기본 자리에 한 번 그려졌다가 옮겨지지 않게 한다.
                Dispatcher.BeginInvoke(PlaceToastClearOfButtons, DispatcherPriority.Loaded);
                _toastPlacementTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => PlaceToastClearOfButtons(), Dispatcher);
                _toastPlacementTimer.Start();
            }
            else
            {
                _toastPlacementTimer?.Stop();
                ShellToast.Margin = new Thickness(0, 0, 0, ToastBaseBottom);
            }
        };
        ShellToast.SizeChanged += (_, _) => { if (ShellToast.IsVisible) PlaceToastClearOfButtons(); };
    }

    /// <summary>
    /// 알림 아래 여백을 정한다. 기본 자리에서 겹치는 단추가 있으면 그 단추 윗변 위(간격 8)로 올리고, 올린 자리에서 또 겹치면 다시 올린다.
    /// 셸 높이의 60%를 넘게 올려야 하면 더 올리지 않고 마지막으로 정한 자리에 둔다(본문 가운데를 덮지 않게).
    /// </summary>
    internal void PlaceToastClearOfButtons()
    {
        if (!ShellToast.IsVisible || VisualTreeHelper.GetParent(ShellToast) is not FrameworkElement host || host.ActualHeight <= 0) return;
        double width = ShellToast.ActualWidth, height = ShellToast.ActualHeight;
        if (width <= 0 || height <= 0) return;
        var buttons = new List<Rect>();
        CollectToastObstacles(host, host, new Rect(host.RenderSize), buttons);
        double left = (host.ActualWidth - width) / 2;
        double bottom = ToastBaseBottom;
        for (int pass = 0; pass < 6; pass++)
        {
            var toast = new Rect(left, host.ActualHeight - bottom - height, width, height);
            var hit = buttons.Where(button => button.IntersectsWith(toast)).ToList();
            if (hit.Count == 0) break;
            double next = host.ActualHeight - hit.Min(button => button.Top) + ToastObstacleGap;
            if (next + height > host.ActualHeight * 0.6 || next <= bottom) break;
            bottom = next;
        }
        if (Math.Abs(ShellToast.Margin.Bottom - bottom) > 0.5) ShellToast.Margin = new Thickness(0, 0, 0, bottom);
    }

    // 보이는 단추의 화면 사각형(알림 부모 좌표)을 모은다. 알림 자신 · 숨은 칸은 건너뛰고, 스크롤 · 잘림 영역 밖으로 나간 부분은 잘라 낸다.
    private void CollectToastObstacles(Visual node, FrameworkElement host, Rect clip, List<Rect> found)
    {
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int index = 0; index < count; index++)
        {
            if (VisualTreeHelper.GetChild(node, index) is not FrameworkElement child || ReferenceEquals(child, ShellToast)
                || !child.IsVisible || child.Opacity <= 0) continue;
            var childClip = clip;
            if (child is ButtonBase || child.ClipToBounds || child is ScrollContentPresenter)
            {
                Rect bounds;
                try { bounds = child.TransformToAncestor(host).TransformBounds(new Rect(child.RenderSize)); }
                catch (InvalidOperationException) { continue; }
                if (child is ButtonBase { IsHitTestVisible: true })
                {
                    bounds.Intersect(clip);
                    if (!bounds.IsEmpty && bounds.Width > 2 && bounds.Height > 2) found.Add(bounds);
                    continue;
                }
                if (child is not ButtonBase) childClip.Intersect(bounds);
                if (childClip.IsEmpty) continue;
            }
            CollectToastObstacles(child, host, childClip, found);
        }
    }
}
