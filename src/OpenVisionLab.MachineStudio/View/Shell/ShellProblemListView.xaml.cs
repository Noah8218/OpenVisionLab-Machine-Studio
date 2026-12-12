using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>[문제 목록] 팝업 내용. 항목을 누르면 명령이 그 카메라로 이동하고, 여기서는 팝업을 닫는다.</summary>
public partial class ShellProblemListView : UserControl
{
    public ShellProblemListView() => InitializeComponent();

    private void OnProblemClick(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as ShellWindow)?.CloseProblemList();
}
