using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.View.Shell;

public partial class GlobalCommandBarView : UserControl
{
    public static readonly DependencyProperty IsSpeedInPopupProperty = DependencyProperty.Register(nameof(IsSpeedInPopup), typeof(bool), typeof(GlobalCommandBarView), new PropertyMetadata(false));

    /// <summary>True이면 속도 묶음(×1 · ×2 · ×4)을 제목 줄에서 빼고 실행 방식 팝업 안에 보인다. 제목 줄이 좁을 때 상위(StudioTitleBar)가 창 폭으로 정해 바인딩한다.</summary>
    public bool IsSpeedInPopup
    {
        get => (bool)GetValue(IsSpeedInPopupProperty);
        set => SetValue(IsSpeedInPopupProperty, value);
    }

    public static readonly DependencyProperty IsVerdictTextHiddenProperty = DependencyProperty.Register(nameof(IsVerdictTextHidden), typeof(bool), typeof(GlobalCommandBarView), new PropertyMetadata(false));

    // 폭 ≤1400: 판정 칩을 글자 없이 점만 표시한다.
    public bool IsVerdictTextHidden
    {
        get => (bool)GetValue(IsVerdictTextHiddenProperty);
        set => SetValue(IsVerdictTextHiddenProperty, value);
    }

    public static readonly DependencyProperty IsStateTextHiddenProperty = DependencyProperty.Register(nameof(IsStateTextHidden), typeof(bool), typeof(GlobalCommandBarView), new PropertyMetadata(false));

    /// <summary>True이면 실행 상태 글("대기" 등)을 숨긴다. 제목 줄이 아주 좁을 때 StudioTitleBar가 창 폭으로 정해 바인딩한다.</summary>
    public bool IsStateTextHidden
    {
        get => (bool)GetValue(IsStateTextHiddenProperty);
        set => SetValue(IsStateTextHiddenProperty, value);
    }

    public static readonly DependencyProperty IsRunCaptionHiddenProperty = DependencyProperty.Register(nameof(IsRunCaptionHidden), typeof(bool), typeof(GlobalCommandBarView), new PropertyMetadata(false));

    /// <summary>True이면 실행 단추 글("1사이클 실행" 등)을 숨기고 아이콘만 보인다. 제목 줄이 아주 좁을 때(≤1100) StudioTitleBar가 바인딩한다.</summary>
    public bool IsRunCaptionHidden
    {
        get => (bool)GetValue(IsRunCaptionHiddenProperty);
        set => SetValue(IsRunCaptionHiddenProperty, value);
    }

    public static readonly DependencyProperty IsResultsIconOnlyProperty = DependencyProperty.Register(nameof(IsResultsIconOnly), typeof(bool), typeof(GlobalCommandBarView), new PropertyMetadata(false));

    /// <summary>True이면 [결과 보기]를 아이콘만 보인다(툴팁 · 접근성 이름은 원래 글). 영어 1400 이하에서 StudioTitleBar가 바인딩한다.</summary>
    public bool IsResultsIconOnly
    {
        get => (bool)GetValue(IsResultsIconOnlyProperty);
        set => SetValue(IsResultsIconOnlyProperty, value);
    }

    public GlobalCommandBarView()
    {
        InitializeComponent();
    }

    /// <summary>시안 r81Pulse: 실행이 시작될 때 [실행] 단추 둘레 링이 .6s ease-out으로 0 → 10px 퍼지며 투명해진다(1회). 동작 줄이기이면 재생하지 않는다. 호출은 StudioTitleBar가 IsRunning 변화로 한다.</summary>
    public void PlayRunStartPulse()
    {
        RunStartPulseRing.BeginAnimation(OpacityProperty, null);
        RunStartPulseRing.BeginAnimation(MarginProperty, null);
        if (OvlMotion.IsReduced) return;
        var duration = TryFindResource("Ovl.Motion.r81Pulse.Duration") is Duration found ? found : new Duration(TimeSpan.FromMilliseconds(600));
        var spread = TryFindResource("Ovl.Motion.r81Pulse.SpreadTo") is double s ? s : 10;
        var spline = TryFindResource("Ovl.Ease.ease-out") as KeySpline ?? new KeySpline(0, 0, 0.58, 1);
        var restMargin = RunStartPulseRing.Margin; // 링 칸이 단추와 같은 여백(우 2)을 쓰므로 그 값에서 바깥으로 넓힌다.
        var margin = new ThicknessAnimationUsingKeyFrames { Duration = duration, FillBehavior = FillBehavior.Stop };
        margin.KeyFrames.Add(new LinearThicknessKeyFrame(restMargin, KeyTime.FromPercent(0)));
        margin.KeyFrames.Add(new SplineThicknessKeyFrame(new Thickness(restMargin.Left - spread, restMargin.Top - spread, restMargin.Right - spread, restMargin.Bottom - spread), KeyTime.FromPercent(1), spline));
        var fade = new DoubleAnimationUsingKeyFrames { Duration = duration, FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        fade.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromPercent(1), spline));
        RunStartPulseRing.BeginAnimation(MarginProperty, margin);
        RunStartPulseRing.BeginAnimation(OpacityProperty, fade);
    }

    private void OnPopupOpened(object? sender, EventArgs e) => ((Popup)sender!).Child.Focus();

    private void OnPopupClosed(object? sender, EventArgs e) => ((Popup)sender!).PlacementTarget.Focus();

    private void OnRunOptionsCloseClick(object sender, RoutedEventArgs e) => RunOptionsButton.IsChecked = false;

    private void OnSimulationRunOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: true }) RunOptionsButton.IsChecked = false;
    }

    private void OnPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || sender is not FrameworkElement { Parent: Popup popup }) return;
        popup.SetCurrentValue(Popup.IsOpenProperty, false);
        e.Handled = true;
    }
}
