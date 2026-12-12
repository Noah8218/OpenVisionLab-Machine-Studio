using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Axis;

/// <summary>속성 칸의 축 이동 머리(위치 티칭 머리 위쪽). 단추는 셸 수동 단추와 같은 순서(IStudioCommands.RunManualActionAsync)를 거친다.</summary>
public partial class AxisMotionSectionView : UserControl
{
    public AxisMotionSectionView() => InitializeComponent();
}
