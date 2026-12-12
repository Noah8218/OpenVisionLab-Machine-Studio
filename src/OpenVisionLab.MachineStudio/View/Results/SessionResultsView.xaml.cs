using System.Windows;
using System.Windows.Controls;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Results;

/// <summary>기록 모듈이 없을 때의 결과 화면. 이번 세션 실행의 제품 판정과 촬영 이미지를 보인다.</summary>
public partial class SessionResultsView : UserControl, IRunResultsView
{
    public SessionResultsView()
    {
        InitializeComponent();
        DataContextChanged += (_, args) =>
        {
            if (args.OldValue is RunHistoryViewModel old && old.ProductTraceFocusRequested == FocusProductTrace)
                old.ProductTraceFocusRequested = null;
            if (args.NewValue is RunHistoryViewModel history) history.ProductTraceFocusRequested = FocusProductTrace;
        };
    }

    public void EnsureContent() { }

    private void OnProductSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not DataGrid { SelectedItem: { } item } grid) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => { if (ReferenceEquals(grid.SelectedItem, item)) grid.ScrollIntoView(item); });
    }

    private void OnClearProductTraceClick(object sender, RoutedEventArgs e) => FocusProductTrace();

    public void FocusProductTrace()
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (RunTraceProductPicker.IsVisible) RunTraceProductPicker.Focus();
            else if (RunCaptureThumbnails.SelectedItem is { } item)
            {
                RunCaptureThumbnails.ScrollIntoView(item);
                if (RunCaptureThumbnails.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem row) row.Focus();
                else RunCaptureThumbnails.Focus();
            }
            else if (RunClearProductTrace.IsVisible) RunClearProductTrace.Focus();
            else RunCaptureThumbnails.Focus();
        });
    }

    private void OnCaptureSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } item } list)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => { if (ReferenceEquals(list.SelectedItem, item)) list.ScrollIntoView(item); });
    }
}
