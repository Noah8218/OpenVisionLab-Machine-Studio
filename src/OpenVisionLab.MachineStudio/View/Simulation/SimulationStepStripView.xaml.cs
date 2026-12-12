using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Simulation;

/// <summary>
/// 역할: 시뮬레이션 아래 단계 목록 칸의 내용(진행 글 줄 · 진행 막대 · 상자 없는 스텝 이름). 표시 값은 MainViewModel.SimulationStepProgress ·
///   SimulationProgressChips가 가진다. 칸 머리(유닛 이름 · [목록 높이 조정])와 칸 높이는 이 컨트롤을 담는 장면 문서가 맡는다.
/// 흐름: 스텝 이름을 누르면 그 스텝을 시퀀스 편집에서 연다(MainViewModel.OpenSimulationAuthoredStep). 상태: 없음.
/// </summary>
public partial class SimulationStepStripView : UserControl
{
    public SimulationStepStripView() => InitializeComponent();

    // 상태 표시(OvlBadge Kind=Status)의 틀은 가로 StackPanel이라 글에 무한 폭을 준다. 말줄임이 걸리도록 글 최대 폭을 머리 폭 − 점 자리(16)로 둔다.
    private void OnProgressHeadSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = Math.Max(0, Math.Floor(SimulationStepProgressHead.ActualWidth - 16));
        if (!SimulationStepProgressText.MaxWidth.Equals(width)) SimulationStepProgressText.MaxWidth = width;
    }

}
