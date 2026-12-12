using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 시안 모션 #40 "시간 예산 막대"(.r42-timeout-track / -fill / -estimate / -deadline)를 그린다. 스텝 경과 시간이 한도(TimeoutMs)의 몇 %인지 보여 준다.
/// 흐름: Elapsed · Limit이 바뀌면 목표 비율(Ratio)을 다시 계산하고, 표시 비율(DisplayRatio)을 Ovl.Motion.Ms110 시간 동안 선형으로 목표까지 움직인다. OnRender는 트랙 → 예상선 → 채움 → 끝 마감선 → (경보이면) 왼쪽 선 순서로 그린다.
/// 상태: Limit이 0 이하이면 높이 0으로 재고 그리지 않는다(숨김은 XAML Visibility가 맡는다). 동작 줄이기(OvlMotion.IsReduced)이거나 아직 Loaded 전이면 애니메이션 없이 즉시 대입한다. 채움 색은 비율 0.8 미만 일반, 0.8 이상 1 미만 경고, 1 이상 초과. UI 스레드 전용.
/// 연관 클래스: OvlMotion(동작 줄이기 판정), OpenVisionLab.Motion.xaml(Ovl.Motion.Ms110), SimulationObservationView(행 표시).
/// </summary>
public sealed class OvlBudgetBar : FrameworkElement
{
    private const double BarHeight = 6;
    private const double CornerRadius = 3;
    private const double WarnRatio = 0.8;
    private const double EstimateWidth = 1;
    private const double EdgeWidth = 2;

    private static readonly Brush DefaultAlarmBrush = CreateFrozen(0xC9, 0x4E, 0x59);

    public static readonly DependencyProperty ElapsedProperty = DependencyProperty.Register(
        nameof(Elapsed), typeof(double), typeof(OvlBudgetBar), new FrameworkPropertyMetadata(0d, OnBudgetChanged));
    public static readonly DependencyProperty LimitProperty = DependencyProperty.Register(
        nameof(Limit), typeof(double), typeof(OvlBudgetBar),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnBudgetChanged));
    public static readonly DependencyProperty EstimateProperty = DependencyProperty.Register(
        nameof(Estimate), typeof(double), typeof(OvlBudgetBar), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsAlarmProperty = DependencyProperty.Register(
        nameof(IsAlarm), typeof(bool), typeof(OvlBudgetBar), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = BrushProperty(nameof(TrackBrush), null);
    public static readonly DependencyProperty FillBrushProperty = BrushProperty(nameof(FillBrush), null);
    public static readonly DependencyProperty WarnBrushProperty = BrushProperty(nameof(WarnBrush), null);
    public static readonly DependencyProperty BadBrushProperty = BrushProperty(nameof(BadBrush), null);
    public static readonly DependencyProperty EstimateBrushProperty = BrushProperty(nameof(EstimateBrush), null);
    public static readonly DependencyProperty DeadlineBrushProperty = BrushProperty(nameof(DeadlineBrush), null);
    public static readonly DependencyProperty AlarmBrushProperty = BrushProperty(nameof(AlarmBrush), DefaultAlarmBrush);

    /// <summary>실제로 그리는 채움 비율(0~1). 목표 비율로 애니메이션되므로 외부에서 직접 쓰지 않는다.</summary>
    internal static readonly DependencyProperty DisplayRatioProperty = DependencyProperty.Register(
        nameof(DisplayRatio), typeof(double), typeof(OvlBudgetBar), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>스텝에서 지난 시간(초).</summary>
    public double Elapsed { get => (double)GetValue(ElapsedProperty); set => SetValue(ElapsedProperty, value); }
    /// <summary>한도(초). 0 이하이면 한도 없음이라 그리지 않는다.</summary>
    public double Limit { get => (double)GetValue(LimitProperty); set => SetValue(LimitProperty, value); }
    /// <summary>예상 완료 시간(초). NaN이면 예상선을 그리지 않는다.</summary>
    public double Estimate { get => (double)GetValue(EstimateProperty); set => SetValue(EstimateProperty, value); }
    /// <summary>true이면 왼쪽에 경보 선을 그린다.</summary>
    public bool IsAlarm { get => (bool)GetValue(IsAlarmProperty); set => SetValue(IsAlarmProperty, value); }
    public Brush? TrackBrush { get => (Brush?)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public Brush? FillBrush { get => (Brush?)GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }
    public Brush? WarnBrush { get => (Brush?)GetValue(WarnBrushProperty); set => SetValue(WarnBrushProperty, value); }
    public Brush? BadBrush { get => (Brush?)GetValue(BadBrushProperty); set => SetValue(BadBrushProperty, value); }
    public Brush? EstimateBrush { get => (Brush?)GetValue(EstimateBrushProperty); set => SetValue(EstimateBrushProperty, value); }
    public Brush? DeadlineBrush { get => (Brush?)GetValue(DeadlineBrushProperty); set => SetValue(DeadlineBrushProperty, value); }
    public Brush? AlarmBrush { get => (Brush?)GetValue(AlarmBrushProperty); set => SetValue(AlarmBrushProperty, value); }
    internal double DisplayRatio { get => (double)GetValue(DisplayRatioProperty); set => SetValue(DisplayRatioProperty, value); }

    /// <summary>경과/한도 비율을 0~1로 고정한다. 한도가 0 이하이거나 경과가 0 이하(음수 · NaN 포함)이면 0.</summary>
    internal static double Ratio(double elapsed, double limit) => limit > 0 && elapsed > 0 ? Math.Min(elapsed / limit, 1) : 0;

    /// <summary>채움 색 단계. 0 일반, 1 경고(0.8 이상), 2 초과(1 이상).</summary>
    internal static int Level(double ratio) => ratio >= 1 ? 2 : ratio >= WarnRatio ? 1 : 0;

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, Limit > 0 ? BarHeight : 0);

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        if (Limit <= 0 || width <= 0) return;
        double height = BarHeight;
        double ratio = Math.Clamp(DisplayRatio, 0, 1);

        // 모든 요소를 둥근 트랙 안으로 잘라 시안의 overflow:hidden 모서리를 맞춘다.
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height), CornerRadius, CornerRadius));
        dc.DrawRectangle(TrackBrush, null, new Rect(0, 0, width, height));

        double estimate = Estimate;
        if (!double.IsNaN(estimate) && estimate > 0)
        {
            double x = Math.Min(estimate / Limit, 1) * width;
            dc.DrawRectangle(EstimateBrush, null, new Rect(Math.Max(0, x - EstimateWidth), 0, EstimateWidth, height));
        }

        var fill = Level(ratio) switch { 2 => BadBrush, 1 => WarnBrush, _ => FillBrush };
        if (ratio > 0) dc.DrawRectangle(fill, null, new Rect(0, 0, ratio * width, height));

        dc.DrawRectangle(DeadlineBrush, null, new Rect(Math.Max(0, width - EdgeWidth), 0, Math.Min(EdgeWidth, width), height));
        if (IsAlarm) dc.DrawRectangle(AlarmBrush, null, new Rect(0, 0, Math.Min(EdgeWidth, width), height));
        dc.Pop();
    }

    private static void OnBudgetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((OvlBudgetBar)d).Retarget();

    private void Retarget()
    {
        double target = Ratio(Elapsed, Limit);
        double from = DisplayRatio;
        if (OvlMotion.IsReduced || !IsLoaded)
        {
            BeginAnimation(DisplayRatioProperty, null);
            DisplayRatio = target;
            return;
        }
        if (from == target) return;

        var duration = TryFindResource("Ovl.Motion.Ms110") is Duration found ? found : new Duration(TimeSpan.FromMilliseconds(110));
        DisplayRatio = target; // 애니메이션이 끝나거나 떼어져도 목표값에 머문다.
        BeginAnimation(DisplayRatioProperty, new DoubleAnimation(from, target, duration) { FillBehavior = FillBehavior.Stop });
    }

    private static DependencyProperty BrushProperty(string name, Brush? defaultValue) => DependencyProperty.Register(
        name, typeof(Brush), typeof(OvlBudgetBar), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));

    private static Brush CreateFrozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
