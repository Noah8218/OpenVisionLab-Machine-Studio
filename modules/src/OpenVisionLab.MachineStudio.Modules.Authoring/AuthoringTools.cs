using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.View.Scene;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 작성 도구의 화면 모델을 본체 레시피 편집 · 촬영 화면에 잇는다. 레시피 변경은 본체의 편집 이력 경로만 쓴다.
/// 상태: 수명은 본체 MainViewModel과 같다. 클릭 기록과 임시 조건은 메모리에만 있다.
/// </summary>
internal sealed class AuthoringTools : IAuthoringTools
{
    private readonly MainViewModel _main;
    private readonly GhostDraftStore _ghostStore;
    private readonly GhostDraftViewModel _ghost;
    private SequenceClickRecorderViewModel? _recorder;

    internal AuthoringTools(MainViewModel main)
    {
        _main = main;
        // 레시피 식별자 필드가 따로 없어 프로젝트 문서의 Id로 초안을 나눈다.
        _ghostStore = new GhostDraftStore(() => main.CurrentProject.Id);
        _ghost = new GhostDraftViewModel(_ghostStore, main.MaterialFlowSettings.CaptureConditionEditor, () => main.CurrentProject, () => main.MaterialFlowSettings.CanEdit);
        main.MaterialFlowSettings.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(MaterialFlowSettingsViewModel.CanEdit)) _ghost.InvalidateCommands(); };
        main.Camera.GhostPreview = OpenGhostPreview;
    }

    public object GhostDraft => _ghost;
    internal GhostDraftStore GhostStore => _ghostStore;
    public object ClickRecorder => Recorder;
    internal SequenceClickRecorderViewModel Recorder => _recorder ??= new(_main.SequenceEditor,
        () => !_main._disposed && _main.Navigation.IsEquipmentWorkspace && _main.IsSceneEditable && !_main.IsEditLockedByRun)
    {
        ConfirmDiscard = count => ClickRecordingDiscardPrompt?.Invoke(count) != false,
        Started = () => _main.Layout.IsPlacementSelectionTool = true,
        ReviewRequested = () => SequenceClickRecorderDialogHost.Open(RecorderOwner, Recorder),
        ChooseDevice = candidates => SequenceClickRecorderDialogHost.Choose(RecorderOwner, candidates),
        Notify = text => _main.ShowToast(text)
    };

    // 시안 r47RecordCancel · r47 act 래퍼의 확인 · 안내 창. 화면 없는 시험에서 바꿔 끼울 수 있게 속성으로 둔다.
    internal Func<int, bool>? ClickRecordingDiscardPrompt { get; set; } =
        count => SequenceClickRecorderDialogHost.ConfirmDiscard(Application.Current?.MainWindow, count);
    internal Action<SequenceClickRecorderViewModel>? PendingClickRecordingPresenter { get; set; } =
        recorder => SequenceClickRecorderDialogHost.ShowPendingGuard(Application.Current?.MainWindow, recorder);
    internal Func<GhostPreviewViewModel, bool>? GhostPreviewDialogPrompt { get; set; }
    private CameraCommissioningViewModel Camera => _main.Camera;
    private Window? RecorderOwner => Camera.Shell?.Invoke().Owner ?? Application.Current?.MainWindow;

    public bool TryResolvePendingRecording()
    {
        if (_recorder is not { IsActive: true } recorder) return true;
        PendingClickRecordingPresenter?.Invoke(recorder);
        return false;
    }

    public bool TryConsumeSceneClick(LayoutComponentDefinition part) => _recorder?.TryConsumeSceneClick(part) == true;
    public void CancelRecording() => _recorder?.Cancel();

    public bool TryReviewRecording(Window? owner)
    {
        if (_recorder is not { IsActive: true } recorder) return false;
        SequenceClickRecorderDialogHost.Open(owner, recorder);
        return true;
    }

    public void OpenUnitTool(UnitTool tool, Window? owner)
    {
        switch (tool)
        {
            case UnitTool.CloneUnit: UnitBlueprintDialogHost.OpenClone(_main, UnitBlueprints, owner); break;
            case UnitTool.ProcessTemplate: UnitBlueprintDialogHost.OpenTemplate(_main, UnitBlueprints, owner); break;
            case UnitTool.SaveBlueprint: UnitBlueprints.SaveCurrentUnitBlueprint(); break;
            case UnitTool.BlueprintLibrary: UnitBlueprintDialogHost.OpenLibrary(_main, UnitBlueprints, owner); break;
            case UnitTool.FloorZone: UnitBlueprintDialogHost.OpenFloorZone(_main, UnitBlueprints, owner); break;
            case UnitTool.SceneLayers: SceneLayerDialog.Open(owner, new SceneLayerDialogViewModel(_main.Layout)); break;
            case UnitTool.DeviceCatalog: DeviceExtensionCatalogDialog.Open(owner); break;
        }
    }

    public void ShowLatencyDemo(ContentControl host)
    {
        if (host.Content is LatencyPassThroughView previous) previous.Stop();
        var view = new LatencyPassThroughView(_main, LatencyPassThroughDemo.From(_main.CurrentProject, Camera.SelectedCameraId));
        view.Closed += () => { if (ReferenceEquals(host.Content, view)) host.Content = null; };
        host.Content = view;
    }

    // [장비·공정] 메뉴의 유닛 청사진 복제 · 보관 · 바닥 구역(시안 r43Blueprint · r43SaveBlueprint · r43ZoneCoordinates).
    // 반영은 스테이션 목록까지 담는 편집 이력 한 건이며, 복제한 스텝을 그대로 두도록 시퀀스 자동 생성은 돌리지 않는다.
    internal UnitBlueprintWorkflow UnitBlueprints => _unitBlueprints ??= new UnitBlueprintWorkflow(
        () => _main.CurrentProject,
        () => _main._projectLifecycle.Revision,
        () => _main.Layout.SelectedItems.Count == 1 ? _main.Layout.SelectedItem?.UnitId : _main.Layout.ActiveUnitId,
        () => _main.IsSceneEditable && !_main.IsEditLockedByRun && !_main.IsModeTransitioning,
        (editName, change) =>
        {
            if (!_main.TryResolvePendingPlacementDraft()) return false;
            var priorName = LayoutAuthoringHistoryViewModel.PendingEditName;
            LayoutAuthoringHistoryViewModel.PendingEditName = editName;
            try { return _main._layoutAuthoring.TryApplyStationChangeWithoutGeneration(change); }
            finally { LayoutAuthoringHistoryViewModel.PendingEditName = priorName; }
        },
        (unitId, selectTemplateSequence) =>
        {
            _main.MarkProjectChanged();
            _main.RefreshDefinitionPresentation(null);
            _main.RaiseStationChoicesChanged();
            if (unitId is not null) _main.Layout.ShowUnit(unitId);
            if (selectTemplateSequence)
                _main.SequenceEditor.SelectedSequence = _main.CurrentProject.Sequences.Single(sequence => sequence.UnitId == unitId);
            _main.InvalidateCommands();
        },
        text => _main.ShowToast(text),
        message => _main._runtimeObservabilityJournal.Log("Project", message));
    private UnitBlueprintWorkflow? _unitBlueprints;

    private void OpenGhostPreview()
    {
        if (Camera.Frames.Image is not BitmapSource image
            || Camera.Frames.InspectionInput?.Capture is not { } capture) return;
        var inputId = capture.FrameId is { Length: > 0 } frameId ? $"{capture.AcquisitionId}/{frameId}" : capture.AcquisitionId;
        var width = capture.Width is > 0 ? capture.Width.Value : image.PixelWidth;
        var height = capture.Height is > 0 ? capture.Height.Value : image.PixelHeight;
        var source = new GhostDraftSource(
            inputId,
            capture.ContentSha256 ?? "—",
            capture.CameraId,
            GhostPitch(capture, width, height, vertical: false),
            GhostPitch(capture, width, height, vertical: true),
            "2d",
            string.IsNullOrWhiteSpace(Camera.Frames.OriginText) ? OpenVisionLanguageService.T("Ghost.Provenance.Unknown") : Camera.Frames.OriginText);
        ShowGhostPreview(new GhostPreviewViewModel(image, $"{Camera.CurrentCameraName} · {inputId}", width, height, source, CopyGhostDraft));
    }

    private bool ShowGhostPreview(GhostPreviewViewModel preview)
    {
        if (GhostPreviewDialogPrompt is { } prompt) return prompt(preview);
        if (Camera.Shell is not { } shell) return false;
        var (owner, scale) = shell();
        return new GhostPreviewDialog(preview, scale) { Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog() == true;
    }

    // "새 실험 초안으로 복사". 초안은 항상 만들고, 모달 오버레이가 열려 있으면 탭 이동만 건너뛴다.
    internal bool CopyGhostDraft(GhostDraftSource source, GhostDraftValues values)
    {
        var draft = _ghostStore.Add(source, values);
        _ghost.Reload();
        _ghost.SelectedDraft = _ghost.Drafts.FirstOrDefault(d => d.Id == draft.Id);
        if (!_main.Navigation.IsModalOverlayOpen)
        {
            _main.Navigation.OpenSimulationConditions(ShellNavigationViewModel.SimulationAdvancedConditionsTab);
            _main.Navigation.SelectedExperimentTabIndex = 4;
        }
        _main.ShowToast(GhostDraftStore.CopiedMessage);
        return true;
    }

    /// <summary>촬영 분해능(mm/px). 보고 있는 프레임이 선택 카메라의 것일 때만 카메라 시야 ÷ 해상도로 구한다. 모르면 null이라 px 값은 초안에서 복사 제외된다.</summary>
    private double? GhostPitch(RunCaptureRecord capture, int width, int height, bool vertical)
    {
        if (Camera.SelectedVirtualCamera is not { Camera: { } camera } device || capture.CameraId != device.Id) return null;
        var numerical = camera.NumericalInput;
        double? fov = vertical
            ? camera.Geometry?.FieldOfViewHeight ?? numerical?.FieldOfViewHeight ?? numerical?.FieldOfView
            : camera.Geometry?.FieldOfViewWidth ?? numerical?.FieldOfView;
        var pitch = fov / (vertical ? height : width);
        return pitch is { } value && double.IsFinite(value) && value > 0 ? value : null;
    }
}
