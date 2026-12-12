using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>맨 왼쪽 활동 막대. 단추마다 탐색 VM · MainViewModel의 기존 명령을 부른다. DataContext는 MainViewModel이다.</summary>
public partial class ShellActivityBarView : UserControl
{
    public ShellActivityBarView() => InitializeComponent();

    private void OnProblemsClick(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as ShellWindow)?.OpenProblemList(ActivityProblems, PlacementMode.Right);
}
