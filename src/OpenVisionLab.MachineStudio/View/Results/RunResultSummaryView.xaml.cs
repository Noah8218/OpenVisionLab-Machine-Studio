using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Results;

/// <summary>결과 작업 공간 "실행 결과" 탭. DataContext는 RunResultSummaryViewModel이다.</summary>
public partial class RunResultSummaryView : UserControl
{
    public RunResultSummaryView()
    {
        InitializeComponent();
        DataContextChanged += (_, args) =>
        {
            if (args.OldValue is RunResultSummaryViewModel old)
            {
                old.GoalFocusRequested -= FocusGoal;
                old.AnalysisFocusRequested -= FocusAnalysis;
            }
            if (args.NewValue is RunResultSummaryViewModel summary)
            {
                summary.GoalFocusRequested += FocusGoal;
                summary.AnalysisFocusRequested += FocusAnalysis;
            }
        };
    }

    private void FocusGoal()
    {
        if (Window.GetWindow(this) is not { } window) return;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (FindNamed(window, "UnitGoalSection") is { IsVisible: true } section) section.BringIntoView();
        });
    }

    private void FocusAnalysis(bool focusTrace)
    {
        if (Window.GetWindow(this) is not { } window) return;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (window.FindName("SceneDocumentView") is not FrameworkElement scene || scene.FindName("ResultsWorkspaceTabs") is not TabControl tabs
                || tabs.Items.OfType<TabItem>().FirstOrDefault(tab => tab.Content is IRunResultsView) is not { Content: IRunResultsView historyView } runTab) return;
            tabs.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, runTab);
            if (!focusTrace) return;
            historyView.EnsureContent();
            historyView.FocusProductTrace();
        });
    }

    private static FrameworkElement? FindNamed(DependencyObject root, string name)
    {
        for (int index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement { Name: var childName } element && childName == name) return element;
            if (FindNamed(child, name) is { } found) return found;
        }
        return null;
    }
}
