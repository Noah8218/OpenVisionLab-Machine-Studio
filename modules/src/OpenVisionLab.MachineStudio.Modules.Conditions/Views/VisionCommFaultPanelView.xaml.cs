using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Simulation;

/// <summary>
/// 역할: 실험 작업 공간의 "비전 통신 이상" 탭. 표시 상태는 모두 EquipmentFaultsViewModel.VisionConditions(DataContext)가 가진다. 저장하지 않는다.
/// </summary>
public partial class VisionCommFaultPanelView : UserControl
{
    public VisionCommFaultPanelView() => InitializeComponent();
}
