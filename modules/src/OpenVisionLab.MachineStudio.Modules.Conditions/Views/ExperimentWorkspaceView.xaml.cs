using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.View.Startup;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Simulation;

public partial class ExperimentWorkspaceView : UserControl, IExperimentWorkspace
{
    private readonly StartupDeferredView _content;
    private IStudioImageSets? _imageSets;

    public ExperimentWorkspaceView()
    {
        // 검증 조건(실험·데이터) 화면은 5. 검증 작업 공간에서만 보인다. 앱 시작 중에는 처음 보이거나
        // 도킹이 탐색 칸을 꺼낼 때(StudioWorkspaceDockPanes.Experiment), 아니면 첫 화면 뒤 유휴 시간에 만든다.
        _content = new StartupDeferredView(this, InitializeWorkspace);
        // Esc로 장면 전체화면에서 돌아온다(SceneDocumentView와 같은 방식, 보기 안에 포커스가 있을 때).
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || DataContext is not MainViewModel main) return;
            var command = main.Navigation.ExitSceneFullscreenCommand;
            if (command.CanExecute(null))
            {
                command.Execute(null);
                e.Handled = true;
            }
        };
    }

    private void InitializeWorkspace()
    {
        InitializeComponent();
        ExperimentExplorerPane.Visibility = Visibility.Collapsed;
        ExperimentVerificationCaseBar.Visibility = Visibility.Collapsed;
        ExperimentConditionRunRow.Visibility = Visibility.Collapsed;
        ExperimentObservationScene.Visibility = Visibility.Collapsed;
        ExperimentPrimaryContent.RowDefinitions[3].MinHeight = 0;
        ExperimentPrimaryContent.RowDefinitions[3].Height = new GridLength(0);
        ExperimentPrimaryContent.RowDefinitions[4].Height = new GridLength(1, GridUnitType.Star);
        ExperimentTabs.Visibility = Visibility.Visible;
        FillImageSets();
        DataContextChanged += (_, _) => FillImageSets();
    }

    private void OnInputAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep a 300 DIP image inside the frame when placing it beside the camera list.
        const double listWidth = 260, gap = 10, frameWidth = 302;
        bool stacked = e.NewSize.Width < listWidth + gap + frameWidth;
        DockPanel.SetDock(CaptureInputList, stacked ? Dock.Top : Dock.Left);
        CaptureInputList.Width = stacked ? double.NaN : listWidth;
        CaptureInputList.Margin = stacked ? new Thickness(0, 0, 0, gap) : new Thickness(0, 0, gap, 0);
    }

    private void FillImageSets()
    {
        var owner = (DataContext as MainViewModel)?.Camera.ImageSets;
        if (ReferenceEquals(owner, _imageSets)) return;
        _imageSets = owner;
        ExperimentImageSetsHost.Content = owner?.CreateView(StudioImageSetView.Experiment);
    }

    /// <summary>화면 안의 요소를 이름으로 찾기 전에 부른다. 아직 만들지 않았으면 지금 만든다.</summary>
    public void EnsureContent() => _content.Ensure();

    internal CaptureConditionEditorView CaptureConditionEditor
    {
        get
        {
            EnsureContent();
            return ExperimentCaptureConditionEditor;
        }
    }

    void IExperimentWorkspace.AddConditionWhenReady(ICaptureConditions owner, OpenVisionLab.Machine.Core.Projects.MachineProjectDocument project, Func<bool> isCurrent, Action onAdded) =>
        CaptureConditionEditor.AddFromImageSetWhenReady((CaptureConditionEditorViewModel)owner, project, isCurrent, onAdded);

    public void BeginImageSetConditionEntry() =>
        CaptureConditionEditor.BeginImageSetEntry(ExperimentCaptureTabScroll);

    public void EndImageSetConditionEntry() => CaptureConditionEditor.EndImageSetEntry();
}
