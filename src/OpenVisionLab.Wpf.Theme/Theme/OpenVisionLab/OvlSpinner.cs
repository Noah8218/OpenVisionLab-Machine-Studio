using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 시안 `.r55-spin`(검증 전체 실행 카드에서 현재 항목 앞에 도는 고리). 10x10 고리를 Ovl.line2 2px로 그리고 위쪽 1/4만 Ovl.accent로 그린 뒤 Ovl.Motion.r55sp(1s linear 무한)로 돌린다.
/// 흐름: Loaded · 보이게 됨 → 회전 시작, Unloaded · 숨겨짐 → 회전을 멈추고 0도로 돌린다. 동작 줄이기(OvlMotion.IsReduced)이면 돌리지 않는다(시안 reduce 규칙 `animation:none`).
/// 상태: 진행 중 Storyboard 하나만 둔다. 회전은 자기 RotateTransform에만 걸어 OvlMotion 변환 묶음(Scale · Translate)과 섞이지 않는다. UI 스레드 전용.
/// 연관 클래스: OvlMotion(IsReduced), OpenVisionLab.Motion.xaml(Ovl.Motion.r55sp), VerificationExplorerView(검증 실행 중 카드).
/// </summary>
public sealed class OvlSpinner : FrameworkElement
{
    private const double Side = 10;
    private const double Stroke = 2;

    /// <summary>고리 바탕색. 기본은 Ovl.line2 자원(시안 border 2px var(--line2)).</summary>
    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(OvlSpinner), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>위쪽 호 색. 기본은 Ovl.accent 자원(시안 border-top-color var(--accent)).</summary>
    public static readonly DependencyProperty ArcBrushProperty = DependencyProperty.Register(
        nameof(ArcBrush), typeof(Brush), typeof(OvlSpinner), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly RotateTransform _rotate = new();
    private Storyboard? _running;

    public OvlSpinner()
    {
        SetResourceReference(TrackBrushProperty, "Ovl.line2");
        SetResourceReference(ArcBrushProperty, "Ovl.accent");
        RenderTransform = _rotate;
        RenderTransformOrigin = new Point(0.5, 0.5);
        Focusable = false;
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            // 실행 중 동작 줄이기 전환을 받는다. 구독은 Loaded에서 걸고 Unloaded에서 풀어 컨트롤이 쌓이지 않게 한다.
            OvlMotion.PreferenceChanged -= OnPreferenceChanged;
            OvlMotion.PreferenceChanged += OnPreferenceChanged;
            Update();
        };
        Unloaded += (_, _) =>
        {
            OvlMotion.PreferenceChanged -= OnPreferenceChanged;
            Halt();
        };
        IsVisibleChanged += (_, _) => Update();
    }

    public Brush? TrackBrush { get => (Brush?)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public Brush? ArcBrush { get => (Brush?)GetValue(ArcBrushProperty); set => SetValue(ArcBrushProperty, value); }

    /// <summary>지금 회전 Storyboard가 돌고 있는지. 시험이 움직임 연결 · 동작 줄이기 정지를 판정하는 지점이다.</summary>
    public bool IsSpinning => _running != null;

    protected override Size MeasureOverride(Size availableSize) => new(Math.Min(Side, availableSize.Width), Math.Min(Side, availableSize.Height));

    protected override void OnRender(DrawingContext dc)
    {
        double side = Math.Min(RenderSize.Width, RenderSize.Height);
        if (side <= Stroke) return;
        // 테두리 2px이 상자 안쪽에 들어오도록 선 중심 반지름을 (한 변 - 선 굵기)/2로 잡는다(시안 box-sizing:border-box).
        double radius = (side - Stroke) / 2;
        var center = new Point(RenderSize.Width / 2, RenderSize.Height / 2);
        dc.DrawEllipse(null, new Pen(TrackBrush, Stroke), center, radius, radius);
        // CSS 원의 border-top은 대각선 모서리 사이(-135도 ~ -45도) 호다.
        double d = radius * Math.Sqrt(0.5);
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(new Point(center.X - d, center.Y - d), false, false);
            g.ArcTo(new Point(center.X + d, center.Y - d), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        dc.DrawGeometry(null, new Pen(ArcBrush, Stroke), arc);
    }

    // 설정 알림 스레드가 UI 스레드가 아닐 수 있어 Dispatcher로 넘긴다.
    private void OnPreferenceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) Update();
        else _ = Dispatcher.InvokeAsync(Update);
    }

    private void Update()
    {
        if (!IsLoaded || !IsVisible || OvlMotion.IsReduced)
        {
            Halt();
            return;
        }
        if (_running != null || TryFindResource("Ovl.Motion.r55sp") is not Storyboard template) return;
        _running = template.Clone();
        _running.Begin(this, HandoffBehavior.SnapshotAndReplace, true);
    }

    private void Halt()
    {
        if (_running is not { } running) return;
        _running = null;
        running.Stop(this);
        running.Remove(this);
        _rotate.Angle = 0;
    }
}
