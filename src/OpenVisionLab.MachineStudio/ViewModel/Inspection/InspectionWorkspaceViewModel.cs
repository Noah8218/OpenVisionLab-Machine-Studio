using System.ComponentModel;
using System.Windows.Input;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>비전 설정이 열려 있는 동안 입력 선택과 고정 가능 여부를 연결한다.</summary>
internal sealed class InspectionWorkspaceViewModel : IDisposable
{
    private readonly MainViewModel _main;
    private readonly Action _showLatencyDemo;
    private LayoutComponentEditorViewModel? _inspector;

    internal InspectionWorkspaceViewModel(MainViewModel main, Action showLatencyDemo)
    {
        _main = main;
        _showLatencyDemo = showLatencyDemo;
        main.ShowLatencyExample = OpenLatencyExample;
        main.SequenceEditor.PropertyChanged += OnDraftChanged;
        main.Layout.PropertyChanged += OnLayoutChanged;
        if (main.InspectionLink is { } link) link.Screen.PropertyChanged += OnIntegrationChanged;
        if (main.Camera.ImageSets is { } sets) sets.PropertyChanged += OnImageSetsChanged;
        WatchInspector(main.Layout.SelectedComponentEditor);
        main.Camera.InvalidateUseAsRunInput();

        PickCameraCommand = new RelayCommand(value =>
        {
            if (value is LayoutItem { Kind: LayoutItemKind.Camera, BehaviorBindingId: { } cameraId }
                && main.Camera.VirtualCameras.Any(camera => camera.Id == cameraId))
                main.Camera.SelectCameraCommand.Execute(cameraId);
        });
        ShowMissingCameraSourceCommand = new RelayCommand(_ =>
        {
            if (main.Navigation.IsInspectionWorkspace && main.Camera.ImageSourceEditor.IsAppliedFileMissing)
                CameraSourceRequested?.Invoke();
        });
        CancelInputCommand = new RelayCommand(parameter =>
        {
            if (parameter is Action<bool> restoreFocus && main.Camera.ImageSets?.CancelInput() is { } choosing) restoreFocus(choosing);
        });
    }

    internal ICommand PickCameraCommand { get; }
    internal ICommand CancelInputCommand { get; }
    internal ICommand ShowMissingCameraSourceCommand { get; }
    internal event Action? CameraSourceRequested;
    internal event Action? GenerationInputRequested;

    private void OpenLatencyExample()
    {
        var navigation = _main.Navigation;
        if (!navigation.IsInspectionWorkspace || !navigation.OpenSimulationOverviewWorkspaceCommand.CanExecute(null)) return;
        navigation.OpenSimulationOverviewWorkspaceCommand.Execute(null);
        if (navigation.IsSimulationOverviewWorkspace) _showLatencyDemo();
    }

    private void WatchInspector(LayoutComponentEditorViewModel? inspector)
    {
        if (_inspector is not null) _inspector.PropertyChanged -= OnDraftChanged;
        _inspector = inspector;
        if (_inspector is not null) _inspector.PropertyChanged += OnDraftChanged;
    }

    private void OnLayoutChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MachineLayoutViewModel.SelectedComponentEditor)) return;
        WatchInspector(_main.Layout.SelectedComponentEditor);
        _main.Camera.InvalidateUseAsRunInput();
    }

    private void OnDraftChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SequenceEditorViewModel.HasPendingStepDraft) or nameof(LayoutComponentEditorViewModel.HasPendingInspectorDraft))
            _main.Camera.InvalidateUseAsRunInput();
    }

    private void OnIntegrationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "InspectionPacket" or "ResponseWait") _main.Camera.InvalidateUseAsRunInput();
    }

    private void OnImageSetsChanged(object? sender, PropertyChangedEventArgs e)
    {
        var navigation = _main.Navigation;
        if (e.PropertyName != nameof(IStudioImageSets.IsChoosingInput) || !navigation.IsInspectionWorkspace ||
            _main.Camera.ImageSets?.IsChoosingInput != true) return;
        bool alreadyVisible = navigation.SelectedInspectionSettingsTabIndex == 0 && navigation.IsInspectionSettingsSectionExpanded;
        navigation.IsInspectionSettingsPanelOpen = true;
        navigation.OpenInspectionImageJudgeCommand.Execute(null);
        if (!alreadyVisible && navigation.SelectedInspectionSettingsTabIndex == 0) GenerationInputRequested?.Invoke();
    }

    public void Dispose()
    {
        if (_main.ShowLatencyExample == OpenLatencyExample) _main.ShowLatencyExample = null;
        _main.SequenceEditor.PropertyChanged -= OnDraftChanged;
        _main.Layout.PropertyChanged -= OnLayoutChanged;
        if (_main.InspectionLink is { } link) link.Screen.PropertyChanged -= OnIntegrationChanged;
        if (_main.Camera.ImageSets is { } sets) sets.PropertyChanged -= OnImageSetsChanged;
        WatchInspector(null);
    }
}

/// <summary>메뉴를 연 시점의 프레임을 보존한다. 실행 시점의 프로젝트 확인은 이미지 세트 모듈이 맡는다.</summary>
internal sealed class DisplayedFrameMenuViewModel
{
    internal DisplayedFrameMenuViewModel(IStudioImageSets sets, bool isDifference)
    {
        Frame = sets.ReadDisplayedFrame(isDifference);
        AssignCommand = new RelayCommand(_ => Frame.Assign(), _ => Frame.CanAssign, useCommandManagerRequery: false);
    }

    public StudioFrameAssignment Frame { get; }
    public string? Description => Frame.Reason ?? Frame.Label;
    public ICommand AssignCommand { get; }
}
