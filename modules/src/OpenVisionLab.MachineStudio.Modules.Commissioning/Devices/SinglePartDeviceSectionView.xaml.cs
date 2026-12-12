using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Devices;

/// <summary>단일 부품 확인 패널의 장치 부분. 장치 종류마다 보일지는 화면 모델(Show...Part)이 정한다.</summary>
public partial class SinglePartDeviceSectionView : UserControl
{
    public SinglePartDeviceSectionView() => InitializeComponent();
}
