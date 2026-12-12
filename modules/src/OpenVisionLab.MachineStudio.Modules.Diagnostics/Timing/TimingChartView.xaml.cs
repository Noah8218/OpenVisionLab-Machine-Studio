using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Modules.Diagnostics.Timing;

/// <summary>아래 도크 타이밍 차트 칸. 화면 모델(TimingChartViewModel)이 처음 View를 읽을 때 만든다.</summary>
public partial class TimingChartView : UserControl
{
    public TimingChartView() => InitializeComponent();
}
