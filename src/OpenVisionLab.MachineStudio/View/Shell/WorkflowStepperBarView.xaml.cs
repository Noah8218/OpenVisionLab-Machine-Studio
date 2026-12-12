using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 역할: 작업 단계 막대 오른쪽의 단계별 단추 묶음(다음 단계 · 장치 추가 · 시퀀스 생성 · 레시피 저장 등)을 그린다.
/// 흐름: 고른 작업 공간의 단추 묶음만 보이고, "다음" 단추는 다음 단계의 Navigation.Is...Workspace를 양방향으로 true로 만든다.
/// 상태: 없음. 모든 값은 DataContext(MainViewModel)에서 읽는다. 단계 탭(x:Name 포함)은 ShellWindow.xaml에 둔다.
/// 연관 클래스:
/// - ShellWindow: 단계 탭과 함께 막대에 호스팅한다.
/// - ShellNavigationViewModel: 작업 공간 선택 상태와 전환 거부 규칙을 가진다.
/// - ShellScale: 창 폭에 따른 배율.
/// </summary>
public partial class WorkflowStepperBarView : UserControl
{
    public WorkflowStepperBarView()
    {
        InitializeComponent();
    }

    private void OnRunCaptureMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

}
