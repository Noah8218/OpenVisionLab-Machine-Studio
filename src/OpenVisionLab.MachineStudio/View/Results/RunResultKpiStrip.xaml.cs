using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Results;

/// <summary>결과 화면 요약 숫자 줄. 가운데 결과 분석(RunHistoryView)과 오른쪽 실행 결과 칸(RunResultSummaryView)이 같이 쓴다. DataContext는 Kpis를 가진 화면 VM이다.</summary>
public partial class RunResultKpiStrip : UserControl
{
    public RunResultKpiStrip() => InitializeComponent();
}
