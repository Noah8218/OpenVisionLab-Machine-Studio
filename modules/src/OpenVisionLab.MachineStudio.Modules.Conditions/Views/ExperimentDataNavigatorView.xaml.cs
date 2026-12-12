using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Simulation;

/// <summary>
/// 역할: 실험·데이터 작업 공간의 왼쪽 탐색기(시안 renderLeft ws==='exp'). 촬영 조건 카드와 "이상 조건과 데이터" 항목으로 가운데 탭을 고른다.
/// 흐름: 보일 때 조건 편집기 초안을 레시피가 바뀌었을 때만 다시 읽는다. 카드를 누르면 촬영 조건 탭의 조건 목록 구역(0 · 3)으로 옮긴다.
/// [+ 촬영 조건 추가]는 조건 목록 구역을 먼저 보이고, 그 구역이 초안을 다시 읽은 뒤에 새 초안을 더한다(먼저 더하면 다시 읽기에서 버려진다).
/// 연관: CaptureConditionEditorViewModel(초안 · 추가), ShellNavigationViewModel(SelectedExperimentTabIndex · SelectedExperimentCaptureSectionIndex).
/// </summary>
public partial class ExperimentDataNavigatorView : UserControl
{
    private readonly ExperimentConditionNavigation _navigation;

    public ExperimentDataNavigatorView()
    {
        _navigation = new ExperimentConditionNavigation(() => DataContext as MainViewModel,
            action => Dispatcher.BeginInvoke(DispatcherPriority.Background, action));
        InitializeComponent();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) _navigation.RefreshCommand.Execute(null);
        };
    }

    public ICommand AddConditionCommand => _navigation.AddCommand;

    private void OnConditionCardClick(object sender, MouseButtonEventArgs e) => _navigation.OpenCommand.Execute(null);

    private void OnConditionCardKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        _navigation.OpenCommand.Execute(null);
        e.Handled = true;
    }
}
