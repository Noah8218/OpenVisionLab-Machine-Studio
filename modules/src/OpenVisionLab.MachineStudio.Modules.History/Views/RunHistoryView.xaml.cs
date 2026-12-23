using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.View.Startup;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Diagnostics;

public partial class RunHistoryView : UserControl, IRunResultsView
{
    private readonly Action<LabelingExportPreviewViewModel> _labelingExportPrompt;
    private readonly StartupDeferredView _content;
    private readonly ProjectFileDialogHost _files = new();

    public RunHistoryView()
    {
        _labelingExportPrompt = ShowLabelingExport;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && DataContext is RunAnalysisViewModel history) history.PauseRoute();
        };
        // [Labeling으로 내보내기…] 미리보기 창은 이 화면이 띄운다(뷰모델은 Window를 모른다). 이전 DataContext의 연결은 끊는다.
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is RunAnalysisViewModel old)
            {
                old.PauseRoute();
                if (ReferenceEquals(old.LabelingExportPrompt, _labelingExportPrompt)) old.LabelingExportPrompt = null;
                if (old.ProductTraceFocusRequested == FocusProductTrace) old.ProductTraceFocusRequested = null;
                if (old.ImageWipePrompt == ShowImageWipe) old.ImageWipePrompt = null;
                if (old.ChooseRunHtmlPath == ChooseHtml) old.ChooseRunHtmlPath = null;
                if (old.ChooseRestoredRun == _files.SelectRestoredRun) old.ChooseRestoredRun = null;
            }
            if (e.NewValue is RunAnalysisViewModel history)
            {
                history.LabelingExportPrompt = _labelingExportPrompt;
                history.ProductTraceFocusRequested = FocusProductTrace;
                history.ImageWipePrompt = ShowImageWipe;
                history.ChooseRunHtmlPath = ChooseHtml;
                history.ChooseRestoredRun = _files.SelectRestoredRun;
            }
            // [⋯] 메뉴는 시각 트리 밖이라 화면의 DataContext를 직접 넘긴다(메뉴를 열기 전에도 항목의 켜짐 · 꺼짐이 명령을 따르게).
            // 앱 시작 중 내용을 아직 만들지 않았으면 만들 때 넘긴다.
            if (RunHistoryMoreMenu is not null) RunHistoryMoreMenu.DataContext = e.NewValue;
        };
        // 실행 기록은 4. 결과 분석에서만 보인다. 앱 시작 중에는 처음 보일 때(또는 첫 화면 뒤 유휴 시간에) 만든다.
        _content = new StartupDeferredView(this, () =>
        {
            InitializeComponent();
            RunHistoryMoreMenu.DataContext = DataContext;
            SizeChanged += (_, _) => ArrangeCaptureContext();
            RunEvidenceTabs.SelectionChanged += (_, e) =>
            {
                if (e.OriginalSource == RunEvidenceTabs) ArrangeCaptureContext();
            };
            ArrangeCaptureContext();
            // 비교 보고서 모듈이 없으면(공개판) [비교 보고서 열기] 단추를 만들지 않는다.
            if (!RunPairReportViewModel.IsAvailable) RunHistoryOpenPairReportButton.Visibility = Visibility.Collapsed;
        });
    }

    /// <summary>화면 안의 요소(증거 탭 등)를 이름으로 찾기 전에 부른다. 아직 만들지 않았으면 지금 만든다.</summary>
    public void EnsureContent() => _content.Ensure();

    private void ArrangeCaptureContext()
    {
        // 머리 · 요약 · 탭 · 제품 경로 · 동작 줄이 약 350px를 쓴다. 도크가 열려 남는 높이가
        // 부족하면 같은 컨트롤을 옆으로 옮겨 스크롤하고, 원본과 높이 범례는 함께 둔다.
        bool besideImage = RunCaptureTab.IsSelected && ActualHeight > 0 && ActualHeight < RunCaptureFrame.MinHeight + 350;
        if (besideImage == (RunCaptureContextScroll.Visibility == Visibility.Visible)) return;
        RunCaptureContextScroll.Visibility = besideImage ? Visibility.Visible : Visibility.Collapsed;
        Place(RunDetailsSection, RunAnalysisContent, 1);
        Place(RunCaptureTrace, RunCapturePanel, 0);
        Place(RunCaptureActions, RunCaptureViewer, 1);
        Place(RunCaptureReadingByImage, RunCaptureViewer, 3);
        Place(RunHeadline, RunAnalysisLayout, 1);

        void Place(FrameworkElement item, Panel original, int index)
        {
            ((Panel)item.Parent).Children.Remove(item);
            if (besideImage) RunCaptureContext.Children.Add(item);
            else original.Children.Insert(index, item);
        }
    }

    private string? ChooseHtml()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = OpenVisionLanguageService.T("RunReport.Save"),
            FileName = "Machine-Studio-run.html",
            DefaultExt = ".html",
            Filter = "HTML (*.html)|*.html",
            AddExtension = true,
            OverwritePrompt = true,
            RestoreDirectory = true
        };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    // 시안 C 머리 [⋯]: 덜 쓰는 동작 메뉴를 단추 아래에 연다. 키보드로 단추를 누르면(Enter · Space) 첫 항목에 포커스를 둔다. 메뉴 키(Shift+F10)는 ContextMenu 기본 동작으로 열린다.
    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        RunHistoryMoreMenu.DataContext = DataContext;
        RunHistoryMoreMenu.PlacementTarget = RunHistoryMoreButton;
        RunHistoryMoreMenu.Placement = PlacementMode.Bottom;
        RunHistoryMoreMenu.IsOpen = true;
        if (Keyboard.FocusedElement == RunHistoryMoreButton || InputManager.Current.MostRecentInputDevice is KeyboardDevice)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => RunHistoryMoreMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsEnabled)?.Focus());
    }

    // 시안 C: 처음 고른 NG 제품(또는 사용자가 고른 제품)의 행이 표 위쪽에 보이게 한다. 표는 카드에 높이를 내주므로 고른 행이 아래에 가려지기 쉽다.
    private void OnProductSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not DataGrid { SelectedItem: { } item } grid) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => { if (ReferenceEquals(grid.SelectedItem, item)) grid.ScrollIntoView(item); });
    }

    private void OnRouteSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } point } list) list.ScrollIntoView(point);
    }

    private void OnTimingGridVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not DataGrid { IsVisible: true } grid) return;
        // Tab activation restores the old scroll offset after the row selection has changed.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
        {
            if (grid.IsVisible && grid.SelectedItem is { } row) grid.ScrollIntoView(row);
        });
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

    private void ShowLabelingExport(LabelingExportPreviewViewModel preview)
    {
        if (Window.GetWindow(this) is not { } owner) return;
        var dialog = new LabelingExportPreviewDialog(preview, ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight)) { Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.ShowDialog();
        RunHistoryLabelingExportButton.Focus();
    }

    private void ShowImageWipe(ArchivedImageWipe pair)
    {
        if (Window.GetWindow(this) is not { } owner) return;
        var dialog = new ArchivedImageWipeDialog(pair, ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight)) { Owner = owner };
        dialog.ShowDialog();
        RunComparisonWipeButton.Focus();
    }

    // 시안 r42PinAction: 묶인 핀(개수 표시)을 누르면 가까운 실제 보관 이벤트 메뉴를 연다. 한 건짜리 핀은 SelectPinCommand가 바로 고른다.
    private void OnScenePinClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ArchivedScenePin { Events.Count: > 1 } pin } button || DataContext is not RunAnalysisViewModel history) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        var title = new TextBlock { Text = OpenVisionLanguageService.T("RunHistory.Scene.PinMenuTitle") };
        title.SetResourceReference(TextBlock.FontWeightProperty, "Ovl.FontWeight.Strong");
        menu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
        foreach (var item in pin.Events)
        {
            var text = string.Format(CultureInfo.CurrentCulture, "{0:0.00} s · {1}", item.SimulationSeconds, history.ArchivedScene.EventText(item));
            // 머리글은 TextBlock으로 넣어 코드의 밑줄(CAMERA_TIMEOUT)이 선택 키로 바뀌지 않게 한다.
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = text }, ToolTip = ArchivedRunSceneViewModel.EventRawTip(item), Command = history.ArchivedScene.SelectEventCommand, CommandParameter = item });
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = new TextBlock { Text = OpenVisionLanguageService.T("RunHistory.Scene.PinMenuNote"), FontSize = 11 }, IsEnabled = false });
        menu.IsOpen = true;
    }

    // 시안 r41Init keydown: 당시 상태 안에서 좌우 방향키로 이전 · 다음 보관 시점으로 간다.
    // 필터 단추 · 목록 · 슬라이더 · 3D 장면은 방향키를 스스로 쓰므로 건드리지 않는다.
    private void OnSceneKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key is not (Key.Left or Key.Right) || Keyboard.Modifiers != ModifierKeys.None
            || e.OriginalSource is not DependencyObject source) return;
        for (var node = source; node is not null; node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ComboBox or Slider or TextBox or MachineScene3DViewport || ReferenceEquals(node, RunSceneFilters)) return;
            if (ReferenceEquals(node, sender)) break;
        }
        var command = (e.Key == Key.Left ? RunScenePreviousEvent : RunSceneNextEvent).Command;
        if (command?.CanExecute(null) == true) command.Execute(null);
        e.Handled = true;
    }
}

/// <summary>
/// 보관 이벤트 고르기 목록의 항목 글. 값은 (RunSceneEvent, 목록의 DataContext인 ArchivedRunSceneViewModel)이고,
/// 기본은 "순번 · 시각 · 이벤트 글"(PickerText), 매개변수 "tip"이면 기록 원문 도움말(EventRawTip)이다.
/// 목록 항목을 감싸지 않고 RunSceneEvent로 두기 위해 화면에서 이름을 붙인다(선택 · 시험은 항목을 RunSceneEvent로 읽는다).
/// </summary>
public sealed class ArchivedSceneEventTextConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length == 0 || values[0] is not OpenVisionLab.Machine.Core.History.RunSceneEvent item) return string.Empty;
        if (parameter as string == "tip") return ArchivedRunSceneViewModel.EventRawTip(item) ?? string.Empty;
        return values.Length > 1 && values[1] is ArchivedRunSceneViewModel scene
            ? scene.PickerText(item)
            : string.Format(CultureInfo.CurrentCulture, "{0} · {1:0.###} s", item.Ordinal, item.SimulationSeconds);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
