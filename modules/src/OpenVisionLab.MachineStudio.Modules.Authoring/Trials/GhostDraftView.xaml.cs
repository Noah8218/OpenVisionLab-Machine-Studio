using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.View.Simulation;

/// <summary>
/// 역할: 실험 작업 공간 "임시 조건" 탭 화면. 표시 상태는 모두 GhostDraftViewModel이 가진다.
/// 흐름: 화면이 보일 때마다 보관소에서 초안 목록을 다시 읽는다. 상태: 없음. 연관: GhostDraftViewModel.
/// </summary>
public partial class GhostDraftView : UserControl
{
    public static readonly DependencyProperty VisibleCommandProperty = DependencyProperty.RegisterAttached(
        "VisibleCommand", typeof(ICommand), typeof(GhostDraftView),
        new PropertyMetadata(null, (target, _) => ((GhostDraftView)target).RunVisibleCommand()));

    public GhostDraftView()
    {
        InitializeComponent();
        Loaded += (_, _) => RunVisibleCommand();
        IsVisibleChanged += (_, _) => RunVisibleCommand();
    }

    public static ICommand? GetVisibleCommand(GhostDraftView view) => (ICommand?)view.GetValue(VisibleCommandProperty);
    public static void SetVisibleCommand(GhostDraftView view, ICommand? command) => view.SetValue(VisibleCommandProperty, command);

    private void RunVisibleCommand()
    {
        if (IsVisible && GetVisibleCommand(this) is { } command && command.CanExecute(null)) command.Execute(null);
    }
}
