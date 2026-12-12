using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Results;

/// <summary>고른 NG 제품의 "NG인 이유" 카드. 가운데 결과 분석(RunHistoryView)과 오른쪽 실행 결과 칸(RunResultSummaryView)이 같이 쓴다. 카드가 보이는 조건은 VM의 HasNgCause다.</summary>
public partial class RunResultNgCauseCard : UserControl
{
    // 이 폭보다 좁으면(오른쪽 실행 결과 칸 약 330 px) 단추를 글 옆에 두면 글이 몇 글자씩 끊기므로 글 아래로 내린다.
    private const double ActionsBesideTextMinWidth = 600;

    public RunResultNgCauseCard() => InitializeComponent();

    private void OnCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool below = e.NewSize.Width < ActionsBesideTextMinWidth;
        if (Grid.GetRow(RunResultNgCauseActions) == (below ? 1 : 0)) return;
        Grid.SetRow(RunResultNgCauseActions, below ? 1 : 0);
        Grid.SetColumn(RunResultNgCauseActions, below ? 0 : 1);
        Grid.SetColumnSpan(RunResultNgCauseActions, below ? 2 : 1);
        RunResultNgCauseActions.Margin = below ? new Thickness(0, 8, 0, 0) : new Thickness(16, 0, 0, 0);
    }
}
