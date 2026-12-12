using System.Windows;
using System.Windows.Media.Animation;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.View.Startup;

/// <summary>앱 시작 로딩 창. 만들고 쓰는 쪽은 StartupSplash(별도 UI 스레드)이고, 시험은 같은 창을 화면 밖에서 그려 확인한다.</summary>
public partial class StartupSplashWindow : Window
{
    private double _fraction;

    public StartupSplashWindow()
    {
        InitializeComponent();
        // 창 요소의 속성은 Window.Resources보다 먼저 읽혀 StaticResource를 쓸 수 없다. 테두리 밖 1px까지 같은 바탕으로 맞춘다.
        Background = (System.Windows.Media.Brush)Resources["Ovl.panel"];
        ProgressTrack.SizeChanged += (_, _) => ProgressFill.Width = ProgressTrack.ActualWidth * _fraction;
    }

    /// <summary>
    /// 단계 문구를 바꾸고 막대를 단계 시작 값으로 옮긴 뒤, 예상 시간 동안 다음 값 쪽으로 천천히 채운다.
    /// 예상보다 오래 걸려도 다음 값에서 멈추고, 단계가 앞서 끝나면 다음 Apply가 이어서 채운다. 막대는 뒤로 가지 않는다.
    /// </summary>
    internal void Apply(StartupProgressSnapshot snapshot, string text)
    {
        StepText.Text = text;
        var start = Math.Max(_fraction, snapshot.Fraction);
        var target = Math.Max(start, snapshot.TargetFraction);
        _fraction = target;
        var width = ProgressTrack.ActualWidth;
        if (width <= 0)
        {
            // 배치 전에는 SizeChanged가 마지막 목표 값으로 맞춘다.
            return;
        }

        ProgressFill.BeginAnimation(WidthProperty, null);
        ProgressFill.Width = width * start;
        if (target > start && snapshot.ExpectedDuration > TimeSpan.Zero)
        {
            var animation = new DoubleAnimation(width * start, width * target, snapshot.ExpectedDuration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            // 렌더 스레드는 프로세스에 하나라 셸과 함께 쓴다. 4px 막대가 천천히 차는 데는 초당 8번 갱신으로 충분하다.
            // 2026-12-05 숨은 데스크톱 A/B: 로딩 창이 떠 있으면 셸 Show 구간이 약 0.8 s 늘었고, 60 → 8 fps로 줄여도 그 차이는 줄지 않았다(원인 미확인).
            Timeline.SetDesiredFrameRate(animation, 8);
            ProgressFill.BeginAnimation(WidthProperty, animation);
        }
        else
        {
            ProgressFill.Width = width * target;
        }
    }

    /// <summary>시험 · 캡처용: 막대를 애니메이션 없이 주어진 값으로 둔다.</summary>
    internal void SetStaticProgress(double fraction, string text)
    {
        StepText.Text = text;
        _fraction = fraction;
        ProgressFill.BeginAnimation(WidthProperty, null);
        ProgressFill.Width = ProgressTrack.ActualWidth * fraction;
    }
}
