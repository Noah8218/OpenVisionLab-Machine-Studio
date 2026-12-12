using System.Windows;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Lessons;

/// <summary>
/// 역할: 따라 하기 패널(시안 138 `nav#s6Tutor`)의 표시와 단추 이벤트. 값은 모두 DependencyProperty로 받고 단추는 이벤트로만 알린다(진행 판정 · 저장은 하지 않음).
/// 흐름: 호스트가 문구를 채우고 이벤트를 받아 처리한다. [접기]/[펼치기]는 IsCollapsed를 뒤집은 뒤 CollapseRequested도 올린다.
/// 상태: 위치는 호스트가 정한다(시안 1920 폭 기준 왼쪽 767 · 위 84). 기본값은 시안 레벨 1 첫 과제의 정적 문구.
/// 누를 자리 표시(펄스 링)는 테마의 OvlPulse가 그린다.
/// </summary>
public partial class TutorialPanelView : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty HeaderTextProperty = Register(nameof(HeaderText), "따라 하기 1/4 · 골라서 실행해 보기");
    public static readonly DependencyProperty TaskProgressTextProperty = Register(nameof(TaskProgressText), "과제 1/5");
    public static readonly DependencyProperty InstructionTextProperty = Register(nameof(InstructionText), string.Empty);
    public static readonly DependencyProperty CheckTextProperty = Register(nameof(CheckText), "장면에 장치 4개가 그려지면 끝");
    public static readonly DependencyProperty IsCollapsedProperty = DependencyProperty.Register(
        nameof(IsCollapsed), typeof(bool), typeof(TutorialPanelView), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public TutorialPanelView() => InitializeComponent();

    public event EventHandler? CollapseRequested;
    public event EventHandler? FinishRequested;
    public event EventHandler? SkipRequested;
    public event EventHandler? RestartTaskRequested;
    public event EventHandler? ShowAllRequested;

    /// <summary>머리 왼쪽 문구. 예 "따라 하기 1/4 · 골라서 실행해 보기".</summary>
    public string HeaderText { get => (string)GetValue(HeaderTextProperty); set => SetValue(HeaderTextProperty, value); }
    /// <summary>머리 가운데 문구. 예 "과제 1/5", 끝나면 "완료".</summary>
    public string TaskProgressText { get => (string)GetValue(TaskProgressTextProperty); set => SetValue(TaskProgressTextProperty, value); }
    /// <summary>본문 지시문(13 / 600).</summary>
    public string InstructionText { get => (string)GetValue(InstructionTextProperty); set => SetValue(InstructionTextProperty, value); }
    /// <summary>지시문 아래 끝 조건 문구(11.5 muted).</summary>
    public string CheckText { get => (string)GetValue(CheckTextProperty); set => SetValue(CheckTextProperty, value); }
    /// <summary>참이면 본문 · 아래 단추를 숨기고 [접기]가 [펼치기]로 바뀐다.</summary>
    public bool IsCollapsed { get => (bool)GetValue(IsCollapsedProperty); set => SetValue(IsCollapsedProperty, value); }

    private static DependencyProperty Register(string name, string defaultValue) =>
        DependencyProperty.Register(name, typeof(string), typeof(TutorialPanelView), new PropertyMetadata(defaultValue));

    private void OnCollapseClick(object sender, RoutedEventArgs e)
    {
        SetCurrentValue(IsCollapsedProperty, !IsCollapsed);
        CollapseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnFinishClick(object sender, RoutedEventArgs e) => FinishRequested?.Invoke(this, EventArgs.Empty);
    private void OnSkipClick(object sender, RoutedEventArgs e) => SkipRequested?.Invoke(this, EventArgs.Empty);
    private void OnRestartTaskClick(object sender, RoutedEventArgs e) => RestartTaskRequested?.Invoke(this, EventArgs.Empty);
    private void OnShowAllClick(object sender, RoutedEventArgs e) => ShowAllRequested?.Invoke(this, EventArgs.Empty);
}
