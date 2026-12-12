using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Diagnostics;

/// <summary>라이브 I/O 표(강제 해제 단추 + 신호 표). DataContext는 DigitalIoCommissioningViewModel이다.</summary>
public partial class LiveIoTableView : UserControl
{
    public LiveIoTableView()
    {
        InitializeComponent();
    }
}
