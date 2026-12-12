using System.Windows;
using System.Windows.Media;

namespace OpenVisionLab.Wpf.Docking;

/// <summary>
/// AvalonDock 칸(<c>LayoutContent.Content</c>)에 들어가는 빈 자리. 칸 뷰는 이 자리의 시각 자식으로만 붙고,
/// 논리 부모는 <see cref="DockWorkspaceHost"/>로 고정된다.
/// </summary>
/// <remarks>
/// 작업 탭을 바꿀 때 AvalonDock은 배치를 새로 대입하면서 칸 내용의 논리 부모를 떼고 붙인다. 내용이 무거운 뷰이면
/// WPF가 그때마다 하위 요소 전체의 상속 값 · 스타일 · 자원 참조를 다시 계산해 한 번에 100 ms대가 든다(2026-12-05 측정).
/// 그래서 배치에는 비어 있는 이 자리만 넣고(옮겨도 하위 요소가 없어 싸다), 배치를 대입한 뒤에 뷰를 시각적으로 붙인다.
/// 뷰를 붙인 채로 이 자리의 논리 부모가 바뀌면 WPF가 시각 자식인 뷰까지 따라 내려가 같은 비용이 다시 든다.
/// 그래서 호스트는 배치를 바꾸기 전에 반드시 <see cref="Detach"/>를 먼저 부른다.
/// </remarks>
public sealed class DockPaneSlot : FrameworkElement
{
    private UIElement? _child;

    internal DockPaneSlot(UIElement view) => View = view;

    /// <summary>이 자리에 붙는 칸 뷰(<see cref="DockPane.Content"/>).</summary>
    public UIElement View { get; }

    internal bool IsAttached => _child is not null;

    /// <summary>뷰를 이 자리의 시각 자식으로 붙인다. 다른 자리에 붙어 있으면 먼저 그 자리에서 뗀다.</summary>
    internal void Attach()
    {
        if (_child is not null) return;
        if (VisualTreeHelper.GetParent(View) is DockPaneSlot other) other.Detach();
        // 다른 시각 부모(예: 미리보기로 옮긴 경우)가 있으면 그 자리를 빼앗지 않는다.
        if (VisualTreeHelper.GetParent(View) is not null) return;
        _child = View;
        AddVisualChild(View);
        InvalidateMeasure();
    }

    internal void Detach()
    {
        if (_child is null) return;
        var child = _child;
        _child = null;
        RemoveVisualChild(child);
        InvalidateMeasure();
    }

    protected override int VisualChildrenCount => _child is null ? 0 : 1;

    protected override Visual GetVisualChild(int index) =>
        index == 0 && _child is not null ? _child : throw new ArgumentOutOfRangeException(nameof(index));

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_child is null) return default;
        _child.Measure(availableSize);
        return _child.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _child?.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
