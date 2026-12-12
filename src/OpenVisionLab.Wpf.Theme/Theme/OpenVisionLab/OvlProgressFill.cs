using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 시안 모션 #41 ".r47-progress-fill"을 그린다. 레인 보드 스텝 줄 뒤에 진행 비율만큼 왼쪽부터 채워지는 반투명 사각형이다.
/// 흐름: Ratio(목표 0~1)가 바뀌면 표시 비율(DisplayRatio)을 Ovl.Motion.Ms100 시간 동안 선형으로 목표까지 움직인다. OnRender는 요소 전체 높이로 폭 = DisplayRatio × ActualWidth 사각형을 FillBrush로 그린다.
/// 상태: 동작 줄이기(OvlMotion.IsReduced)이거나 아직 Loaded 전이면 애니메이션 없이 즉시 대입한다. 0 미만 · NaN은 0, 1 초과는 1로 고정한다. 히트 테스트는 XAML에서 끈다. UI 스레드 전용.
/// 연관 클래스: OvlMotion(동작 줄이기 판정), OpenVisionLab.Motion.xaml(Ovl.Motion.Ms100), OvlBudgetBar(같은 방식의 애니메이션 컨트롤), SequenceLaneBoardView(스텝 줄 배경).
/// </summary>
public sealed class OvlProgressFill : FrameworkElement
{
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio), typeof(double), typeof(OvlProgressFill), new FrameworkPropertyMetadata(0d, OnRatioChanged));
    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush), typeof(Brush), typeof(OvlProgressFill), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>실제로 그리는 채움 비율(0~1). 목표 비율로 애니메이션되므로 외부에서 직접 쓰지 않는다.</summary>
    internal static readonly DependencyProperty DisplayRatioProperty = DependencyProperty.Register(
        nameof(DisplayRatio), typeof(double), typeof(OvlProgressFill), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>목표 진행 비율(0~1).</summary>
    public double Ratio { get => (double)GetValue(RatioProperty); set => SetValue(RatioProperty, value); }
    public Brush? FillBrush { get => (Brush?)GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }
    internal double DisplayRatio { get => (double)GetValue(DisplayRatioProperty); set => SetValue(DisplayRatioProperty, value); }

    /// <summary>비율을 0~1로 고정한다. NaN · 음수는 0, 1 초과는 1.</summary>
    public static double Clamp(double ratio) => double.IsNaN(ratio) || ratio < 0 ? 0 : ratio > 1 ? 1 : ratio;

    protected override void OnRender(DrawingContext dc)
    {
        double ratio = Clamp(DisplayRatio);
        if (ratio <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        dc.DrawRectangle(FillBrush, null, new Rect(0, 0, ratio * ActualWidth, ActualHeight));
    }

    private static void OnRatioChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((OvlProgressFill)d).Retarget();

    private void Retarget()
    {
        double target = Clamp(Ratio);
        double from = DisplayRatio;
        if (OvlMotion.IsReduced || !IsLoaded)
        {
            BeginAnimation(DisplayRatioProperty, null);
            DisplayRatio = target;
            return;
        }
        if (from == target) return;

        var duration = TryFindResource("Ovl.Motion.Ms100") is Duration found ? found : new Duration(TimeSpan.FromMilliseconds(100));
        DisplayRatio = target; // 애니메이션이 끝나거나 떼어져도 목표값에 머문다.
        BeginAnimation(DisplayRatioProperty, new DoubleAnimation(from, target, duration) { FillBehavior = FillBehavior.Stop });
    }
}
