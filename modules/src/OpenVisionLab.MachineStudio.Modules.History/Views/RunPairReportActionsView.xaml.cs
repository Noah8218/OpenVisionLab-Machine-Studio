using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Diagnostics;

public partial class RunPairReportActionsView : UserControl
{
    private RunPairReportViewModel? _viewModel;
    private RunPairReportWindow? _viewer;

    private static readonly DependencyPropertyKey OpenReportCommandPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(OpenReportCommand), typeof(ICommand), typeof(RunPairReportActionsView), new PropertyMetadata(null));
    public static readonly DependencyProperty OpenReportCommandProperty = OpenReportCommandPropertyKey.DependencyProperty;
    public ICommand? OpenReportCommand => (ICommand?)GetValue(OpenReportCommandProperty);

    public static readonly DependencyProperty HistoryProperty = DependencyProperty.Register(nameof(History),
        typeof(RunAnalysisViewModel), typeof(RunPairReportActionsView),
        new PropertyMetadata(null, (owner, _) => ((RunPairReportActionsView)owner).Reconnect()));

    public RunAnalysisViewModel? History
    {
        get => (RunAnalysisViewModel?)GetValue(HistoryProperty);
        set => SetValue(HistoryProperty, value);
    }

    public RunPairReportActionsView()
    {
        InitializeComponent();
        // 비교 보고서 모듈이 없으면(공개판) 저장 · 열기 칸을 만들지 않는다. 모듈은 앱 시작 때 정해지고 실행 중에 바뀌지 않는다.
        if (!RunPairReportViewModel.IsAvailable) Actions.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => Reconnect();
        Unloaded += (_, _) => Disconnect();
    }

    // Presentation seams let a hidden shell exercise the real commands without moving the OS pointer.
    internal Func<Window?, bool, string?> ChooseFile { get; set; } = SelectFile;
    internal Action<RunPairReportWindow> PresentWindow { get; set; } = window => window.Show();
    internal RunPairReportWindow? Viewer => _viewer;

    private void Reconnect()
    {
        Disconnect();
        if (!IsLoaded || History is not { } history) return;
        _viewModel = new RunPairReportViewModel(history, save => ChooseFile(Window.GetWindow(this), save), ShowReport);
        Actions.DataContext = _viewModel;
        SetValue(OpenReportCommandPropertyKey, _viewModel.OpenCommand);
    }

    private void Disconnect()
    {
        _viewModel?.Dispose();
        _viewModel = null;
        Actions.DataContext = null;
        SetValue(OpenReportCommandPropertyKey, null);
        _viewer?.Close();
    }

    private void ShowReport(RunPairReportPreview preview)
    {
        if (_viewer is not null)
        {
            _viewer.SetReport(preview);
            if (_viewer.WindowState == WindowState.Minimized) _viewer.WindowState = WindowState.Normal;
            _viewer.Activate();
            return;
        }

        var viewer = new RunPairReportWindow();
        if (Window.GetWindow(this) is { } owner && new WindowInteropHelper(owner).Handle != IntPtr.Zero)
            viewer.Owner = owner;
        viewer.SetReport(preview);
        viewer.Closed += (_, _) => { if (ReferenceEquals(_viewer, viewer)) _viewer = null; };
        _viewer = viewer;
        try { PresentWindow(viewer); }
        catch { viewer.Close(); _viewer = null; throw; }
    }

    private static string? SelectFile(Window? owner, bool save)
    {
        string filter = OpenVisionLanguageService.T("RunPairReport.Title") + " (*.ovrunpair)|*.ovrunpair";
        FileDialog dialog = save
            ? new SaveFileDialog { FileName = "run-comparison.ovrunpair", OverwritePrompt = true, AddExtension = true }
            : new OpenFileDialog { CheckFileExists = true, Multiselect = false };
        dialog.DefaultExt = ".ovrunpair";
        dialog.Filter = filter;
        dialog.RestoreDirectory = true;
        dialog.Title = OpenVisionLanguageService.T(save ? "RunPairReport.Save" : "RunPairReport.Open");
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true ? dialog.FileName : null;
    }
}
