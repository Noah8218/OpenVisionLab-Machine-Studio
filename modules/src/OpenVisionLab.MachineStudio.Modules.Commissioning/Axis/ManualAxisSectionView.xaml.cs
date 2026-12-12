using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Axis;

/// <summary>
/// 수동 조작 탭의 축 시운전 칸(속도 · 원점 · 절대/상대 이동 · 조그 · 정지 · 상태). 셸 RightToolRegionView에서 옮겼다(1-c1).
/// DataContext는 같은 셸의 AxisCommissioningViewModel이다. 보일지 말지는 화면 모델(HasSelectedAxisStage)이 정한다.
/// </summary>
public partial class ManualAxisSectionView : UserControl
{
    public ManualAxisSectionView() => InitializeComponent();
}
