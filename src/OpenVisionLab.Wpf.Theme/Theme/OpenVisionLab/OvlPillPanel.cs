using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 시안 모션 #53 "r47Pills"(.r47-pill-indicator)를 그리는 WrapPanel. 칸 버튼(ToggleButton · RadioButton) 중 선택된 칸 뒤에 알약을 깔고, 선택이 바뀌면 이전 칸 위치 · 너비에서 새 칸으로 200ms(Ovl.Ease.r42-smooth)로 미끄러뜨린다.
/// 흐름: 자식의 Checked(버블) → 선택 칸 경계(오프셋 + RenderSize)를 목표로 잡고 DisplayX · DisplayWidth를 목표까지 애니메이션한다. ArrangeOverride 끝에서도 목표를 다시 잡는다(레이아웃 변경). OnRender는 자식보다 먼저 호출되므로 알약이 칸 버튼 뒤에 그려진다.
/// 상태: 선택 칸이 없거나 아직 배치 전(크기 0)이면 알약을 그리지 않는다. 처음 배치 · Loaded 전 · 레이아웃 변경(진행 중 애니메이션이 없을 때) · OvlMotion.IsReduced이면 애니메이션 없이 즉시 맞춘다. 진행 중에 레이아웃이 바뀌면 현재 위치에서 새 목표로 다시 이동한다. Unloaded에서 애니메이션을 멈추고 목표에 맞춘다. UI 스레드 전용.
/// 연관 클래스: OvlMotion(IsReduced), OpenVisionLab.Motion.xaml(Ovl.Motion.Ms200), OpenVisionLab.Metrics.xaml(Ovl.Ease.r42-smooth), 시안 칸 버튼 스타일.
/// 주의: 시안 `[data-r47-pill=yes]>button:selected{background:transparent}`이므로, 선택 칸 버튼의 배경은 투명이어야 알약이 보인다. 이는 사용하는 쪽 스타일 책임이다.
/// </summary>
public sealed class OvlPillPanel : WrapPanel
{
    private const double CornerRadius = 6;

    // 시안 .r47-pill-indicator의 테두리색. 토큰이 없어 여기에 상수로 둔다.
    private static readonly Brush DefaultStroke = CreateFrozen(0xB1, 0xD3, 0xCA);

    /// <summary>알약 바탕. null이면 Ovl.panel2 자원을 쓴다.</summary>
    public static readonly DependencyProperty PillFillProperty = DependencyProperty.Register(
        nameof(PillFill), typeof(Brush), typeof(OvlPillPanel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>알약 테두리(1px). null이면 시안 값 #B1D3CA를 쓴다.</summary>
    public static readonly DependencyProperty PillStrokeProperty = DependencyProperty.Register(
        nameof(PillStroke), typeof(Brush), typeof(OvlPillPanel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>실제로 그리는 알약의 X. 목표 X로 애니메이션되므로 외부에서 직접 쓰지 않는다.</summary>
    internal static readonly DependencyProperty DisplayXProperty = DependencyProperty.Register(
        nameof(DisplayX), typeof(double), typeof(OvlPillPanel), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>실제로 그리는 알약의 너비. 목표 너비로 애니메이션되므로 외부에서 직접 쓰지 않는다.</summary>
    internal static readonly DependencyProperty DisplayWidthProperty = DependencyProperty.Register(
        nameof(DisplayWidth), typeof(double), typeof(OvlPillPanel), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    private Rect _target = Rect.Empty;
    private AnimationTimeline? _running; // 진행 중 너비 애니메이션. Completed가 현재 것인지 판별하는 데 쓴다.

    public OvlPillPanel()
    {
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => Retarget(true)));
        Unloaded += (_, _) => { if (!_target.IsEmpty) Snap(_target); };
    }

    public Brush? PillFill { get => (Brush?)GetValue(PillFillProperty); set => SetValue(PillFillProperty, value); }
    public Brush? PillStroke { get => (Brush?)GetValue(PillStrokeProperty); set => SetValue(PillStrokeProperty, value); }
    internal double DisplayX { get => (double)GetValue(DisplayXProperty); set => SetValue(DisplayXProperty, value); }
    internal double DisplayWidth { get => (double)GetValue(DisplayWidthProperty); set => SetValue(DisplayWidthProperty, value); }

    /// <summary>지금 표시 중인 알약 사각형(패널 좌표). 선택 칸이 없으면 Rect.Empty.</summary>
    public Rect PillBounds => _target.IsEmpty ? Rect.Empty : new Rect(DisplayX, _target.Y, DisplayWidth, _target.Height);

    /// <summary>선택 칸의 경계(패널 좌표). 선택 칸이 없거나 배치 전이면 Rect.Empty.</summary>
    public Rect TargetBounds => _target;

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        Retarget(false);
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var bounds = PillBounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return;

        // 테두리 1px을 칸 안쪽에 맞추려고 반 픽셀 안으로 그린다.
        var rect = new Rect(bounds.X + 0.5, bounds.Y + 0.5, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1));
        var fill = PillFill ?? TryFindResource("Ovl.panel2") as Brush;
        dc.DrawRoundedRectangle(fill, new Pen(PillStroke ?? DefaultStroke, 1), rect, CornerRadius, CornerRadius);
    }

    private Rect FindTarget()
    {
        foreach (UIElement child in InternalChildren)
        {
            if (child is not ToggleButton { IsChecked: true } button) continue;
            var offset = VisualTreeHelper.GetOffset(button);
            var size = button.RenderSize;
            return size.Width > 0 && size.Height > 0 ? new Rect(offset.X, offset.Y, size.Width, size.Height) : Rect.Empty;
        }
        return Rect.Empty;
    }

    // animate는 선택 변경(Checked)에서만 true다. 레이아웃 변경은 진행 중 애니메이션이 있을 때만 새 목표로 이어 간다.
    private void Retarget(bool animate)
    {
        var target = FindTarget();
        if (target == _target) return;
        var previous = _target;
        _target = target;

        bool slide = !target.IsEmpty && !previous.IsEmpty && IsLoaded && !OvlMotion.IsReduced && (animate || _running != null);
        if (slide) Slide(target);
        else Snap(target);
    }

    private void Snap(Rect target)
    {
        _running = null;
        BeginAnimation(DisplayXProperty, null);
        BeginAnimation(DisplayWidthProperty, null);
        if (!target.IsEmpty)
        {
            DisplayX = target.X;
            DisplayWidth = target.Width;
        }
        InvalidateVisual(); // Y · Height는 DP가 아니라 목표값을 그대로 쓰므로 직접 다시 그린다.
    }

    private void Slide(Rect target)
    {
        double fromX = DisplayX, fromWidth = DisplayWidth; // 진행 중이면 애니메이션이 반영된 현재 값이다.
        DisplayX = target.X; // 애니메이션이 끝나거나 떼어져도 목표값에 머문다.
        DisplayWidth = target.Width;
        var x = CreateAnimation(fromX, target.X);
        var width = CreateAnimation(fromWidth, target.Width);
        _running = width;
        width.Completed += (_, _) => { if (ReferenceEquals(_running, width)) _running = null; };
        BeginAnimation(DisplayXProperty, x);
        BeginAnimation(DisplayWidthProperty, width);
        InvalidateVisual();
    }

    private DoubleAnimationUsingKeyFrames CreateAnimation(double from, double to)
    {
        var duration = TryFindResource("Ovl.Motion.Ms200") is Duration found ? found : new Duration(TimeSpan.FromMilliseconds(200));
        var spline = TryFindResource("Ovl.Ease.r42-smooth") as KeySpline ?? new KeySpline(0.22, 1, 0.36, 1);
        var animation = new DoubleAnimationUsingKeyFrames { Duration = duration, FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), spline));
        return animation;
    }

    private static Brush CreateFrozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
