using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Axis;

/// <summary>
/// 단일 부품 확인 패널의 축 부분. 단추는 속성 칸 머리와 같은 InspectorMotionCommand(셸 수동 단추 순서)를 쓴다.
/// 패널이 보이게 될 때(셸이 단일 부품 확인을 열 때) 목표 · 조그 칸을 기본값(검사 위치 또는 원점, 조그 10)으로 되돌린다.
/// 전에는 셸이 [단일 부품 확인]을 열면서 같은 일을 했다.
/// </summary>
public partial class SinglePartAxisSectionView : UserControl
{
    public SinglePartAxisSectionView() => InitializeComponent();
}
