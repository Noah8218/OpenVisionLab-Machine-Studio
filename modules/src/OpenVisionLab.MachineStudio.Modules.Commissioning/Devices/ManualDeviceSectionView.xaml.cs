using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Devices;

/// <summary>수동 조작 탭의 센서 · 실린더 · 컨베이어 칸. 칸마다 보일지는 화면 모델(HasSelected...)이 정한다.</summary>
public partial class ManualDeviceSectionView : UserControl
{
    public ManualDeviceSectionView() => InitializeComponent();
}
