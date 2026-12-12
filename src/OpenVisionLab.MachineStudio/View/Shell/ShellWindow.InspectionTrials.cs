using System.Windows;
using System.Windows.Controls;
using OpenVisionLab.MachineStudio.View.Diagnostics;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

// 검사 연동 모듈의 첫 연동 체험: 안내 카드를 작업 영역에 넣고, 안내가 여는 실행 기록 탭을 앞에 보인다.
public partial class ShellWindow
{
    private FrameworkElement? _trialGuideCard;

    private void AttachInspectionTrials(MainViewModel? previous, MainViewModel? current)
    {
        if (previous is not null) previous.ShowRunEvidenceTab = null;
        if (_trialGuideCard is not null) WorkspaceRowsGrid.Children.Remove(_trialGuideCard);
        _trialGuideCard = current?.InspectionTrials?.CreateGuideCard();
        if (_trialGuideCard is not null) WorkspaceRowsGrid.Children.Add(_trialGuideCard);
        if (current is not null) current.ShowRunEvidenceTab = ShowRunEvidenceTab;
    }

    /// <summary>결과 분석 작업 영역의 실행 이력 탭을 앞에 두고, 그 안의 증거 탭 하나를 고른다. 탭을 실제로 보였을 때만 true.</summary>
    private bool ShowRunEvidenceTab(RunEvidenceTab tab)
    {
        if (SceneDocumentView.FindName("ResultsWorkspaceTabs") is not TabControl results
            || results.Items.OfType<TabItem>().FirstOrDefault(item => item.Content is IRunResultsView) is not { Content: FrameworkElement history } runTab)
            return false;

        results.SetCurrentValue(TabControl.SelectedItemProperty, runTab);
        results.UpdateLayout();
        ((IRunResultsView)history).EnsureContent();
        var target = tab == RunEvidenceTab.Comparison ? history.FindName("RunPolicyComparisonTab") as TabItem
            : history.FindName("RunInspectionScroll") is DependencyObject scroll ? ParentTab(scroll) : null;
        if (history.FindName("RunEvidenceTabs") is not TabControl evidence || target is null) return false;

        evidence.SetCurrentValue(TabControl.SelectedItemProperty, target);
        return results.SelectedItem == runTab && evidence.SelectedItem == target && evidence.IsVisible;
    }

    private static TabItem? ParentTab(DependencyObject child)
    {
        for (var node = LogicalTreeHelper.GetParent(child); node is not null; node = LogicalTreeHelper.GetParent(node))
            if (node is TabItem found) return found;
        return null;
    }
}
