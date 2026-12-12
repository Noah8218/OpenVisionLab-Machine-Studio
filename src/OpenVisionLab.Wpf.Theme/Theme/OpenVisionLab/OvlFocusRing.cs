using System.Windows;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 키보드 포커스 고리 한 개를 그린다(포커스 표시 양식 Ovl.FocusVisual* 과 컨트롤 모음의 미리 보기 고리가 함께 쓴다).
///   고리(RingBrush, 두께 RingThickness)와 고리와 요소 사이 틈(GapBrush)을 둘 다 그린다. 룩 토큰 Ovl.Look.Focus.Offset(음수 = 바깥으로 떨어진 거리) ·
///   Ovl.Look.Focus.Thickness · Ovl.focus-ring · Ovl.focus-gap이 모양을 정한다(C: 흰 틈 1px + 진한 고리 2px, 옛 모양: 틈 없이 강조색 2px).
/// 배치: Inside가 false면 요소 바깥에(고리 바깥 가장자리가 요소에서 -Offset만큼), true면 요소 안쪽 가장자리부터 고리 · 틈 순서로 그린다
///   (세그먼트 칸 · 목록 줄처럼 이웃과 붙어 있어 바깥에 그리면 겹치는 자리).
///   곡선은 요소 반경(CornerRadius)에 같은 거리를 더하거나 빼서 요소와 같은 중심을 갖게 한다. 반경은 네 모서리 중 왼쪽 위 값을 쓴다(테마 반경은 네 모서리가 같다).
/// 클릭을 받지 않고 포커스를 받지 않는다. 자기 크기 밖에 그리므로 부모가 잘라 내지 않는 자리에 둔다.
/// </summary>
public sealed class OvlFocusRing : FrameworkElement
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(OvlFocusRing), new FrameworkPropertyMetadata(new CornerRadius(0), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(
        nameof(Offset), typeof(Thickness), typeof(OvlFocusRing), new FrameworkPropertyMetadata(new Thickness(-3), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RingThicknessProperty = DependencyProperty.Register(
        nameof(RingThickness), typeof(Thickness), typeof(OvlFocusRing), new FrameworkPropertyMetadata(new Thickness(2), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RingBrushProperty = DependencyProperty.Register(
        nameof(RingBrush), typeof(Brush), typeof(OvlFocusRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GapBrushProperty = DependencyProperty.Register(
        nameof(GapBrush), typeof(Brush), typeof(OvlFocusRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InsideProperty = DependencyProperty.Register(
        nameof(Inside), typeof(bool), typeof(OvlFocusRing), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public OvlFocusRing()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SnapsToDevicePixels = true;
    }

    public CornerRadius CornerRadius { get => (CornerRadius)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    /// <summary>고리 바깥 가장자리 위치. 음수 = 요소 바깥으로 그만큼(예: -3). 왼쪽 값을 쓴다.</summary>
    public Thickness Offset { get => (Thickness)GetValue(OffsetProperty); set => SetValue(OffsetProperty, value); }

    /// <summary>고리 두께. 왼쪽 값을 쓴다. 틈 두께 = |Offset| - 고리 두께(0보다 작으면 0).</summary>
    public Thickness RingThickness { get => (Thickness)GetValue(RingThicknessProperty); set => SetValue(RingThicknessProperty, value); }

    public Brush? RingBrush { get => (Brush?)GetValue(RingBrushProperty); set => SetValue(RingBrushProperty, value); }

    public Brush? GapBrush { get => (Brush?)GetValue(GapBrushProperty); set => SetValue(GapBrushProperty, value); }

    public bool Inside { get => (bool)GetValue(InsideProperty); set => SetValue(InsideProperty, value); }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(RenderSize);
        if (bounds.IsEmpty) return;
        var radius = CornerRadius.TopLeft;
        var ring = Math.Max(0, RingThickness.Left);
        var distance = Math.Max(0, -Offset.Left);
        var gap = Math.Max(0, distance - ring);
        if (Inside)
        {
            Stroke(drawingContext, RingBrush, ring, bounds, -ring / 2, radius);
            Stroke(drawingContext, GapBrush, gap, bounds, -(ring + gap / 2), radius);
        }
        else
        {
            Stroke(drawingContext, RingBrush, ring, bounds, distance - ring / 2, radius);
            Stroke(drawingContext, GapBrush, gap, bounds, gap / 2, radius);
        }
    }

    // 가운데 선이 요소 가장자리에서 grow만큼(음수면 안쪽) 떨어진 둥근 네모를 두께 thickness로 그린다. 곡선 반경도 같은 만큼 늘어 요소와 같은 중심이다.
    private static void Stroke(DrawingContext context, Brush? brush, double thickness, Rect bounds, double grow, double radius)
    {
        if (brush is null || thickness <= 0) return;
        if (brush is SolidColorBrush { Color.A: 0 }) return;
        var rect = bounds;
        rect.Inflate(grow, grow);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var r = Math.Max(0, radius + grow);
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        context.DrawRoundedRectangle(null, pen, rect, r, r);
    }
}
