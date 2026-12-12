using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Shell;

public partial class StudioStatusBarView : UserControl
{
    public static readonly DependencyProperty IsR24WorkspaceProperty = DependencyProperty.Register(nameof(IsR24Workspace), typeof(bool), typeof(StudioStatusBarView), new PropertyMetadata(false));

    public bool IsR24Workspace
    {
        get => (bool)GetValue(IsR24WorkspaceProperty);
        set => SetValue(IsR24WorkspaceProperty, value);
    }

    public static readonly DependencyProperty IsCompactWidthProperty = DependencyProperty.Register(nameof(IsCompactWidth), typeof(bool), typeof(StudioStatusBarView), new PropertyMetadata(false));

    /// <summary>창 폭이 셸의 compact 기준(1400 이하)이면 True. 좁을 때 덜 중요한 값(제품 이름 · 현재 실행 없음 · "제품" 접두)을 숨기는 데 쓴다.</summary>
    public bool IsCompactWidth
    {
        get => (bool)GetValue(IsCompactWidthProperty);
        private set => SetValue(IsCompactWidthProperty, value);
    }

    // 시안 v24 "문제 n건": 활동 막대의 [문제 목록]과 같은 팝업을 단추 위로 연다.
    private void OnStatusProblemsClick(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as ShellWindow)?.OpenProblemList(StatusProblemsButton, System.Windows.Controls.Primitives.PlacementMode.Top);

    private void OnAlarmProblemClick(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as ShellWindow)?.OpenProblemList(StatusAlarmProblem, System.Windows.Controls.Primitives.PlacementMode.Top);

    // ? 단추를 누르면 단추 위쪽으로 도움말 메뉴를 연다(오른쪽 클릭 메뉴가 아니라 왼쪽 클릭으로 연다).
    private void OnStatusHelpClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = !menu.IsOpen;
    }

    // 시안 v26 V12: 3. 비전 설정에서는 연동 표시를 누르면 속성 열 "검사 프로그램 연동" 묶음을 연다. 다른 단계에서는 단추 명령(설정 › 검사 연동)이 그대로 돈다.
    private void OnStatusVerdictModeClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ViewModel.MainViewModel { Navigation.IsInspectionWorkspace: true } || Window.GetWindow(this) is not { } window) return;
        FindVisionView(window)?.ShowIntegrationGroup();
    }

    private static Mmi.MmiOperatorLayoutView? FindVisionView(DependencyObject root)
    {
        if (root is Mmi.MmiOperatorLayoutView { IsVisible: true } view) return view;
        for (int index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
            if (FindVisionView(System.Windows.Media.VisualTreeHelper.GetChild(root, index)) is { } found) return found;
        return null;
    }

    public StudioStatusBarView()
    {
        InitializeComponent();
        SizeChanged += (_, args) => IsCompactWidth = args.NewSize.Width <= 1400;
    }
}
