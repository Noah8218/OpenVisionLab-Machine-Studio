using System.Windows;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

public partial class SequenceStepInsertPopup : Window
{
    // 한 번에 하나만 연다. 모달로 떠 있는 동안에도 자동화 Invoke · 빠른 연속 누름은 ShowDialog의 메시지 루프에서 처리되어
    // 둘째 팝업이 겹쳐 열렸다(역할 2회차). 여는 쪽은 ActivateIfOpen이 true면 새 팝업을 만들지 않는다. 닫힌 창은 IsVisible이 false라 남아 있어도 막지 않는다.
    private static SequenceStepInsertPopup? s_latest;

    internal static bool ActivateIfOpen()
    {
        if (s_latest is not { IsVisible: true } open) return false;
        open.Activate();
        return true;
    }

    public SequenceStepInsertPopup()
    {
        s_latest = this;
        InitializeComponent();
        Loaded += (_, _) => WatchWorkflowTab();
        Closed += (_, _) =>
        {
            if (ReferenceEquals(s_latest, this)) s_latest = null;
        };
    }

    // 이 창은 연 단계(2. 시퀀스 편집)의 스텝 자리에 넣는다. 단계 탭이 바뀌면(단축키 · 접근성 도구로 바꿀 수 있다) 고른 자리가 화면에서 사라지므로 닫는다.
    // 역할 실습 R1(트레이): 팝업과 어둡게 눌린 뒤 화면이 다음 단계 탭에서도 남았다.
    private void WatchWorkflowTab()
    {
        if (Owner?.DataContext is not MainViewModel { Navigation: { } navigation }) return;
        var opened = (navigation.SelectedWorkspaceIndex, navigation.SelectedExecutionTabIndex);
        bool closing = false;
        void OnNavigationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (closing || (navigation.SelectedWorkspaceIndex, navigation.SelectedExecutionTabIndex) == opened) return;
            closing = true;
            Close();
        }
        navigation.PropertyChanged += OnNavigationChanged;
        Closing += (_, _) => closing = true;
        Closed += (_, _) => navigation.PropertyChanged -= OnNavigationChanged;
    }

    private void CloseDialog(object sender, RoutedEventArgs args) => Close();
}
