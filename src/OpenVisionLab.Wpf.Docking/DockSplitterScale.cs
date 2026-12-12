using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AvalonDock;
using AvalonDock.Controls;
using AvalonDock.Layout;

namespace OpenVisionLab.Wpf.Docking;

/// <summary>
/// 역할: 조상에 배율(LayoutTransform)이 걸린 DockingManager에서 AvalonDock 4.74.1의 칸 경계 끌기가 커서와 어긋나지 않게 한다.
/// AvalonDock(LayoutGridControl)은 미리 보기 막대 자리와 끈 양을 화면 DIP, 곧 조상 배율이 이미 곱해진 값으로 계산한다.
/// - 미리 보기 창: 끌기를 시작하면 소유 창 없는 <see cref="Window"/>를 띄우고 내용 Canvas에 막대(Border) 하나를 둔다. 앱이 이 창을 대화상자처럼
///   다시 키우면 막대 자리가 배율만큼 한 번 더 곱해져 커서에서 밀린다(2026-12-05 사용자 재현: 1.15 배율에서 약 80 px). 앱은 <see cref="IsResizePreviewWindow"/>로 이 창을 가려낸다.
/// - 놓을 때: AvalonDock은 끈 양(배율이 곱해진 값)을 픽셀 길이(DockWidth · DockHeight, 배율 전 값)에 그대로 더해 칸이 배율만큼 더 움직인다.
///   비율(Star) 길이는 바뀌기 전후를 같은 단위의 크기 비로 계산해 맞다. 그래서 끌기를 시작할 때 같은 격자 칸들의 길이를 기억해 두고,
///   DragCompleted가 DockingManager까지 올라왔을 때(AvalonDock이 경계에서 길이를 바꾼 뒤) 바뀐 픽셀 길이의 변화량만 배율로 나눈다.
/// 상태: 끌기 하나 동안 시작 길이와 배율을 경계(<see cref="LayoutGridResizerControl"/>)의 첨부 값에 두고 놓을 때 지운다. 배율이 1이면 기억하지 않는다.
/// 범위: DockingManager 시각 트리 안의 경계만 본다. 떠 있는 창과 자동 숨김 칸은 별도 창이라 셸 배율을 받지 않는다.
/// </summary>
public static class DockSplitterScale
{
    private static readonly DependencyProperty DragStartProperty = DependencyProperty.RegisterAttached(
        "DragStart", typeof(DragStart), typeof(DockSplitterScale));

    private sealed record DragStart(double ScaleX, double ScaleY, PaneLength[] Lengths);

    // 칸 길이의 공통 인터페이스(ILayoutPositionableElement)는 AvalonDock 내부 형식이다. 칸 모델 형식(LayoutPanel · LayoutAnchorablePaneGroup ·
    // LayoutAnchorablePane · LayoutDocumentPaneGroup · LayoutDocumentPane)은 모두 같은 이름의 공개 속성 DockWidth · DockHeight를 가진다.
    private readonly record struct PaneLength(object Model, PropertyInfo WidthProperty, PropertyInfo HeightProperty, GridLength Width, GridLength Height);

    /// <summary>
    /// AvalonDock 칸 경계 미리 보기 창인지 본다(LayoutGridControl.ShowResizerOverlayWindow: 파생 형식이 아닌 Window, 소유 창 없음, 내용은 Border 하나를 담은 Canvas).
    /// 이 창 안의 좌표는 이미 화면 DIP라 배율을 걸지 않는다.
    /// </summary>
    public static bool IsResizePreviewWindow(Window window) =>
        window.GetType() == typeof(Window) && window.Owner is null && window.Content is Canvas { Children.Count: 1 } canvas && canvas.Children[0] is Border;

    internal static void Attach(DockingManager manager)
    {
        // 경계의 Drag 이벤트는 올라가는(Bubble) 이벤트다. 경계에 붙은 AvalonDock 처리기가 먼저 돌고 여기는 그 뒤에 받는다.
        manager.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnDragStarted), handledEventsToo: true);
        manager.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnDragCompleted), handledEventsToo: true);
    }

    private static void OnDragStarted(object sender, DragStartedEventArgs e)
    {
        if (e.OriginalSource is not LayoutGridResizerControl splitter) return;
        splitter.ClearValue(DragStartProperty);
        if (VisualTreeHelper.GetParent(splitter) is not Panel grid || PresentationSource.FromVisual(grid)?.RootVisual is not Visual root) return;
        // AvalonDock이 끈 양을 구할 때와 같은 변환(격자 → 창 루트)으로 배율을 잰다.
        var toRoot = grid.TransformToAncestor(root);
        var unit = toRoot.Transform(new Point(1, 1)) - toRoot.Transform(new Point(0, 0));
        if ((Math.Abs(unit.X - 1) < 0.001 && Math.Abs(unit.Y - 1) < 0.001) || unit.X <= 0 || unit.Y <= 0) return;
        var lengths = new List<PaneLength>();
        foreach (var model in grid.Children.OfType<ILayoutControl>().Select(child => (object?)child.Model).OfType<object>())
        {
            var type = model.GetType();
            if (type.GetProperty("DockWidth", typeof(GridLength)) is { CanWrite: true } width && type.GetProperty("DockHeight", typeof(GridLength)) is { CanWrite: true } height)
                lengths.Add(new PaneLength(model, width, height, (GridLength)width.GetValue(model)!, (GridLength)height.GetValue(model)!));
        }
        splitter.SetValue(DragStartProperty, new DragStart(unit.X, unit.Y, lengths.ToArray()));
    }

    private static void OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.OriginalSource is not LayoutGridResizerControl splitter || splitter.GetValue(DragStartProperty) is not DragStart start) return;
        splitter.ClearValue(DragStartProperty);
        foreach (var length in start.Lengths)
        {
            if (Corrected(length.Width, (GridLength)length.WidthProperty.GetValue(length.Model)!, start.ScaleX) is { } width) length.WidthProperty.SetValue(length.Model, width);
            if (Corrected(length.Height, (GridLength)length.HeightProperty.GetValue(length.Model)!, start.ScaleY) is { } height) length.HeightProperty.SetValue(length.Model, height);
        }
    }

    /// <summary>
    /// AvalonDock이 픽셀 길이로 바꾼 값을 배율 전 단위로 되돌린다. 픽셀에서 픽셀로 바뀌면 변화량만 나누고,
    /// 자동(Auto)에서 픽셀로 바뀌면 AvalonDock이 배율이 곱해진 실제 크기에서 시작했으므로 값 전체를 나눈다. 비율 길이와 바뀌지 않은 길이는 그대로 둔다.
    /// 저장 배치에 나눗셈 오차(720.0000000000001)가 남지 않게 0.01 DIP로 반올림한다.
    /// </summary>
    private static GridLength? Corrected(GridLength before, GridLength after, double scale)
    {
        if (!after.IsAbsolute || after == before) return null;
        double value = before.IsAbsolute ? before.Value + (after.Value - before.Value) / scale : after.Value / scale;
        return new GridLength(Math.Round(Math.Max(0, value), 2), GridUnitType.Pixel);
    }
}
