using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Scenarios;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Vision.Contracts;
using OpenVisionLab.Machine.Vision.Models;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record CameraOriginalInspectionResult(Guid Id, CameraCaptureFrameKey Frame, long RuntimeGeneration,
    double PitchX, double PitchY, double AppliedAreaMm2, CameraImageRoi? AppliedRoi, Gray8AreaJudgment Judgment);

/// <summary>
/// Owns the camera commissioning workspace state and command lifetime. Project
/// and Runtime data enter through explicit snapshots and callbacks; the
/// workspace does not reach into the visual tree or construct modal UI.
/// </summary>
public sealed partial class CameraCommissioningViewModel : ViewModelBase, IDisposable
{
    private static readonly string[] PresentationPropertyNames =
    [
        nameof(CameraCountText), nameof(HasVirtualCamera), nameof(VirtualCameras), nameof(CameraChoices), nameof(SelectedCameraProblems), nameof(HasSelectedCameraProblems), nameof(SelectedCameraProblemText), nameof(SelectedCameraProblemTip), nameof(ProjectCameraProblems), nameof(ProjectProblemCount), nameof(ProjectProblemCountText),
        nameof(CurrentCameraInputs), nameof(SelectedExecutionInput), nameof(HasCurrentCameraInputs), nameof(CurrentInputSummaryText),
        nameof(SelectedInputStateText), nameof(SelectedInputContextText), nameof(SelectedInputStepContextText),
        nameof(SelectedInputAcquisitionText), nameof(HasSelectedCameraInput), nameof(CurrentInputImagePath),
        nameof(SelectedVirtualCamera), nameof(SelectedCameraId), nameof(SelectedCameraTagText), nameof(LatencyDeadlineText), nameof(CurrentCameraRecipes),
        nameof(SelectedCameraRecipe), nameof(SelectedCameraSummaryText), nameof(SideDiagram), nameof(IsSideDiagramOutside), nameof(HasSideDiagramFix), nameof(SideDiagramFixText), nameof(SelectedCameraViewText), nameof(CameraMountAxisOptions), nameof(SelectedCameraMountAxisId), nameof(IsSelectedCameraAxisMounted), nameof(IsCaptureSpotCountVisible), nameof(IsCaptureSpot1), nameof(IsCaptureSpot2), nameof(IsCaptureSpot4), nameof(IsCaptureSpot9), nameof(IsCaptureSpotPitchVisible), nameof(CaptureSpotPitchErrorText), nameof(HasCaptureSpotPitchError), nameof(CaptureSpotPitchXText), nameof(CaptureSpotPitchYText), nameof(CaptureSpotLineNoticeText), nameof(HasCaptureSpotLineNotice), nameof(SelectedCameraOffsetXText), nameof(SelectedCameraPositionYText), nameof(SelectedCameraLookYText), nameof(SelectedCameraFovWidthText), nameof(SelectedCameraFovHeightText), nameof(SelectedCameraResolutionWidthText), nameof(SelectedCameraResolutionHeightText), nameof(IsSelectedCameraLookYOffMount), nameof(SelectedCameraLookYTooltip), nameof(IsSelectedCameraScanVisible), nameof(IsSelectedCameraScanModeVisible), nameof(IsSelectedCameraScanLengthVisible), nameof(SelectedCameraScanModeIndex), nameof(IsSelectedCameraHwKindSwitchable), nameof(SelectedCameraHwKindIndex),nameof(SelectedCameraScanLengthText), nameof(SelectedCameraScanSpeedText), nameof(SelectedCameraScanSpeedPlaceholderText), nameof(SelectedCameraSidePositionTip), nameof(IsSelectedCameraLookYFollowing), nameof(HasSelectedCameraFovHint), nameof(SelectedCameraFovHintText), nameof(IsSelectedCameraFovCalculatedDifferent), nameof(SelectedCameraLensIndex), nameof(SelectedCameraWdText), nameof(SelectedCameraExposureText), nameof(SelectedCameraGainText), nameof(SelectedCameraScanSummaryText), nameof(SelectedCameraScanMoverText), nameof(IsSelectedCameraLookBelow), nameof(CanEditCameraMount), nameof(CurrentCameraName), nameof(CurrentCameraStateText),
        nameof(CurrentCameraResultText), nameof(CurrentCameraFrameText), nameof(CurrentCameraFrameIdTip), nameof(LiveVerdictText), nameof(CameraVerdictChipText),
        nameof(IsSelectedHardwareBeltScan),
        nameof(VariationSubtitleText),
        nameof(CaptureGridCorrection),
        nameof(IsCaptureSpot6),
        nameof(CurrentCameraExposureTicksText), nameof(CurrentCameraTransferTicksText),
        nameof(CurrentCameraSourceText), nameof(CurrentCameraSourceModeText), nameof(CurrentCameraInputKindText),
        nameof(CurrentCameraImagePath), nameof(HasCurrentCameraImage), nameof(HasCurrentNumericalInput),
        nameof(CurrentCameraResultSourceText), nameof(CurrentCameraVerificationLevelText),
        nameof(CurrentCameraInputHashText), nameof(CurrentCameraModelKindText),
        nameof(CurrentCameraClockModeText),
        nameof(CurrentCameraFrameHashText), nameof(CurrentCameraInspectionIdText),
        nameof(CurrentAcquisitionSteps), nameof(CurrentCaptureWorkSteps),
        nameof(CurrentCameraInspectionMessageText), nameof(CurrentCameraInspectionMetricsText), nameof(CurrentNumericalInput),
        nameof(CurrentVisionEvidenceHashText), nameof(VisionEvidenceStatusText),
        nameof(VisionEvidenceComparisonText), nameof(CurrentCameraEvidenceDetailsText),
        nameof(CameraCommissioningHintText), nameof(CaptureSceneHintText), nameof(CaptureSampleTooltipText), nameof(InspectionSceneSelectionText), nameof(CaptureFeedbackText), nameof(HasCaptureFeedback), nameof(CanStartManualCameraControl),
        nameof(CanTriggerCamera), nameof(CanCaptureSceneOrSample), nameof(CurrentCameraCaptureOriginText), nameof(CurrentCaptureOutputText), nameof(CanShowHeightData), nameof(IsHeightDataView), nameof(IsImageDataView), nameof(CurrentHeightRangeText), nameof(IsUseAsRunInputVisible), nameof(RunInputStatusText), nameof(CanOpenGhostPreview)
    ];

    private static readonly string[] ModePresentationPropertyNames =
    [
        nameof(CanStartManualCameraControl), nameof(CanTriggerCamera), nameof(CanCaptureSceneOrSample), nameof(CaptureSceneHintText), nameof(CaptureSampleTooltipText)
    ];

    private readonly Func<MachineProjectDocument> _projectAccessor;
    private readonly Func<CameraCommissioningProjection> _projectionAccessor;
    private readonly Func<SimulationSnapshot> _currentSnapshotAccessor;
    private readonly Func<ManualCameraTriggerRequestInput> _triggerRequestInputAccessor;
    private readonly Func<ManualCameraSessionIdentity> _sessionIdentityAccessor;
    private readonly Func<CancellationToken> _runtimeCancellationTokenAccessor;
    private readonly Func<Task> _startManualCameraControl;
    private readonly Action _notifyIntegrationContext;
    private readonly Action _markProjectChanged;
    private readonly Func<bool> _canEditMount;
    private readonly Func<bool> _isEditLockedByRun;
    private readonly Func<Action, bool>? _applyDefinitionChange;
    private readonly Action<string> _setStatus;
    private readonly Action<string, string> _log;
    private readonly Action<Exception> _handleCommandException;
    private readonly CameraCommissioningPresentation _presentation = new();
    private readonly ManualCameraAcquisitionParticipant _acquisitionParticipant = new();
    private readonly ManualCameraTriggerRequestFactory _requestFactory = new();
    private readonly VisionExecutionEvidenceViewModel _visionExecutionEvidence;
    private readonly ManualCameraTriggerWorkflow _manualCameraTriggerWorkflow;
    private readonly CameraImageSourceApplicationWorkflow _imageSourceApplicationWorkflow;
    private Action? _ghostPreview;
    private CameraCommissioningProjection? _lastProjection;
    private IReadOnlyList<CameraExecutionInputItem> _executionInputs = Array.Empty<CameraExecutionInputItem>();
    private (DeviceDefinition Device, string Id, string Name, NumericalCameraInputKind? InputKind)[] _virtualCameraRows = [];
    private IReadOnlyList<DeviceDefinition> _virtualCameras = Array.Empty<DeviceDefinition>();
    private IReadOnlyList<CameraSequenceStepReference> _acquisitionStepReferences = Array.Empty<CameraSequenceStepReference>();
    private IReadOnlyList<CameraSequenceStepReference> _captureWorkStepReferences = Array.Empty<CameraSequenceStepReference>();
    private SimulationSnapshot? _executionSnapshot;
    private bool _sessionCloseRequested;
    private bool _disposed;
    private bool _isHeightDataView;
    private bool _isTriggering;
    private string? _captureFeedbackKey;
    private CancellationTokenSource? _captureFeedbackCancellation;
    private readonly Func<ActiveRunCaptureSnapshot?> _activeCaptures;
    private readonly Func<IReadOnlyList<MachineRunRecord>> _completedRuns;
    private readonly Func<string?> _projectPath;
    private readonly Func<string, VisionChipRequest?> _latestRequest;

    internal CameraCommissioningViewModel(
        Func<MachineProjectDocument> projectAccessor,
        Func<CameraCommissioningProjection> projectionAccessor,
        Func<VisionEvidenceContext> evidenceContextAccessor,
        Func<ManualCameraSessionIdentity> sessionIdentityAccessor,
        Func<ManualCameraTriggerRequestInput> triggerRequestInputAccessor,
        Func<SimulationSnapshot> currentSnapshotAccessor,
        Func<CancellationToken> runtimeCancellationTokenAccessor,
        Func<SimulationCommand, string, Task<SimulationCommandResult>> dispatchCameraCommand,
        Action<SimulationSnapshot> applyMonitorSnapshot,
        Action applyCurrentSnapshot,
        Func<Task> startManualCameraControl,
        Action markProjectChanged,
        Action<string> setStatus,
        Action<string, string> log,
        Action notifyIntegrationContext,
        Func<string, string> localize,
        Action<Exception> handleCommandException,
        Func<bool>? canEditCapture = null,
        Func<ActiveRunCaptureSnapshot?>? activeCaptures = null,
        Func<IReadOnlyList<MachineRunRecord>>? completedRuns = null,
        Func<string?>? projectPath = null,
        Func<string?, RunCaptureRecord, CancellationToken, Task<RunCaptureRecord>>? readCaptureSource = null,
        Func<Action, bool>? applyDefinitionChange = null,
        Action<string, string?, Action?>? showToast = null,
        Func<bool>? isEditLockedByRun = null,
        Func<string?>? fixedInputBlockReason = null,
        Func<string, VisionChipRequest?>? latestRequest = null,
        Func<string, int?>? runNumber = null)
    {
        _latestRequest = latestRequest ?? (_ => null);
        _isEditLockedByRun = isEditLockedByRun ?? (() => false);
        _applyDefinitionChange = applyDefinitionChange;
        _activeCaptures = activeCaptures ?? (() => null);
        _completedRuns = completedRuns ?? (() => []);
        _projectPath = projectPath ?? (() => _lastProjection?.ProjectPath);
        _projectAccessor = projectAccessor ?? throw new ArgumentNullException(nameof(projectAccessor));
        Frames = new(readCaptureSource) { RunNumber = runNumber, CameraName = cameraId => ScreenNames.DeviceName(_projectAccessor(), cameraId) };
        Frames.SelectionChanged += OnFrameSelectionChanged;
        PropertyChanged += ForgetDirectlyNotifiedPresentationValue;
        _projectionAccessor = projectionAccessor ?? throw new ArgumentNullException(nameof(projectionAccessor));
        _currentSnapshotAccessor = currentSnapshotAccessor ?? throw new ArgumentNullException(nameof(currentSnapshotAccessor));
        _sessionIdentityAccessor = sessionIdentityAccessor
            ?? throw new ArgumentNullException(nameof(sessionIdentityAccessor));
        _triggerRequestInputAccessor = triggerRequestInputAccessor
            ?? throw new ArgumentNullException(nameof(triggerRequestInputAccessor));
        _runtimeCancellationTokenAccessor = runtimeCancellationTokenAccessor
            ?? throw new ArgumentNullException(nameof(runtimeCancellationTokenAccessor));
        _markProjectChanged = markProjectChanged ?? throw new ArgumentNullException(nameof(markProjectChanged));
        _canEditMount = canEditCapture ?? (() => false);
        _startManualCameraControl = startManualCameraControl
            ?? throw new ArgumentNullException(nameof(startManualCameraControl));
        _notifyIntegrationContext = notifyIntegrationContext
            ?? throw new ArgumentNullException(nameof(notifyIntegrationContext));
        _setStatus = setStatus ?? throw new ArgumentNullException(nameof(setStatus));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _handleCommandException = handleCommandException
            ?? throw new ArgumentNullException(nameof(handleCommandException));

        _visionExecutionEvidence = new(
            evidenceContextAccessor ?? throw new ArgumentNullException(nameof(evidenceContextAccessor)),
            message => _log("Vision", message),
            NotifyPresentationChanged);
        _imageSourceApplicationWorkflow = new(
            markProjectChanged ?? throw new ArgumentNullException(nameof(markProjectChanged)),
            _setStatus,
            _log,
            () => _visionExecutionEvidence.RefreshContext(notifyParent: false),
            () => NotifyPresentationChanged(),
            localize ?? throw new ArgumentNullException(nameof(localize)));
        // 소스를 바꾸는 편집기 셋이 같은 적용 경로를 쓰고, 적용되면 종류 라디오 · 세트 줄을 다시 읽는다.
        void SourceApplied(CameraImageSourceApplicationResult result)
        {
            _imageSourceApplicationWorkflow.Apply(result);
            ImageSourceEditor?.RefreshSourceKind();
            ImageSets?.RefreshSourceState();
        }
        ImageSourceEditor = new CameraImageSourceEditorViewModel(result =>
        {
            SourceApplied(result);
            if (result is { IsApplied: true, CameraId.Length: > 0 })
                ProjectImageSourceApplied?.Invoke(result.CameraId);
        }) { ApplyDefinitionChange = _applyDefinitionChange };
        CaptureEditor = new CameraCaptureEditorViewModel(canEditCapture ?? (() => false), SourceApplied) { ApplyDefinitionChange = _applyDefinitionChange };
        if (AcquisitionRuntime.IsAvailable)
            ImageSets = MachineModules.Current.GetAll<IStudioImageSetsContribution>().FirstOrDefault()?.Create(new ImageSetsContext(this, SourceApplied,
                showToast, canEditCapture ?? (() => true), fixedInputBlockReason ?? (() => null)));
        ImageSourceEditor.HasApprovedHeightSet = () => ImageSets is { HasApprovedHeightSet: true };
        ImageSourceEditor.KindRequested += (_, kind) =>
        {
            switch (kind)
            {
                case CameraImageSourceKind.Synthetic: CaptureEditor.Enabled = true; break;
                case CameraImageSourceKind.FileExample: CaptureEditor.Enabled = false; break;
                case CameraImageSourceKind.ImageSet: ImageSets?.UseLatestSet(); break;
                case CameraImageSourceKind.PerCaptureGeneration: ImageSets?.UsePerCaptureGeneration(); break;
            }
        };
        Selection = new(
            _projectAccessor,
            cameraId => { ImageSourceEditor.SelectCamera(cameraId); ImageSets?.SelectCamera(cameraId); CaptureEditor.SelectCamera(cameraId); },
            () => _visionExecutionEvidence.RefreshContext(notifyParent: false),
            applyCurrentSnapshot ?? throw new ArgumentNullException(nameof(applyCurrentSnapshot)),
            name =>
            {
                OnPropertyChanged(name);
                if (name == nameof(SelectedCameraId))
                {
                    OnPropertyChanged(nameof(SelectedCameraTagText));
                    ClearCaptureFeedback();
                    OnPropertyChanged(nameof(CurrentAcquisitionSteps));
                    OnPropertyChanged(nameof(CurrentCaptureWorkSteps));
                }
            },
            () => NotifyPresentationChanged());
        _manualCameraTriggerWorkflow = new(
            _currentSnapshotAccessor,
            dispatchCameraCommand ?? throw new ArgumentNullException(nameof(dispatchCameraCommand)),
            _visionExecutionEvidence,
            applyMonitorSnapshot ?? throw new ArgumentNullException(nameof(applyMonitorSnapshot)),
            _sessionIdentityAccessor);
        StartManualCameraControlCommand = new AsyncRelayCommand(
            async _ => await _startManualCameraControl(),
            _ => CanStartManualCameraControl,
            _handleCommandException,
            useCommandManagerRequery: false);
        TriggerCameraCommand = new AsyncRelayCommand(
            _ => TriggerSelectedCameraAsync(),
            _ => CanTriggerCamera,
            _handleCommandException,
            useCommandManagerRequery: false);
        CaptureSceneCommand = new AsyncRelayCommand(_ => TriggerSelectedCameraAsync(VirtualCameraCaptureMode.Scene),
            _ => CanCaptureSceneOrSample, _handleCommandException, useCommandManagerRequery: false);
        CaptureSampleCommand = new AsyncRelayCommand(_ => TriggerSelectedCameraAsync(VirtualCameraCaptureMode.Sample),
            _ => CanCaptureSceneOrSample, _handleCommandException, useCommandManagerRequery: false);
        UseAsRunInputCommand = new AsyncRelayCommand(_ => UseSelectedRunInputAsync(),
            _ => CanUseAsRunInput(), _handleCommandException, useCommandManagerRequery: false);
        RestorePreviousSourceCommand = new RelayCommand(_ => ImageSets?.RestorePreviousSource(), _ => !_disposed);
        // 고정 · 복원 · 소스 변경으로 에디터 상태가 바뀌면 상태 띠와 단추 표시를 다시 읽는다. 고정 진행 중(IsBusy)에는 단추를 막는다.
        if (ImageSets is { } imageSets) imageSets.PropertyChanged += OnImageSetsChanged;
        // 판정 이름은 InspectionSummaryText 한 문자열(꼬리 문구 포함)뿐이라 이름만 따로 쓸 수 없다. 그 변경에 맞춰 상태 띠를 다시 읽는다.
        InspectOriginalCommand = new AsyncRelayCommand(InspectOriginalAsync,
            parameter => IsOriginalInspectionMode && ReadOriginalInspectionSource(parameter) is not null,
            handleCommandException, useCommandManagerRequery: false);
        CaptureEditor.PropertyChanged += OnOriginalInspectionProviderChanged;
        CaptureEditor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CameraCaptureEditorViewModel.InspectionSummaryText))
            {
                OnPropertyChanged(nameof(RunInputStatusText));
            }
            else if (e.PropertyName is nameof(CameraCaptureEditorViewModel.VariationParameters))
            {
                // 카메라 전환·초안 다시 읽기로 슬라이더 항목이 바뀌면 값 변경 구독을 새로 건다.
                WatchVariationParameters();
                OnPropertyChanged(nameof(VariationSubtitleText));
            }
        };
        WatchVariationParameters();
        SelectCameraCommand = new RelayCommand(value => SelectedCameraId = value as string, _ => !_disposed);
        // 카메라를 고르고 그 카메라의 고정을 풀어 마지막 촬영을 본다.
        ShowLastCaptureCommand = new RelayCommand(value =>
        {
            if (value is not string cameraId) return;
            SelectedCameraId = cameraId;
            Frames.ShowLatest(cameraId);
        }, _ => !_disposed, useCommandManagerRequery: false);
        ShowInputOutputCommand = new RelayCommand(value => IsHeightDataView = value as string == "height", value => !_disposed && (value as string != "height" || CanShowHeightData));
        OpenGhostPreviewCommand = new RelayCommand(_ => OpenGhostPreview(), _ => CanOpenGhostPreview);
        ApplyCalculatedFovCommand = new RelayCommand(_ => ApplyCameraLens(null, null), _ => !_disposed && CanEditCameraMount && IsSelectedCameraFovCalculatedDifferent);
        CameraDiagramFixCommand = new RelayCommand(_ => ApplySideDiagramFix(), _ => !_disposed && CanEditCameraMount && HasSideDiagramFix);
    }

    // 옆 모습 도식의 "시야가 제품 밖" 고침 단추(spec5 R5ZX6). 고정 = 카메라 위치 X · Y와 보는 점 Y를 제품 중심으로, 축 장착 = 카메라 오프셋만 바꾼다.
    public ICommand CameraDiagramFixCommand { get; }

    // 판정 규칙(NG 면적 기준) 미리보기 · 레시피 적용(spec5 R234). 처음 쓸 때 만들고, 프레젠테이션이 갱신될 때 Refresh로 선택 카메라 · 레시피 값을 따라간다.
    private CameraJudgeRuleViewModel? _judgeRule;
    private CameraRoiPreviewViewModel? _roiPreview;
    public CameraJudgeRuleViewModel JudgeRule => _judgeRule ??= CreateJudgeRule();

    // 시안 r50RuleFooter(H:10968)는 판정 규칙 아래에 [레시피에 적용] · [기준 복원] · 상태 글을 한 벌만 둔다.
    // 3단계의 변동 슬라이더는 시안과 달리 레시피(수치 촬영 설정)에 저장되는 값이라, 이 바닥이 변동 초안(CaptureEditor)도 함께 저장 · 복원한다.
    private CameraJudgeRuleViewModel CreateJudgeRule()
    {
        var rule = new CameraJudgeRuleViewModel(() => SelectedVirtualCamera, _applyDefinitionChange, () => CanEditCameraMount && !_isEditLockedByRun(), _setStatus, _markProjectChanged)
        {
            IsVariationDraftPending = () => IsVariationDraftPending,
            // 적용 직후의 Status는 투영 갱신(RefreshAppliedSettings) 전까지 "미적용"으로 남을 수 있어, 성공 여부는 검증 오류로만 본다.
            ApplyVariationDraft = () =>
            {
                if (!CaptureEditor.ApplyCommand.CanExecute(null)) return false;
                CaptureEditor.ApplyCommand.Execute(null);
                return !CaptureEditor.HasError;
            },
            RestoreVariationDraft = () =>
            {
                if (CaptureEditor.RevertCommand.CanExecute(null)) CaptureEditor.RevertCommand.Execute(null);
            }
        };
        CaptureEditor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CameraCaptureEditorViewModel.Status) or nameof(CameraCaptureEditorViewModel.HasError) or nameof(CameraCaptureEditorViewModel.Enabled))
                rule.NotifyVariationDraftChanged();
        };
        return rule;
    }

    // 변동 초안이 레시피 값과 다르거나 마지막 적용이 검증에서 막힌 상태. CameraCaptureEditorViewModel은 초안 비교(IsCurrentDraftClean)를
    // 공개하지 않고 Status 문구("미리보기 변경됨 (미적용)")로만 드러내므로 그 문구로 읽는다. 수치 촬영이 꺼진 카메라(Enabled=false)는
    // 이전 변동 구역 바닥처럼 적용 대상이 아니다(그 경우 적용이 수치 촬영 설정을 지운다).
    private bool IsVariationDraftPending => IsVariationDraftPendingIn(CaptureEditor);

    private static bool IsVariationDraftPendingIn(CameraCaptureEditorViewModel editor) => editor.Enabled
        && (editor.HasError || editor.Status == OpenVisionLanguageService.T("S1Z.HeightSim.SyncPending"));

    /// <summary>
    /// 역할 실습 R1(웨이퍼, 2026-12-06) D5: [실행 입력으로 사용]을 누를 때 적용 전 변동 초안(프리셋 · 슬라이더)이 있으면 보이는 픽셀은 그 초안을 담고 있지 않다.
    /// 합성 이미지 소스면 초안을 레시피에 적용해 다음 촬영부터 결함 · 편차가 들어가게 하고, 다른 소스(이미지 세트 등)면 적용해도 실행 입력이 바뀌지 않으므로 적용하지 않고 안내만 한다.
    /// null = 적용할 초안 없음(호출자가 보이는 영상을 고정), true = 적용함, false = 적용하지 않음(호출자 알림으로 거부 사유를 전달한다).
    /// </summary>
    internal static bool? ApplyPendingVariationForRunInput(CameraCaptureEditorViewModel editor, VirtualCameraDefinition? camera, Action<string, string?, Action?>? notify)
    {
        if (camera is null || !IsVariationDraftPendingIn(editor)) return null;
        if (CameraImageSourceKindResolver.From(camera) != CameraImageSourceKind.Synthetic)
        {
            notify?.Invoke(OpenVisionLanguageService.T("Camera.FixedRun.DraftNotInFrame"), null, null);
            return false;
        }
        if (!editor.ApplyCommand.CanExecute(null))
        {
            notify?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null);
            return false;
        }
        editor.ApplyCommand.Execute(null);
        if (editor.HasError)
        {
            notify?.Invoke(editor.Status, null, null);
            return false;
        }
        notify?.Invoke(OpenVisionLanguageService.T("Camera.FixedRun.DraftApplied"), null, null);
        return true;
    }
    public CameraRoiPreviewViewModel RoiPreview => _roiPreview ??= new(this);

    // 3D 높이맵 편차 · 판정 시뮬레이터(spec5 3D 컨트롤). 처음 쓸 때 만들고, 카메라 · 프레임 선택이 바뀔 때 Refresh로 원본 높이를 다시 읽는다. 픽셀 간격 = 설정 시야 ÷ 프레임 가로.
    private CameraHeightSimulatorViewModel? _heightSimulator;
    public CameraHeightSimulatorViewModel HeightSimulator => _heightSimulator ??= CreateHeightSimulator();

    private CameraHeightSimulatorViewModel CreateHeightSimulator()
    {
        var simulator = new CameraHeightSimulatorViewModel(() => IsSelectedCamera3D, () => Frames.NumericalInput,
            () => SelectedVirtualCamera?.Camera?.NumericalInput is { } settings && Frames.NumericalInput is { Frame.Width: > 0 } input ? settings.FieldOfView / input.Frame.Width : null,
            () => SelectedVirtualCamera, _applyDefinitionChange, () => CanEditCameraMount && !_isEditLockedByRun(), _setStatus, _markProjectChanged);
        simulator.PropertyChanged += OnOriginalInspectionModeChanged;
        return simulator;
    }

    private sealed record OriginalInspectionSource(CameraCaptureFrameKey Key, string SessionId, long Revision,
        long Generation, long SelectionRevision, NumericalCameraInput Input, double PitchX, double PitchY,
        double AreaMm2, CameraImageRoi? Roi);

    private OriginalInspectionSource? _originalInspectionSource;
    private CameraOriginalInspectionResult? _originalInspectionResult;

    public ICommand InspectOriginalCommand { get; }

    public bool IsOriginalInspectionMode => _heightSimulator?.Show2DCaptureOriginal == true
        && !IsSelectedCamera3D && SelectedVirtualCamera?.Camera is not null && CaptureEditor.SavedProviderIsBuiltIn;

    public CameraOriginalInspectionResult? OriginalInspectionResult => _originalInspectionResult;
    public bool ShowOriginalInspectionResult => IsOriginalInspectionMode && OriginalInspectionResult is not null;

    public string OriginalInspectionResultText
    {
        get
        {
            if (OriginalInspectionResult is not { } result) return string.Empty;
            string outcome = result.Judgment.Outcome switch
            {
                Gray8AreaJudgmentOutcome.Pass => OpenVisionLanguageService.T("Shell.ResultPass"),
                Gray8AreaJudgmentOutcome.Fail => OpenVisionLanguageService.T("Shell.ResultFail"),
                _ => OpenVisionLanguageService.T("ImgBatch.NotMeasured")
            };
            string area = result.Judgment.Outcome is Gray8AreaJudgmentOutcome.Pass or Gray8AreaJudgmentOutcome.Fail
                ? $" · {result.Judgment.DefectAreaSquareMillimeters.ToString("0.###", CultureInfo.CurrentCulture)} mm²"
                : string.Empty;
            return outcome + area;
        }
    }

    public string OriginalInspectionTooltip => ReadOriginalInspectionSource(Frames.InspectionInput) is not null
        ? OpenVisionLanguageService.T("S1X.HeightSim.InspectOriginal")
        : OpenVisionLanguageService.T("Camera.FrameInspectionUnavailable");

    private OriginalInspectionSource? ReadOriginalInspectionSource(object? parameter)
    {
        if (_disposed || _sessionCloseRequested || _lastProjection is not { IsRunning: false, IsApplyingProject: false, IsRuntimeDefinitionDirty: false }
            || IsSelectedCamera3D || Frames.IsDisplayedArchived
            || parameter is not CameraCaptureSelection requested
            || Frames.InspectionInput is not { IsPayloadValidated: true, Capture: { ImageError: null, PixelFormat: "Gray8", Pixels: { } payload } capture } selected
            || requested.Key != selected.Key || requested.SessionId != selected.SessionId
            || requested.DocumentRevision != selected.DocumentRevision || requested.RuntimeGeneration != selected.RuntimeGeneration
            || requested.SelectionRevision != selected.SelectionRevision
            || SelectedVirtualCamera is not { Camera.NumericalInput.InputKind: NumericalCameraInputKind.Image2D } device
            || !CaptureEditor.SavedProviderIsBuiltIn || device.Id != selected.Key.CameraId)
            return null;

        var snapshot = _currentSnapshotAccessor();
        var session = _sessionIdentityAccessor();
        if (snapshot.ProjectId != selected.Key.ProjectId || snapshot.RuntimeGeneration != selected.RuntimeGeneration
            || session.SessionId != selected.SessionId || session.DocumentRevision != selected.DocumentRevision
            || snapshot.Cameras.FirstOrDefault(camera => camera.Id == device.Id) is not { State: VirtualCameraState.FrameReady, Result: { } result } current
            || current.CurrentAcquisitionId != selected.Key.AcquisitionId || result.AcquisitionId != selected.Key.AcquisitionId
            || (result.NumericalInput ?? current.NumericalInput) is not { Frame: { PixelFormat: "Gray8", Width: >= 2 and <= 4096, Height: >= 2 and <= 4096 } frame } input
            || Frames.NumericalInput?.Frame != frame || selected.Key.FrameId != frame.FrameId
            || !string.Equals(selected.Key.Hash, frame.ContentSha256, StringComparison.OrdinalIgnoreCase)
            || payload.Length != frame.Width * frame.Height)
            return null;

        double pitchX = input.MillimetersPerPixelX, pitchY = input.MillimetersPerPixelY;
        var applied = device.Camera!.ImageJudgment;
        double area = applied?.MaxDefectAreaSquareMillimeters ?? CameraJudgeRuleViewModel.DefaultAreaMm2;
        var roi = applied?.Roi2D;
        if (!IsPositiveFinite(pitchX) || !IsPositiveFinite(pitchY) || !IsPositiveFinite(area)
            || roi is not null && (roi.PixelFormat != "Gray8" || !roi.IsValid() || roi.FrameWidth != frame.Width || roi.FrameHeight != frame.Height))
            return null;

        return new(selected.Key, selected.SessionId, selected.DocumentRevision, selected.RuntimeGeneration,
            selected.SelectionRevision, input, pitchX, pitchY, area, roi);
    }

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;

    private async Task InspectOriginalAsync(object? parameter)
    {
        if (!IsOriginalInspectionMode || ReadOriginalInspectionSource(parameter) is not { } source
            || Frames.InspectionInput?.Capture.Pixels is not { } selected)
            return;

        // The runtime owns this immutable buffer. Match it to the current bound capture before measuring it.
        byte[] pixels = source.Input.CopyBytes();
        if (!pixels.AsSpan().SequenceEqual(selected)
            || !string.Equals(Convert.ToHexString(SHA256.HashData(pixels)), source.Key.Hash, StringComparison.OrdinalIgnoreCase))
            return;

        var frame = source.Input.Frame;
        var judgment = await Task.Run(() => Gray8AreaJudge.Judge(pixels, frame.Width, frame.Height,
            source.PitchX, source.PitchY, source.AreaMm2, source.Roi));
        if (!IsOriginalInspectionMode || ReadOriginalInspectionSource(parameter) != source)
            return;

        _originalInspectionSource = source;
        _originalInspectionResult = new(Guid.NewGuid(), source.Key, source.Generation,
            source.PitchX, source.PitchY, source.AreaMm2, source.Roi, judgment);
        NotifyOriginalInspectionResultChanged();
    }

    private void OnOriginalInspectionModeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CameraHeightSimulatorViewModel.Show2DCaptureOriginal))
            RefreshOriginalInspection();
    }

    private void OnOriginalInspectionProviderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CameraCaptureEditorViewModel.SavedProviderIsBuiltIn))
            RefreshOriginalInspection();
    }

    private void RefreshOriginalInspection()
    {
        if (_originalInspectionSource is { } prior && ReadOriginalInspectionSource(Frames.InspectionInput) != prior)
        {
            _originalInspectionSource = null;
            _originalInspectionResult = null;
            NotifyOriginalInspectionResultChanged();
        }
        else
            OnPropertyChanged(nameof(ShowOriginalInspectionResult));
        OnPropertyChanged(nameof(IsOriginalInspectionMode));
        OnPropertyChanged(nameof(OriginalInspectionTooltip));
        ((AsyncRelayCommand)InspectOriginalCommand).RaiseCanExecuteChanged();
    }

    private void NotifyOriginalInspectionResultChanged()
    {
        OnPropertyChanged(nameof(OriginalInspectionResult));
        OnPropertyChanged(nameof(OriginalInspectionResultText));
        OnPropertyChanged(nameof(ShowOriginalInspectionResult));
    }

    // 렌즈 f가 있고 시야가 계산값(WD × 7.2 ÷ f, WD × 5.4 ÷ f)과 다를 때만 쓴다. 렌즈 선택과 같은 경로라 편집 이력은 1건이다.
    public ICommand ApplyCalculatedFovCommand { get; }

    internal event Action<string>? ProjectImageSourceApplied;
    public string LatencyDeadlineText
    {
        get
        {
            var demo = LatencyPassThroughDemo.From(_projectAccessor(), SelectedCameraId);
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Vision.Latency.Deadline"),
                demo.Speed, demo.Distance, demo.DeadlineMs);
        }
    }

    public CameraImageSourceEditorViewModel ImageSourceEditor { get; }
    public CameraCaptureEditorViewModel CaptureEditor { get; }

    /// <summary>F1 [실행 입력으로 사용]: 미리보기의 현재 픽셀을 고정 실행 영상으로 지정한다. 차단 상태면 토스트만 띄운다.</summary>
    public ICommand UseAsRunInputCommand { get; }

    /// <summary>F3 [이전 소스로 복원].</summary>
    public ICommand RestorePreviousSourceCommand { get; }

    /// <summary>[실행 입력으로 사용]은 2D 촬영 조건 미리보기에서만 보인다: 보관 원본 · 높이 데이터 보기에서는 숨기고, 내장 파일 예제는 A6 안내를 위해 보인다.</summary>
    public bool IsUseAsRunInputVisible => !_disposed && HasCaptureGeneration && SelectedVirtualCamera?.Camera is { } camera && !Frames.IsDisplayedArchived && !IsHeightDataView
        && (CameraImageSourceKindResolver.From(camera) == CameraImageSourceKind.FileExample || Frames.NumericalInput is { Frame.PixelFormat: "Gray8" });

    // 저장된 camera.Inspection 기준 판정 이름만(꼬리 문구 없음). 이름 키는 CaptureEditor.InspectionSummaryText와 같다.
    private string InspectionJudgeName => OpenVisionLanguageService.T((SelectedVirtualCamera?.Camera?.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn) switch
    {
        CameraInspectionProvider.None => "Camera.InspectionSummary.None",
        CameraInspectionProvider.External2D => "IntegrationWizard.JudgeExternal2D",
        CameraInspectionProvider.External3D => "Camera.InspectionSummary.External3D",
        _ => "IntegrationWizard.JudgeBuiltIn"
    });

    /// <summary>2D 컨트롤 부제(고정 입력 상태 3가지). 이미지 세트 모듈이 없으면 고정 입력도 없어 빈 글이다.</summary>
    public string VariationSubtitleText => ImageSets?.VariationSubtitleText ?? string.Empty;

    // 고정 지정 때의 편차 스냅샷과 비교할 현재 값: 변동 슬라이더 6개(밝기 Gain · 노이즈 σ · Blur · X/Y 이동 · 회전)의 Value.
    private string VariationSignature() => string.Join("|", CaptureEditor.VariationParameters.Select(static parameter => parameter.Value));

    private CaptureParameterEditor[] _watchedVariation = [];

    private void WatchVariationParameters()
    {
        foreach (var parameter in _watchedVariation) parameter.PropertyChanged -= OnVariationValueChanged;
        _watchedVariation = [.. CaptureEditor.VariationParameters];
        foreach (var parameter in _watchedVariation) parameter.PropertyChanged += OnVariationValueChanged;
    }

    private void OnVariationValueChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CaptureParameterEditor.Value))
        {
            CaptureEditor.NotifyVariationDraftChanged();
            OnPropertyChanged(nameof(VariationSubtitleText));
        }
    }

    /// <summary>F3 상태 띠 한 줄. 검사 판정 이름은 저장된 판정 방식 이름만 쓴다(InspectionJudgeName).</summary>
    // 픽셀 해시 대신 고정 번호를 보인다(내부 ID 화면 노출 금지, 역할 실습 R1).
    public string RunInputStatusText => ImageSets?.FixedRunNumber is { } fixedNumber
        ? string.Format(OpenVisionLanguageService.T("Camera.FixedRun.StatusFixed"), fixedNumber, InspectionJudgeName)
        : string.Format(OpenVisionLanguageService.T(HasImageSets ? "Camera.FixedRun.StatusNone" : "Camera.RunInputSource"), RunInputSourceName);

    private bool CanUseAsRunInput() =>
        !_sessionCloseRequested && IsUseAsRunInputVisible && ImageSets!.CanUseFrameAsRunInput(SelectedCameraId)
        && (HasRunInputFileExample || ReadSelectedRunInput() is not null);

    private bool HasRunInputFileExample => SelectedVirtualCamera?.Camera is { } camera
        && CameraImageSourceKindResolver.From(camera) == CameraImageSourceKind.FileExample;

    private (CameraCaptureSelection Selection, NumericalCameraInput Input)? ReadSelectedRunInput()
    {
        if (_disposed || _sessionCloseRequested || Frames.IsDisplayedArchived || IsHeightDataView
            || Frames.NumericalInput is not { Frame.PixelFormat: "Gray8" } input
            || Frames.InspectionInput is not { IsPayloadValidated: true, Capture: { ImageError: null, PixelFormat: "Gray8" } } selection
            || selection.Key.CameraId != SelectedCameraId || selection.Key.ProjectId != _projectAccessor().Id
            || selection.Key.FrameId != input.Frame.FrameId
            || !string.Equals(selection.Key.Hash, input.Frame.ContentSha256, StringComparison.OrdinalIgnoreCase))
            return null;

        var session = _sessionIdentityAccessor();
        return selection.SessionId == session.SessionId && selection.DocumentRevision == session.DocumentRevision
            && selection.RuntimeGeneration == _currentSnapshotAccessor().RuntimeGeneration ? (selection, input) : null;
    }

    private Task UseSelectedRunInputAsync()
    {
        if (!CanUseAsRunInput() || ImageSets is not { } imageSets) return Task.CompletedTask;
        if (HasRunInputFileExample) return imageSets.UseFrameAsRunInputAsync(null, null);
        if (ReadSelectedRunInput() is not { } source) return Task.CompletedTask;

        return imageSets.UseFrameAsRunInputAsync(source.Input.CopyEncodedInspectionBytes(),
            () => ReadSelectedRunInput() is { } current && current.Selection.Key == source.Selection.Key
                && current.Selection.RuntimeGeneration == source.Selection.RuntimeGeneration
                && current.Selection.SessionId == source.Selection.SessionId
                && current.Selection.DocumentRevision == source.Selection.DocumentRevision
                && current.Selection.SelectionRevision == source.Selection.SelectionRevision);
    }

    internal void InvalidateUseAsRunInput() =>
        (UseAsRunInputCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();

    public ICommand StartManualCameraControlCommand { get; }

    public ICommand TriggerCameraCommand { get; }
    public ICommand CaptureSceneCommand { get; }
    public ICommand CaptureSampleCommand { get; }

    public ICommand SelectCameraCommand { get; }

    public ICommand ShowLastCaptureCommand { get; }

    public ICommand ShowInputOutputCommand { get; }

    public ICommand OpenGhostPreviewCommand { get; }

    /// <summary>보고 있는 영상의 겹쳐 보기 창을 여는 동작. 작성 도구 모듈이 채운다. 없으면 명령을 쓸 수 없다.</summary>
    internal Action? GhostPreview
    {
        get => _ghostPreview;
        set { _ghostPreview = value; RefreshGhostPreviewAvailability(); }
    }

    /// <summary>유효한 2D 보관 영상을 보고 있을 때만 연다. 높이(3D) 데이터는 영상 투영 미리보기 대상이 아니다.</summary>
    public bool CanOpenGhostPreview => !_disposed && _ghostPreview is not null
        && Frames.HasInspectableFrame && !Frames.HasHeightData && Frames.Image is BitmapSource && !IsSelectedCamera3D;

    internal CameraSelectionWorkflow Selection { get; }

    internal VisionExecutionEvidenceViewModel VisionEvidence => _visionExecutionEvidence;

    internal bool IsDisposed => _disposed;
    public CameraFrameSelectionViewModel Frames { get; }

    public string CameraCountText => _projectAccessor().Devices
        .Count(device => device.Kind == DeviceKind.Camera)
        .ToString(System.Globalization.CultureInfo.InvariantCulture);

    public bool HasVirtualCamera => _projectAccessor().Devices.Any(device => device.Kind == DeviceKind.Camera);

    public IReadOnlyList<DeviceDefinition> VirtualCameras
    {
        get
        {
            var rows = _projectAccessor().Devices.Where(device => device.Kind == DeviceKind.Camera)
                .Select(device => (Device: device, device.Id, device.Name, InputKind: device.Camera?.NumericalInput?.InputKind)).ToArray();
            if (!rows.SequenceEqual(_virtualCameraRows))
            {
                _virtualCameraRows = rows;
                _virtualCameras = rows.Select(row => row.Device).ToArray();
            }
            return _virtualCameras;
        }
    }

    public DeviceDefinition? SelectedVirtualCamera => Selection.SelectedVirtualCamera;

    public IReadOnlyList<CameraSequenceStepReference> CurrentAcquisitionSteps
    {
        get
        {
            var rows = BuildStepReferences(includeInspection: false);
            if (!rows.SequenceEqual(_acquisitionStepReferences)) _acquisitionStepReferences = rows;
            return _acquisitionStepReferences;
        }
    }

    public IReadOnlyList<CameraSequenceStepReference> CurrentCaptureWorkSteps
    {
        get
        {
            var rows = BuildStepReferences(includeInspection: true);
            if (!rows.SequenceEqual(_captureWorkStepReferences)) _captureWorkStepReferences = rows;
            return _captureWorkStepReferences;
        }
    }

    private CameraSequenceStepReference[] BuildStepReferences(bool includeInspection)
    {
        var project = _projectAccessor();
        return SelectedVirtualCamera is null ? [] : project.Sequences
            .SelectMany(sequence => sequence.Steps.Select((step, index) => (Sequence: sequence, Step: step, Order: index + 1)))
            .Where(item => item.Step.TargetId == SelectedCameraId && (item.Step.Action == SequenceStepAction.TriggerCamera
                || includeInspection && item.Step.Action == SequenceStepAction.WaitVisionResult))
            .Select(item => new CameraSequenceStepReference(project.Id, SelectedCameraId!, item.Sequence.Id, item.Step.Id, item.Sequence.Name,
                OpenVisionLanguageService.TUserText("sequence", $"{item.Sequence.Id}.step.{item.Step.Id}.name", item.Step.Name), item.Order)).ToArray();
    }

    // 스냅샷마다 화면 알림이 나가므로 내용이 같으면 같은 목록을 돌려준다(콤보 상자 항목을 매번 새로 만들지 않게).
    public IReadOnlyList<CameraExecutionInputItem> CurrentCameraInputs
    {
        get
        {
            var next = _executionInputs.Where(item => item.InputCount > 0).ToArray();
            if (!next.SequenceEqual(_currentCameraInputs)) _currentCameraInputs = next;
            return _currentCameraInputs;
        }
    }
    private CameraExecutionInputItem[] _currentCameraInputs = [];

    public bool HasCurrentCameraInputs => _executionInputs.Any(item => item.InputCount > 0);

    public CameraExecutionInputItem? SelectedExecutionInput => _executionInputs.FirstOrDefault(item => item.Id == SelectedCameraId);

    public bool HasSelectedCameraInput => SelectedExecutionInput?.InputCount > 0;

    public string CurrentInputSummaryText => _executionSnapshot?.ProjectId is null || _lastProjection?.IsApplyingProject == true
        ? OpenVisionLanguageService.T("Camera.InputOriginUnavailable")
        : _executionSnapshot.ProjectId != _projectAccessor().Id
            ? OpenVisionLanguageService.T("Camera.InputForeignRuntime")
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Camera.CurrentInputsSummary"),
                _executionSnapshot.RuntimeGeneration, _executionInputs.Sum(item => item.InputCount), _executionInputs.Count);

    public string SelectedInputStateText => (SelectedExecutionInput?.StateText ?? OpenVisionLanguageService.T("Camera.InputNotAcquired"))
        + (HasSelectedCameraInput && _lastProjection?.Snapshot?.Result is not null ? $" · {CurrentCameraResultSourceText}" : string.Empty);
    public string SelectedInputContextText => HasSelectedCameraInput && CurrentCameraCaptureOriginText.Length > 0
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Camera.CaptureContext"),
            SelectedExecutionInput?.ContextText ?? "—", CurrentCameraCaptureOriginText)
        : SelectedExecutionInput?.ContextText ?? "—";
    public string SelectedInputStepContextText => SelectedExecutionInput?.StepContextText ?? "—";
    public string SelectedInputAcquisitionText => SelectedExecutionInput?.AcquisitionText ?? "—";
    public string? CurrentInputImagePath => HasSelectedCameraInput ? CurrentCameraImagePath : null;

    /// <summary>
    /// 카메라 이름 옆 보조 글: 장치 ID(device.camera-1) 대신 화면 태그(CAM-01 · HMS-01, 시안 장치 꼬리표). 태그가 없는 종류면 빈 글.
    /// 사용자 지시 2026-12-03. 장치 ID는 도움말(ToolTip)에만 둔다.
    /// </summary>
    /// <summary>시안 v24(8차) 3. 비전 설정 영상 머리의 카메라 선택: "이름 · 화면 태그"(내부 장치 ID는 쓰지 않는다).</summary>
    public IReadOnlyList<CameraChoice> CameraChoices
    {
        get
        {
            var project = _projectAccessor();
            if (_presentationReadMemoActive && ReferenceEquals(_choicesMemoProject, project)) return _cameraChoices;
            var choices = VirtualCameras.Select(device => new CameraChoice(device.Id, ScreenNames.Device(project, device.Id))).ToArray();
            // 내용이 같으면 같은 목록을 돌려준다(알림마다 콤보 상자 항목이 다시 만들어져 선택이 깜박이지 않게).
            if (!choices.SequenceEqual(_cameraChoices)) _cameraChoices = choices;
            if (_presentationReadMemoActive) _choicesMemoProject = project;
            return _cameraChoices;
        }
    }
    private CameraChoice[] _cameraChoices = [];

    /// <summary>시안 v24(8차) 카메라 선택 옆 문제 표시. 규칙은 <see cref="CameraSetupProblems"/>(적용된 값 기준).</summary>
    public IReadOnlyList<(string Short, string Detail)> SelectedCameraProblems =>
        SelectedVirtualCamera is { } device
            ? CameraSetupProblems.For(_projectAccessor(), device).Select(problem => (problem.Short, problem.Detail)).ToArray()
            : [];

    /// <summary>시안 v24 [문제 목록](활동 막대 · 상태 줄): 모든 카메라의 문제(적용된 설정 기준, 상태 줄 n). 누르면 1. 장비 배치의 그 칸으로 간다(칸이 없으면 3. 비전 설정).</summary>
    // 스냅샷마다 알림이 나가므로 내용이 같으면 같은 목록을 돌려준다.
    public IReadOnlyList<CameraSetupProblem> ProjectCameraProblems
    {
        get
        {
            var project = _projectAccessor();
            if (_presentationReadMemoActive && ReferenceEquals(_problemsMemoProject, project)) return _projectCameraProblems;
            var next = CameraSetupProblems.ForProject(project);
            // 기록 자동 비교는 Fixes 목록을 참조로 비교해 늘 다르다고 본다. 화면에 보이는 값으로 비교한다.
            static string Key(CameraSetupProblem problem) => string.Join("\u001f", problem.CameraId, problem.Key, problem.Short, problem.Detail, string.Join("\u001e", problem.Fixes.Select(fix => fix.Label + "\u001d" + fix.Note)));
            if (!next.Select(Key).SequenceEqual(_projectCameraProblems.Select(Key))) _projectCameraProblems = next.ToArray();
            if (_presentationReadMemoActive) _problemsMemoProject = project;
            return _projectCameraProblems;
        }
    }
    private CameraSetupProblem[] _projectCameraProblems = [];
    public int ProjectProblemCount => ProjectCameraProblems.Count;
    public string ProjectProblemCountText => string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Problems.Count"), ProjectProblemCount);

    private readonly CameraProblemListTracker _problemListTracker = new();
    private IReadOnlyList<CameraProblemRow> _problemListRows = [];

    /// <summary>시안 v24 E17 [문제 목록] 팝업의 행(문제 있음 · 적용하면 해결 · 해결됨). 목록을 열 때 <see cref="RefreshProblemListRows"/>로 다시 만든다.</summary>
    public IReadOnlyList<CameraProblemRow> ProblemListRows => _problemListRows;
    public bool HasProblemListRows => _problemListRows.Count > 0;

    /// <param name="draftFor">카메라 장치 ID → 장비 속성 초안(칸 ID → 글). 초안이 없으면 null. 팝업은 다른 곳을 누르면 닫히므로 열 때 한 번 계산하면 된다.</param>
    public void RefreshProblemListRows(Func<string, IReadOnlyDictionary<string, string>?> draftFor)
    {
        var project = _projectAccessor();
        IReadOnlyList<CameraSetupProblem>? DraftProblems(string cameraId) =>
            draftFor(cameraId) is { Count: > 0 } draft && project.Devices.FirstOrDefault(device => device.Id == cameraId) is { } device
                ? CameraSetupProblems.Evaluate(project, device, draft)
                : null;
        _problemListRows = _problemListTracker.Build(CameraSetupProblems.ForProject(project), DraftProblems);
        OnPropertyChanged(nameof(ProblemListRows));
        OnPropertyChanged(nameof(HasProblemListRows));
    }

    public bool HasSelectedCameraProblems => SelectedCameraProblems.Count > 0;

    /// <summary>한 건이면 그 짧은 이름, 여러 건이면 "문제 n건 · 첫 이름".</summary>
    public string SelectedCameraProblemText => SelectedCameraProblems switch
    {
        [] => string.Empty,
        [var one] => one.Short,
        var many => string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Vision.Problem.Many"), many.Count, many[0].Short)
    };

    public string SelectedCameraProblemTip => string.Join(Environment.NewLine, SelectedCameraProblems.Select(problem => problem.Detail));

    public string SelectedCameraTagText => SelectedCameraId is { } cameraId
        ? DeviceDisplayTag.ForDevices(_projectAccessor()).GetValueOrDefault(cameraId, string.Empty) : string.Empty;

    public string? SelectedCameraId
    {
        get => Selection.SelectedCameraId;
        set
        {
            if (_disposed)
            {
                return;
            }

            Selection.SelectVirtualCamera(value);
        }
    }

    // 스냅샷마다 알림이 나간다. 내용이 같으면 같은 목록을 돌려줘 이 목록에 묶인 선택 상자가 항목 · 컬렉션 뷰를 매번 새로 만들지 않게 한다.
    public IReadOnlyList<string> CurrentCameraRecipes
    {
        get
        {
            var recipes = Selection.CurrentCameraRecipes;
            if (!recipes.SequenceEqual(_currentCameraRecipes)) _currentCameraRecipes = recipes;
            return _currentCameraRecipes;
        }
    }
    private IReadOnlyList<string> _currentCameraRecipes = [];

    public string? SelectedCameraRecipe
    {
        get => Selection.SelectedCameraRecipe;
        set
        {
            if (_disposed)
            {
                return;
            }

            Selection.SelectCameraRecipe(value);
        }
    }

    // 역할 실습 R1(2026-12-06): 엔진 스냅샷 · 장치 정의 이름("2D Camera 1")은 장치를 넣을 때의 기본 이름이라, 상태 줄 "장면 선택"에
    // 사용자가 장비 배치에서 지은 이름이 보이지 않았다. 레시피에 있는 카메라는 화면 이름 규칙(ScreenNames.DeviceName, 묶인 부품 이름)을 쓴다.
    public string CurrentCameraName
    {
        get
        {
            var project = _projectAccessor();
            var id = _presentation.CurrentCameraId ?? project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.Camera)?.Id;
            return id is not null && project.Devices.Any(device => device.Id == id) ? ScreenNames.DeviceName(project, id) : _presentation.CurrentCameraName;
        }
    }
    public string CurrentCameraStateText => _presentation.CurrentCameraStateText;
    public string CurrentCameraResultText => _presentation.CurrentCameraResultText;
    public string CurrentCameraFrameText => _presentation.CurrentCameraFrameText;
    /// <summary>'프레임' 줄 도움말의 원래 촬영 ID. 줄 글(CurrentCameraFrameText)은 "촬영 N"이다.</summary>
    public string? CurrentCameraFrameIdTip => _presentation.CurrentCameraFrameIdTip;
    public string CurrentCameraExposureTicksText => _presentation.CurrentCameraExposureTicksText;
    public string CurrentCameraTransferTicksText => _presentation.CurrentCameraTransferTicksText;
    public string CurrentCameraSourceText => _presentation.CurrentCameraSourceText;
    public string CurrentCameraSourceModeText => _presentation.CurrentCameraSourceModeText;
    // 수치 입력 레시피 이름 "default"는 앱이 처음 만들 때 넣는 저장 값이다. 화면에는 시퀀스 촬영 스텝과 같은 "기본"(Seq.RecipeDefault)으로 보인다(시각 QA I-05, 2026-12-05).
    public string CurrentCameraInputKindText => SelectedVirtualCamera?.Camera?.NumericalInput is { } settings
        ? string.Format(OpenVisionLanguageService.T("Camera.AppliedNumericalInput"),
            settings.InputKind switch { NumericalCameraInputKind.Image2D => OpenVisionLanguageService.T("Camera.TwoDImage"), NumericalCameraInputKind.HeightMap3D => OpenVisionLanguageService.T("Camera.HeightMap3D"), _ => settings.InputKind.ToString() },
            string.Equals(settings.RecipeName, "default", StringComparison.OrdinalIgnoreCase) ? OpenVisionLanguageService.T("Seq.RecipeDefault") : settings.RecipeName,
            settings.Version, settings.ConfirmedVersion)
        : _presentation.CurrentCameraInputKindText;
    public string SelectedCameraViewText => (SelectedVirtualCamera?.Camera?.Geometry?.View ?? CameraViewDirection.Top) switch
    {
        CameraViewDirection.Bottom => OpenVisionLanguageService.T("Vision.CardViewBottom"), CameraViewDirection.Front => OpenVisionLanguageService.T("S1C.ViewFront"), CameraViewDirection.Back => OpenVisionLanguageService.T("S1C.ViewBack"),
        CameraViewDirection.Left => OpenVisionLanguageService.T("S1C.ViewLeft"), CameraViewDirection.Right => OpenVisionLanguageService.T("S1C.ViewRight"), _ => OpenVisionLanguageService.T("Vision.CardViewTop")
    };
    // 측면 카메라(앞 · 뒤 · 좌 · 우): 위치 칸 title과 "카메라 Y를 따라감" 표시에 쓴다.
    private bool IsSelectedCameraSideView => SelectedVirtualCamera?.Camera?.Geometry?.View is CameraViewDirection.Front or CameraViewDirection.Back or CameraViewDirection.Left or CameraViewDirection.Right;
    public string? SelectedCameraSidePositionTip => IsSelectedCameraSideView ? OpenVisionLanguageService.T("S1C.SidePositionTip") : null;
    public bool IsSelectedCameraLookYFollowing => IsSelectedCameraSideView && !IsSelectedCameraLookYOffMount;
    public string SelectedCameraLookYFollowText => OpenVisionLanguageService.T("S1C.LookYFollows");
    public bool CanEditCameraMount => !_disposed && SelectedVirtualCamera?.Camera is not null && _canEditMount();
    // 축 이름은 ScreenNames.AxisName(활성 배치에 묶인 스테이지 부품이 하나면 장비 배치에서 바꾼 그 부품 이름, 아니면 축 정의 이름). 저장값은 축 ID 그대로.
    public IReadOnlyList<LayoutPropertyOption> CameraMountAxisOptions
    {
        get
        {
            var project = _projectAccessor();
            return new[] { new LayoutPropertyOption(string.Empty, OpenVisionLanguageService.T("Vision.CardAxisNone")) }
                .Concat(project.Axes.Select(axis => new LayoutPropertyOption(axis.Id, ScreenNames.AxisName(project, axis.Id)))).ToArray();
        }
    }
    public string SelectedCameraMountAxisId
    {
        get => SelectedVirtualCamera?.Camera?.Geometry?.AxisId ?? string.Empty;
        set { if (value is not null && value != SelectedCameraMountAxisId) ApplyCameraMount(value, null, null); }
    }
    public bool IsSelectedCameraAxisMounted => SelectedCameraMountAxisId.Length > 0;

    public bool IsCaptureSpotCountVisible
    {
        get
        {
            if (IsSelectedCameraAxisMounted) return true;
            if (SelectedVirtualCamera?.Camera is not { } camera) return false;
            var project = _projectAccessor();
            var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
            var part = layout?.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Camera && item.BehaviorBindingId == SelectedCameraId);
            return part?.UnitId is { } id && project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == id) is { } unit
                && UnitSequenceGenerator.MovingJigStage(layout!.Components, unit, part, camera) is not null;
        }
    }
    private int CaptureSpotCount => SelectedVirtualCamera?.Camera?.CaptureSpotCount is (2 or 4 or 6 or 9) and var count ? count : 1;
    public bool IsCaptureSpot1 { get => CaptureSpotCount == 1; set { if (value) SetCaptureSpotCount(1); } }
    public bool IsCaptureSpot2 { get => CaptureSpotCount == 2; set { if (value) SetCaptureSpotCount(2); } }
    public bool IsCaptureSpot4 { get => CaptureSpotCount == 4; set { if (value) SetCaptureSpotCount(4); } }
    public bool IsCaptureSpot6 { get => CaptureSpotCount == 6; set { if (value) SetCaptureSpotCount(6); } }
    public bool IsCaptureSpot9 { get => CaptureSpotCount == 9; set { if (value) SetCaptureSpotCount(9); } }
    private string _captureSpotPitchError = string.Empty;
    public string CaptureSpotPitchErrorText => _captureSpotPitchError;
    public bool HasCaptureSpotPitchError => _captureSpotPitchError.Length > 0;
    public bool IsCaptureSpotPitchVisible => IsCaptureSpotCountVisible && CaptureSpotCount > 1;
    public string CaptureSpotPitchXText
    {
        get => SelectedVirtualCamera?.Camera?.CaptureSpotPitchX is { } pitch ? Num(pitch) : string.Empty;
        set => SetCaptureSpotPitch(value, x: true);
    }
    public string CaptureSpotPitchYText
    {
        get => SelectedVirtualCamera?.Camera?.CaptureSpotPitchY is { } pitch ? Num(pitch) : string.Empty;
        set => SetCaptureSpotPitch(value, x: false);
    }
    // 위치 수가 4 · 9인데 카메라를 싣는 축들이 모두 같은 방향이면 격자가 한 줄로 줄어든다는 안내(R5ZS7). [둘째 축 방향을 Y로] 단추는 넣지 않았다(축 방향 변경 경로가 이 VM에 없음).
    public CameraCaptureGridCorrection? CaptureGridCorrection
    {
        get
        {
            var project = _projectAccessor();
            var cameraId = SelectedCameraId;
            var layoutId = project.Layouts.Count == 0 ? null : project.Simulation.ActiveLayoutId;
            if (_presentationReadMemoActive && _gridCorrectionMemo is { } memo && ReferenceEquals(memo.Project, project)
                && memo.CameraId == cameraId && memo.LayoutId == layoutId) return memo.Value;
            var layout = project.Layouts.FirstOrDefault(item => item.Id == layoutId) ?? project.Layouts.FirstOrDefault();
            var part = layout?.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Camera && item.BehaviorBindingId == cameraId);
            var correction = CameraCaptureGridCorrection.Find(project, layout, part);
            if (_presentationReadMemoActive) _gridCorrectionMemo = (project, cameraId, layoutId, correction);
            return correction;
        }
    }
    public string CaptureSpotLineNoticeText => CaptureGridCorrection?.Notice ?? string.Empty;
    public bool HasCaptureSpotLineNotice => CaptureSpotLineNoticeText.Length > 0;
    public string CaptureSpotExplainText => OpenVisionLanguageService.T("Vision.SpotExplain");

    internal Func<Action, string, bool>? ApplyCaptureSpotChangeWithNotice { get; set; }

    private void SetCaptureSpotCount(int count)
    {
        if (count == CaptureSpotCount) return;
        ApplyCaptureSpot(camera => camera.CaptureSpotCount = count);
    }

    // 비우면 null(자동), 1~2000 mm 밖 · 숫자 아님은 저장하지 않고 안내한다(R5V12).
    private void SetCaptureSpotPitch(string value, bool x)
    {
        double? pitch = null;
        _captureSpotPitchError = string.Empty;
        if (!string.IsNullOrWhiteSpace(value))
        {
            if (!(NumericExpression.TryEvaluate(value, out var v) && double.IsFinite(v) && v is >= 1 and <= 2000))
            { _captureSpotPitchError = OpenVisionLanguageService.T("Vision.SpotPitchRange"); _setStatus(_captureSpotPitchError); NotifyPresentationChanged(invalidateCommands: false); return; }
            pitch = v;
        }
        if ((x ? SelectedVirtualCamera?.Camera?.CaptureSpotPitchX : SelectedVirtualCamera?.Camera?.CaptureSpotPitchY) == pitch) return;
        var project = _projectAccessor();
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        var unitId = layout?.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Camera && item.BehaviorBindingId == SelectedCameraId)?.UnitId;
        var keepSequence = unitId is not null
            && project.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == unitId && unit.SequenceGeneration is { Enabled: false })
            && project.Sequences.Any(sequence => sequence.UnitId == unitId && sequence.Steps.Count > 0);
        var notice = keepSequence ? OpenVisionLanguageService.T("Vision.SpotPitchKeptSequence") : null;
        ApplyCaptureSpot(camera => { if (x) camera.CaptureSpotPitchX = pitch; else camera.CaptureSpotPitchY = pitch; }, notice);
    }

    // 시퀀스 다시 만들기 · Ctrl+Z 한 번은 호출자가 넘긴 정의 변경 경로(LayoutAuthoringWorkspace.TryApplyDefinitionChange)가 맡는다. 없으면 저장 표시만 한다.
    private void ApplyCaptureSpot(Action<VirtualCameraDefinition> mutate, string? notice = null)
    {
        if (!CanEditCameraMount || SelectedVirtualCamera?.Camera is not { } camera) { NotifyPresentationChanged(invalidateCommands: false); return; }
        if (notice is not null && ApplyCaptureSpotChangeWithNotice is { } applyWithNotice) applyWithNotice(() => mutate(camera), notice);
        else if (_applyDefinitionChange is { } apply) apply(() => mutate(camera));
        else { mutate(camera); _markProjectChanged(); }
        NotifyPresentationChanged(invalidateCommands: false);
    }
    public string SelectedCameraOffsetXText
    {
        get => (SelectedVirtualCamera?.Camera?.Geometry?.OffsetX ?? 0).ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        set => ApplyCameraMount(null, value, null);
    }
    public string SelectedCameraPositionYText
    {
        get => (SelectedVirtualCamera?.MountPosition.Y ?? 0).ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        set => ApplyCameraMount(null, null, value);
    }

    private static string Num(double v) => v.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
    public string SelectedCameraLookYText { get => Num(SelectedVirtualCamera?.Camera?.Geometry?.CenterY ?? 0); set => ApplyCameraGeometry(lookY: value); }
    public string SelectedCameraFovWidthText { get => Num(SelectedVirtualCamera?.Camera?.Geometry?.FieldOfViewWidth ?? 0); set => ApplyCameraGeometry(fovW: value); }
    public string SelectedCameraFovHeightText { get => Num(SelectedVirtualCamera?.Camera?.Geometry?.FieldOfViewHeight ?? 0); set => ApplyCameraGeometry(fovH: value); }
    /// <summary>불량 기준(mm²). 기존 판정 규칙 경로(0.1~500 검사 + 되돌리기 가능한 레시피 적용)를 그대로 쓴다. 틀린 값은 JudgeRule.ErrorText로 알리고 칸은 저장값으로 되돌린다.</summary>
    public string SelectedCameraDefectAreaText
    {
        get => JudgeRule.RecipeAreaMm2.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        set { if (JudgeRule.ApplyPreview(value)) JudgeRule.ApplyToRecipeCommand.Execute(null); OnPropertyChanged(); }
    }
    public string SelectedCameraResolutionWidthText { get => (SelectedVirtualCamera?.Camera?.Geometry?.ResolutionWidth ?? 0).ToString(System.Globalization.CultureInfo.CurrentCulture); set => ApplyCameraGeometry(resW: value); }
    public string SelectedCameraResolutionHeightText { get => (SelectedVirtualCamera?.Camera?.Geometry?.ResolutionHeight ?? 0).ToString(System.Globalization.CultureInfo.CurrentCulture); set => ApplyCameraGeometry(resH: value); }
    public bool IsSelectedCameraLookYOffMount => SelectedVirtualCamera is { } d && Math.Abs((d.Camera?.Geometry?.CenterY ?? 0) - d.MountPosition.Y) > 1e-9;
    public string SelectedCameraLookYTooltip => string.Format(OpenVisionLanguageService.T("Vision.CardLookYOffMountTip"), Num(SelectedVirtualCamera?.MountPosition.Y ?? 0));
    // "카메라 바로 아래" = 보는 점 Y가 장착 Y와 같은 상태. 켜면 보는 점 Y를 장착 Y로 맞추고(기존 ApplyCameraGeometry 한 번), 끄는 값은 따로 없어 안내만 띄우고 체크를 되돌린다.
    public bool IsSelectedCameraLookBelow
    {
        get => SelectedVirtualCamera is not null && !IsSelectedCameraLookYOffMount;
        set
        {
            if (!CanEditCameraMount || SelectedVirtualCamera is null) { NotifyPresentationChanged(invalidateCommands: false); return; }
            if (value) ApplyCameraGeometry(lookY: SelectedCameraPositionYText);
            else { _setStatus(OpenVisionLanguageService.T("S1G.LookBelowUncheckHint")); NotifyPresentationChanged(invalidateCommands: false); }
        }
    }
    // 스캔할 때 움직이는 것: 센서가 축에 장착돼 있으면 센서, 고정이면 제품(요약 한 줄과 같은 규칙).
    public string SelectedCameraScanMoverText => IsSelectedHardwareBeltScan
        ? FindScanBelt()?.Name ?? OpenVisionLanguageService.T("Camera.BeltScan.BeltRequired")
        : OpenVisionLanguageService.T(string.IsNullOrEmpty(SelectedVirtualCamera?.Camera?.Geometry?.AxisId) ? "S1G.ScanMoverProduct" : "S1G.ScanMoverSensor");

    // 스캔 묶음: 3D 프로파일 센서는 촬영 방식을 고르고, ScanLength가 있는 카메라(라인스캔 · 스캔 중인 3D)는 길이 · 요약을 보인다.
    // shortcut: 라인스캔의 ScanLength가 null이면 스캔 묶음이 숨는다(촬영 방식 칸은 3D만). 필요하면 촬영 방식 칸을 라인스캔에도 연다.
    private bool IsSelectedCamera3D => SelectedVirtualCamera?.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D;
    public bool IsSelectedHardwareBeltScan => HardwareLineScanProfile.IsEnabled(SelectedVirtualCamera);
    private double? SelectedScanLength => SelectedVirtualCamera?.Camera?.ScanLength;
    public bool IsSelectedCameraScanLengthVisible => AcquisitionRuntime.IsAvailable && SelectedScanLength is not null && !IsSelectedHardwareBeltScan;
    public bool IsSelectedCameraScanModeVisible => AcquisitionRuntime.IsAvailable && IsSelectedCamera3D;
    public bool IsSelectedCameraScanVisible => AcquisitionRuntime.IsAvailable && (IsSelectedCamera3D || SelectedScanLength is not null);
    public string[] CameraScanModeOptions { get; } = [OpenVisionLanguageService.T("Vision.CardScanModeOnce"), OpenVisionLanguageService.T("Vision.CardScanModeScan")];
    public int SelectedCameraScanModeIndex
    {
        get => SelectedScanLength is null ? 0 : 1;
        set
        {
            if (!AcquisitionRuntime.IsAvailable || !CanEditCameraMount || SelectedVirtualCamera?.Camera is not { } camera) { NotifyPresentationChanged(invalidateCommands: false); return; }
            var scan = value == 1 ? LayoutComponentPresetCatalog.Find("cam-line")?.ScanLength ?? 120 : (double?)null;
            if (camera.ScanLength != scan) CommitCameraSetting(() => camera.ScanLength = scan);
            else NotifyPresentationChanged(invalidateCommands: false);
        }
    }
    // 하드웨어 종류(spec5 R5ZR7②): 2D 계열만 라인스캔 ↔ 2D 에어리어를 고른다(3D는 읽기 전용 칸). 종류 = ScanLength 유무.
    // 이름 · Preset · 스캔 설정 · 기본 시야는 정의 변경 한 번(시퀀스 다시 만들기 · Ctrl+Z 한 번)으로 함께 바꾼다.
    private static string[] BuildCameraHwKindOptions() => [OpenVisionLanguageService.T("S1K.HwKind2DArea"), OpenVisionLanguageService.T("Layout.Library.Preset.cam-line.Name")];
    private string[] _cameraHwKindOptions = BuildCameraHwKindOptions();
    public string[] CameraHwKindOptions => _cameraHwKindOptions;
    public bool IsSelectedCameraHwKindSwitchable => AcquisitionRuntime.IsAvailable && !IsSelectedHardwareBeltScan && SelectedVirtualCamera?.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.Image2D;
    public int SelectedCameraHwKindIndex
    {
        get => SelectedScanLength is null ? 0 : 1;
        set
        {
            if (value is not (0 or 1) || value == SelectedCameraHwKindIndex || !CanEditCameraMount || !IsSelectedCameraHwKindSwitchable || SelectedVirtualCamera is not { Camera: not null } device)
            { NotifyPresentationChanged(invalidateCommands: false); return; }
            var toLine = value == 1;
            if (_applyDefinitionChange is { } apply) { if (!apply(() => ApplyCameraHwKind(device, toLine))) { NotifyPresentationChanged(invalidateCommands: false); return; } }
            else { ApplyCameraHwKind(device, toLine); _markProjectChanged(); }
            _setStatus(string.Format(OpenVisionLanguageService.T("S1K.HwKindChanged"), CameraHwKindOptions[value]));
            NotifyPresentationChanged(invalidateCommands: false);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex LineScanDefaultName = new(@"^Line-scan camera (\d+)$");
    private static readonly System.Text.RegularExpressions.Regex AreaDefaultName = new(@"^2D Camera (\d+)$");

    private void ApplyCameraHwKind(DeviceDefinition device, bool toLine)
    {
        var camera = device.Camera!;
        // 기본 이름 패턴(LayoutComponentAuthoringFactory)일 때만 같은 번호로 새 종류의 기본 이름으로 바꾼다. 사용자가 바꾼 이름은 둔다.
        string Rename(string name)
        {
            var match = (toLine ? AreaDefaultName : LineScanDefaultName).Match(name);
            return match.Success ? (toLine ? "Line-scan camera " : "2D Camera ") + match.Groups[1].Value : name;
        }
        device.Name = Rename(device.Name);
        foreach (var part in _projectAccessor().Layouts.SelectMany(layout => layout.Components).Where(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == device.Id))
        {
            part.Name = Rename(part.Name);
            part.Preset = toLine ? "cam-line" : null;
        }

        if (toLine) camera.ScanLength = LayoutComponentPresetCatalog.Find("cam-line")?.ScanLength ?? 120;
        else { camera.ScanLength = null; camera.ScanSpeed = null; }

        // 시야는 이전 종류의 기본값일 때만 새 종류의 기본값으로 바꾼다(라인스캔 60 × 120, 2D 120 × 120 · NumericalInput은 120 / 높이 없음).
        var (fromW, fromH, toW, toH) = toLine ? (120d, 120d, 60d, 120d) : (60d, 120d, 120d, 120d);
        if (camera.Geometry is { } geometry && geometry.FieldOfViewWidth == fromW && geometry.FieldOfViewHeight == fromH)
            camera.Geometry = geometry with { FieldOfViewWidth = toW, FieldOfViewHeight = toH };
        if (camera.NumericalInput is { } input)
        {
            if (toLine && input is { FieldOfView: 120, FieldOfViewHeight: null }) camera.NumericalInput = input with { FieldOfView = 60, FieldOfViewHeight = 120 };
            else if (!toLine && input is { FieldOfView: 60, FieldOfViewHeight: 120 }) camera.NumericalInput = input with { FieldOfView = 120, FieldOfViewHeight = null };
        }
    }

    public string SelectedCameraScanLengthText
    {
        get => Num(SelectedScanLength ?? 0);
        set
        {
            if (!AcquisitionRuntime.IsAvailable || !CanEditCameraMount || IsSelectedHardwareBeltScan || SelectedVirtualCamera?.Camera is not { ScanLength: not null } camera) { NotifyPresentationChanged(invalidateCommands: false); return; }
            if (!(NumericExpression.TryEvaluate(value, out var v) && double.IsFinite(v) && v > 0))
            { _setStatus(OpenVisionLanguageService.T("R24.InvalidSettings")); NotifyPresentationChanged(invalidateCommands: false); return; }
            if (camera.ScanLength != v) CommitCameraSetting(() => camera.ScanLength = v);
            else NotifyPresentationChanged(invalidateCommands: false);
        }
    }
    // 스캔 속도(mm/s): 비우면 null(이송 장치 속도를 씀). 0 이하 · 숫자 아님은 거부한다.
    public string SelectedCameraScanSpeedText
    {
        get => SelectedVirtualCamera?.Camera?.ScanSpeed is { } speed ? Num(speed) : string.Empty;
        set
        {
            if (!AcquisitionRuntime.IsAvailable || !CanEditCameraMount || IsSelectedHardwareBeltScan || SelectedVirtualCamera?.Camera is not { ScanLength: not null } camera) { NotifyPresentationChanged(invalidateCommands: false); return; }
            double? speed = null;
            if (!string.IsNullOrWhiteSpace(value))
            {
                if (!(NumericExpression.TryEvaluate(value, out var v) && double.IsFinite(v) && v > 0))
                { _setStatus(OpenVisionLanguageService.T("R24.InvalidSettings")); NotifyPresentationChanged(invalidateCommands: false); return; }
                speed = v;
            }
            if (camera.ScanSpeed != speed) CommitCameraSetting(() => camera.ScanSpeed = speed);
            else NotifyPresentationChanged(invalidateCommands: false);
        }
    }
    public string SelectedCameraScanSummaryText
    {
        get
        {
            var g = SelectedVirtualCamera?.Camera?.Geometry;
            var pitch = g is { ResolutionWidth: > 0 } ? g.FieldOfViewWidth / g.ResolutionWidth : 0;
            var pitchText = pitch.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture);
            if (SelectedScanLength is not { } length)
                return string.Format(OpenVisionLanguageService.T("Vision.CardScanSummaryOnce"), Num(g?.FieldOfViewWidth ?? 0), Num(g?.FieldOfViewHeight ?? 0), pitchText);
            var lines = pitch > 0 ? (int)Math.Round(length / pitch) : 0;
            var carrier = FindScanCarrier();
            var speed = (IsSelectedHardwareBeltScan ? null : SelectedVirtualCamera?.Camera?.ScanSpeed) ?? carrier?.Speed;
            if (speed is null) return string.Format(OpenVisionLanguageService.T("Vision.CardScanSummaryOn"), Num(length), lines, pitchText);
            var speedText = speed.Value.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);
            if (carrier?.Axis is not { } axis)
                return string.Format(OpenVisionLanguageService.T("S1C.ScanSummaryLength"), Num(length), speedText, lines, pitchText);
            var start = ScanStartPosition(axis);
            var end = Math.Clamp(start + length, axis.SoftLimitMin ?? double.NegativeInfinity, axis.SoftLimitMax ?? double.PositiveInfinity);
            return string.Format(OpenVisionLanguageService.T("S1C.ScanSummaryAxis"), Num(start), Num(end), speedText, lines, pitchText);
        }
    }

    private sealed record ScanCarrier(bool IsAxis, double Speed, OpenVisionLab.Machine.Core.Axes.VirtualAxisDefinition? Axis);

    // 스캔 이송 장치: 카메라가 축에 붙었으면 그 축(속도 = 최대 속도), 아니면 시야 아래 컨베이어(속도 = 컨베이어 속도). 없으면 null.
    // shortcut: 엔진 쪽 ResolveScanConveyor가 internal이라 같은 규칙(활성 레이아웃 · 회전 0 · 사각형 ± 60 mm)을 복제한다. 엔진 규칙을 바꾸면 같이 고친다.
    private ScanCarrier? FindScanCarrier()
    {
        if (SelectedVirtualCamera is not { } device) return null;
        var project = _projectAccessor();
        if (!IsSelectedHardwareBeltScan && device.Camera?.Geometry?.AxisId is { } axisId)
            return project.Axes.FirstOrDefault(a => a.Id == axisId) is { } axis ? new ScanCarrier(true, axis.MaxVelocity, axis) : null;
        var conveyor = FindScanBelt();
        var speed = project.Devices.FirstOrDefault(d => d.Id == conveyor?.BehaviorBindingId)?.Conveyor?.SpeedUnitsPerSecond ?? 0;
        return conveyor is not null && double.IsFinite(speed) && speed > 0 ? new ScanCarrier(false, speed, null) : null;
    }

    private LayoutComponentDefinition? FindScanBelt()
    {
        if (SelectedVirtualCamera is not { } device) return null;
        var project = _projectAccessor();
        var parts = (project.Layouts.FirstOrDefault(l => l.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault())?.Components;
        var cam = parts?.FirstOrDefault(p => p.Kind == LayoutComponentKind.Camera && p.BehaviorBindingId == device.Id);
        if (parts is null || cam is null || cam.MountedOnComponentId is not null) return null;
        if (IsSelectedHardwareBeltScan)
            return HardwareLineScanProfile.ResolveBelt(project, parts, cam, HardwareLineScanProfile.ConveyorId(device)).Belt;
        const double margin = 60;
        return parts.FirstOrDefault(p => p.Kind == LayoutComponentKind.Conveyor && p.Transform.RotationDegrees == 0
            && Math.Abs(cam.Transform.X - p.Transform.X) <= p.Size.Width / 2 + margin && Math.Abs(cam.Transform.Y - p.Transform.Y) <= p.Size.Height / 2 + margin);
    }

    // 시작 위치: 이 카메라 촬영 스텝 바로 앞의 같은 축 이동 목표. 없으면 축 원점.
    private double ScanStartPosition(OpenVisionLab.Machine.Core.Axes.VirtualAxisDefinition axis)
    {
        foreach (var sequence in _projectAccessor().Sequences)
        {
            var steps = sequence.Steps;
            var shot = steps.FindIndex(s => s.Action == SequenceStepAction.TriggerCamera && s.TargetId == SelectedVirtualCamera?.Id);
            if (shot < 0) continue;
            for (var i = shot - 1; i >= 0; i--)
                if (steps[i].Action == SequenceStepAction.MoveAxis && steps[i].TargetId == axis.Id
                    && double.TryParse(steps[i].Parameter, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var target) && double.IsFinite(target))
                    return target;
        }
        return axis.HomePosition;
    }

    // 스캔 속도 칸이 비었을 때 회색으로 보이는 안내: 이송 장치를 찾으면 그 속도, 못 찾으면 일반 문구.
    public string SelectedCameraScanSpeedPlaceholderText => FindScanCarrier() is { } c
        ? string.Format(OpenVisionLanguageService.T("S1C.ScanSpeedPlaceholder"), OpenVisionLanguageService.T(c.IsAxis ? "S1C.CarrierAxis" : "S1C.CarrierConveyor"), c.Speed.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture))
        : OpenVisionLanguageService.T("S1C.ScanSpeedPlaceholderNone");
    public string SelectedCameraScanSpeedTip => OpenVisionLanguageService.T("S1C.ScanSpeedTip");

    // 시야 안내: 렌즈 f가 없으면 "직접 넣은 값", 있고 시야가 계산값과 다르면 계산값 한 줄. 값은 자동으로 바뀌지 않는다.
    private (double W, double H)? CalculatedFieldOfView => SelectedVirtualCamera is { Camera.Geometry: { LensF: > 0 } g } d
        ? CameraGeometryDefinition.ComputeFieldOfView(g.LensF!.Value, g.Wd ?? d.MountPosition.Y) : null;
    public bool IsSelectedCameraFovCalculatedDifferent => CalculatedFieldOfView is { } c && SelectedVirtualCamera?.Camera?.Geometry is { } g
        && (Math.Abs(c.W - g.FieldOfViewWidth) > 1e-9 || Math.Abs(c.H - g.FieldOfViewHeight) > 1e-9);
    public bool HasSelectedCameraFovHint => SelectedVirtualCamera?.Camera?.Geometry is not null && (CalculatedFieldOfView is null || IsSelectedCameraFovCalculatedDifferent);
    public string SelectedCameraFovHintText => CalculatedFieldOfView is { } c && IsSelectedCameraFovCalculatedDifferent
        ? FormatFovCalculated(c)
        : CalculatedFieldOfView is null && SelectedVirtualCamera?.Camera?.Geometry is not null ? OpenVisionLanguageService.T("S1C.FovManual") : string.Empty;

    // f · WD는 CalculatedFieldOfView와 같은 값. 조사는 WD 문자열 끝 숫자가 0·3·6·7이면 "으로", 아니면 "로"(시안 r317Jo).
    private string FormatFovCalculated((double W, double H) c)
    {
        var d = SelectedVirtualCamera!;
        var wd = (d.Camera!.Geometry!.Wd ?? d.MountPosition.Y).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);
        var josa = "0367".Contains(wd[^1]) ? "으로" : "로";
        return string.Format(OpenVisionLanguageService.T("S1C.FovCalculated"), Num(d.Camera.Geometry.LensF!.Value), wd, josa, Num(c.W), Num(c.H));
    }

    // 렌즈 f 목록: 0 = 수동 FOV 지정. 저장 값이 목록에 없으면 수동으로 보인다.
    private static readonly double[] LensFocalLengths = [0, 12, 16, 22, 35];
    public string[] CameraLensOptions { get; } = [OpenVisionLanguageService.T("Vision.CardLensManual"), OpenVisionLanguageService.T("Vision.CardLens12"), OpenVisionLanguageService.T("Vision.CardLens16"), OpenVisionLanguageService.T("Vision.CardLens22"), OpenVisionLanguageService.T("Vision.CardLens35")];
    public int SelectedCameraLensIndex
    {
        get => Math.Max(0, Array.IndexOf(LensFocalLengths, SelectedVirtualCamera?.Camera?.Geometry?.LensF ?? 0));
        set { if (value >= 0 && value < LensFocalLengths.Length) ApplyCameraLens(LensFocalLengths[value], null); }
    }
    public string SelectedCameraWdText
    {
        get => Num(SelectedVirtualCamera?.Camera?.Geometry?.Wd ?? SelectedVirtualCamera?.MountPosition.Y ?? 0);
        set => ApplyCameraLens(null, value);
    }

    // 렌즈 f · WD 변경: f > 0이면 FOV를 다시 계산한다(WD 1~10000 mm, 계산한 FOV가 2000 mm를 넘으면 거부).
    private void ApplyCameraLens(double? newF, string? wdText)
    {
        if (!CanEditCameraMount || SelectedVirtualCamera is not { Camera: { } camera } device) { NotifyPresentationChanged(invalidateCommands: false); return; }
        var fov = camera.NumericalInput?.FieldOfView ?? 120;
        var geometry = camera.Geometry ?? new CameraGeometryDefinition(fov, fov, camera.SingleImageSource?.Width ?? 128, camera.SingleImageSource?.Height ?? 128, camera.NumericalInput?.AxisId, 0, 0);
        var wd = geometry.Wd ?? device.MountPosition.Y;
        if (wdText is not null && !(NumericExpression.TryEvaluate(wdText, out wd) && double.IsFinite(wd) && wd is >= 1 and <= 10000))
        { _setStatus(OpenVisionLanguageService.T("R24.InvalidSettings")); NotifyPresentationChanged(invalidateCommands: false); return; }
        var f = newF ?? geometry.LensF ?? 0;
        var next = geometry with { LensF = f, Wd = wd };
        if (f > 0)
        {
            var (w, h) = CameraGeometryDefinition.ComputeFieldOfView(f, wd);
            if (w > 2000 || h > 2000) { _setStatus(OpenVisionLanguageService.T("R24.InvalidSettings")); NotifyPresentationChanged(invalidateCommands: false); return; }
            next = next with { FieldOfViewWidth = w, FieldOfViewHeight = h };
        }
        if (camera.Geometry != next) CommitCameraSetting(() => camera.Geometry = next);
        else NotifyPresentationChanged(invalidateCommands: false);
    }

    // These edits share the ROI history path. They must not regenerate the unit sequence.
    internal Action PrepareHistoryRestore()
    {
        var selected = SelectedCameraId;
        var keepDraft = ImageSourceEditor.IsDirty;
        return () =>
        {
            if (selected == SelectedCameraId && !keepDraft) ImageSourceEditor.RefreshAppliedSource();
            ImageSets?.RefreshSourceState();
            CaptureEditor.RefreshAppliedSettings();
            NotifyPresentationChanged(invalidateCommands: false);
        };
    }

    internal Action? RecordedSourceChanged
    {
        set => _imageSourceApplicationWorkflow.RecordedSourceChanged = value;
    }

    internal Func<Action, bool>? ApplyCameraSetting { get; set; }

    private void CommitCameraSetting(Action change)
    {
        if (ApplyCameraSetting is { } apply) apply(change);
        else if (_applyDefinitionChange is { } fallback) fallback(change);
        else { change(); _markProjectChanged(); }
        NotifyPresentationChanged(invalidateCommands: false);
    }

    public string SelectedCameraExposureText
    {
        get => (SelectedVirtualCamera?.Camera?.EffectiveExposureUs ?? 0).ToString(System.Globalization.CultureInfo.CurrentCulture);
        set
        {
            if (!CanEditCameraMount || SelectedVirtualCamera?.Camera is not { } camera) { NotifyPresentationChanged(invalidateCommands: false); return; }
            if (!(NumericExpression.TryEvaluate(value, out var v) && VirtualCameraDefinition.IsValidExposure(v)))
            { _setStatus(OpenVisionLanguageService.T("R24.InvalidSettings")); NotifyPresentationChanged(invalidateCommands: false); return; }
            if (camera.EffectiveExposureUs != v) CommitCameraSetting(() => camera.ExposureMicroseconds = (int)v);
            else NotifyPresentationChanged(invalidateCommands: false);
        }
    }
    public string SelectedCameraGainText
    {
        get => Num(SelectedVirtualCamera?.Camera?.GainDb ?? 0);
        set
        {
            if (!CanEditCameraMount || SelectedVirtualCamera?.Camera is not { } camera) { NotifyPresentationChanged(invalidateCommands: false); return; }
            if (!(NumericExpression.TryEvaluate(value, out var v) && VirtualCameraDefinition.IsValidGain(v)))
            { _setStatus(OpenVisionLanguageService.T("R24.InvalidSettings")); NotifyPresentationChanged(invalidateCommands: false); return; }
            if ((camera.GainDb ?? 0) != v) CommitCameraSetting(() => camera.GainDb = v);
            else NotifyPresentationChanged(invalidateCommands: false);
        }
    }

    // 보는 점 Y(-1000~1000) · 시야 가로/세로(10~2000) · 해상도 가로/세로(정수 16~8192). 형식이나 범위가 틀리면 값을 바꾸지 않는다.
    private void ApplyCameraGeometry(string? lookY = null, string? fovW = null, string? fovH = null, string? resW = null, string? resH = null)
    {
        if (!CanEditCameraMount || SelectedVirtualCamera is not { Camera: { } camera }) { NotifyPresentationChanged(invalidateCommands: false); return; }
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var fov = camera.NumericalInput?.FieldOfView ?? 120;
        var geometry = camera.Geometry ?? new CameraGeometryDefinition(fov, fov, camera.SingleImageSource?.Width ?? 128, camera.SingleImageSource?.Height ?? 128, camera.NumericalInput?.AxisId, 0, 0);
        bool Dbl(string? text, double min, double max, ref double target)
        {
            if (text is null) return true;
            var ok = NumericExpression.TryEvaluate(text, out var v) && double.IsFinite(v) && v >= min && v <= max;
            if (ok) target = v;
            return ok;
        }
        bool Int(string? text, ref int target)
        {
            if (text is null) return true;
            var ok = NumericExpression.TryEvaluate(text, out var d) && d == Math.Truncate(d) && d is >= 16 and <= 8192;
            if (ok) target = (int)d;
            return ok;
        }
        double cy = geometry.CenterY, fw = geometry.FieldOfViewWidth, fh = geometry.FieldOfViewHeight;
        int rw = geometry.ResolutionWidth, rh = geometry.ResolutionHeight;
        if (!(Dbl(lookY, -1000, 1000, ref cy) & Dbl(fovW, 10, 2000, ref fw) & Dbl(fovH, 10, 2000, ref fh) & Int(resW, ref rw) & Int(resH, ref rh)))
        { _setStatus(OpenVisionLanguageService.T("R24.InvalidSettings")); NotifyPresentationChanged(invalidateCommands: false); return; }
        // FOV를 직접 넣으면 f = 0(수동 FOV 지정)이 되어 다음 WD 변경이 입력값을 덮어쓰지 않는다.
        var next = geometry with { CenterY = cy, FieldOfViewWidth = fw, FieldOfViewHeight = fh, ResolutionWidth = rw, ResolutionHeight = rh, LensF = fovW is not null || fovH is not null ? 0 : geometry.LensF };
        if (camera.Geometry != next) CommitCameraSetting(() => camera.Geometry = next);
        else NotifyPresentationChanged(invalidateCommands: false);
    }

    // B3: 가져온 이미지 크기로 카메라 해상도를 바꾼다(16~8192 px, 잠금 중이거나 같은 값이면 바꾸지 않는다). 정의 변경 경로가 있으면 Ctrl+Z 한 번으로 되돌린다.
    private string? ApplyImageSetResolution(string cameraId, int width, int height)
    {
        if (!CanEditCameraMount || SelectedVirtualCamera is not { Camera: { Geometry: { } geometry } camera } device
            || !string.Equals(device.Id, cameraId, StringComparison.Ordinal)
            || width is < 16 or > 8192 || height is < 16 or > 8192
            || (width == geometry.ResolutionWidth && height == geometry.ResolutionHeight))
        {
            return null;
        }

        void Commit() => camera.Geometry = geometry with { ResolutionWidth = width, ResolutionHeight = height };
        if (_applyDefinitionChange is { } apply)
        {
            if (!apply(Commit)) return null;
        }
        else { Commit(); _markProjectChanged(); }
        NotifyPresentationChanged(invalidateCommands: false);
        return string.Format(OpenVisionLanguageService.T("Camera.ImageSet.ResolutionChanged"),
            string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name, $"{geometry.ResolutionWidth}×{geometry.ResolutionHeight}", $"{width}×{height}");
    }

    // 장착 구역 편집: 오른쪽 검사기 카메라 필드(mount/offX)와 같은 규칙(축 목록, X 오프셋 -1000~1000, 고정 전환 시 현재 X 유지, 위치 편집은 LayoutComponentPlacementService)으로 프로젝트에 직접 반영한다.
    private void ApplyCameraMount(string? axisText, string? offsetText, string? yText)
    {
        if (!CanEditCameraMount || SelectedVirtualCamera is not { Camera: { } camera } device) { NotifyPresentationChanged(invalidateCommands: false); return; }
        var project = _projectAccessor();
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var old = camera.Geometry;
        var axisId = axisText ?? old?.AxisId ?? string.Empty;
        var offsetX = offsetText is null ? old?.OffsetX ?? 0 : double.NaN;
        var newY = double.NaN;
        var valid = axisId.Length == 0 || project.Axes.Any(axis => axis.Id == axisId);
        if (offsetText is not null) valid &= NumericExpression.TryEvaluate(offsetText, out offsetX) && double.IsFinite(offsetX) && offsetX is >= -1000 and <= 1000;
        if (yText is not null) valid &= NumericExpression.TryEvaluate(yText, out newY) && double.IsFinite(newY) && newY is >= -10000 and <= 10000;
        if (!valid) { _setStatus(OpenVisionLanguageService.T("R24.InvalidSettings")); NotifyPresentationChanged(invalidateCommands: false); return; }
        if (axisText is not null && axisId.Length == 0) offsetX = 0;
        var layout = project.Layouts.FirstOrDefault(item => item.Components.Any(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id));
        var component = layout?.Components.FirstOrDefault(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id);
        var fov = camera.NumericalInput?.FieldOfView ?? 120;
        var geometry = old ?? new CameraGeometryDefinition(fov, fov, camera.SingleImageSource?.Width ?? 128, camera.SingleImageSource?.Height ?? 128, camera.NumericalInput?.AxisId, 0, 0);
        // 축을 비우는 선택("고정")은 ReleaseMount와 같은 길이다(자리 옮김 + AxisId null · OffsetX 0).
        CommitCameraSetting(() =>
        {
            if (axisText is not null && axisId.Length == 0) ReleaseMount(project, device);
            else camera.Geometry = geometry with { AxisId = axisId.Length == 0 ? null : axisId, OffsetX = offsetX };
            if (!double.IsNaN(newY))
            {
                if (component is not null && layout is not null) new LayoutComponentPlacementService().Place(project, layout, component, component.Transform.X, newY, snapToGrid: false);
                else device.MountPosition = device.MountPosition with { Y = newY };
            }
        });
    }

    // 장착 풀기(spec5 R5Z2): 카메라 부품을 이송대 X + 축 홈 위치 + 기존 OffsetX 자리로 옮겨 그 자리에 고정하고 장착 축(AxisId)과 OffsetX를 비운다. 이송대 · 축을 못 찾으면 자리는 그대로 둔다.
    // 호출하는 쪽이 편집 한 건(실행 취소 1건)과 변경 표시를 맡는다. 풀기 전에 축에 장착돼 있었으면 true.
    internal static bool ReleaseMount(MachineProjectDocument project, DeviceDefinition device)
    {
        if (device.Camera is not { } camera) return false;
        var old = camera.Geometry;
        var previousMount = old is not null ? old.AxisId : camera.NumericalInput?.AxisId;
        var layout = project.Layouts.FirstOrDefault(item => item.Components.Any(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id));
        var component = layout?.Components.FirstOrDefault(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id);
        if (previousMount is not null && component is not null && layout is not null)
        {
            var stage = project.Layouts.SelectMany(item => item.Components).FirstOrDefault(c => c.Kind == LayoutComponentKind.LinearStage && c.BehaviorBindingId == previousMount);
            var axis = project.Axes.FirstOrDefault(item => item.Id == previousMount);
            if (stage is not null && axis is not null) new LayoutComponentPlacementService().Place(project, layout, component, stage.Transform.X + axis.HomePosition + (old?.OffsetX ?? 0), component.Transform.Y, snapToGrid: false);
        }
        var fov = camera.NumericalInput?.FieldOfView ?? 120;
        var geometry = old ?? new CameraGeometryDefinition(fov, fov, camera.SingleImageSource?.Width ?? 128, camera.SingleImageSource?.Height ?? 128, camera.NumericalInput?.AxisId, 0, 0);
        camera.Geometry = geometry with { AxisId = null, OffsetX = 0 };
        return !string.IsNullOrEmpty(previousMount);
    }

    // 보는 방향 선택 칸(spec5 R5Z90 · R5ZK11): 목록 순서 = ViewOrder. 상면은 View = null로 저장해 기존 레시피 JSON이 바뀌지 않게 한다.
    private static readonly CameraViewDirection[] ViewOrder = [CameraViewDirection.Top, CameraViewDirection.Bottom, CameraViewDirection.Front, CameraViewDirection.Back, CameraViewDirection.Left, CameraViewDirection.Right];
    // 언어를 바꾸면 RefreshLocalization이 목록을 다시 만든다(MainViewModel.OnLanguageChanged → _camera.RefreshLocalization).
    private static string[] BuildCameraViewOptions() => [OpenVisionLanguageService.T("S1E.ViewOptTop"), OpenVisionLanguageService.T("S1E.ViewOptBottom"), OpenVisionLanguageService.T("S1C.ViewFront"), OpenVisionLanguageService.T("S1C.ViewBack"), OpenVisionLanguageService.T("S1C.ViewLeft"), OpenVisionLanguageService.T("S1C.ViewRight")];
    private string[] _cameraViewOptions = BuildCameraViewOptions();
    public string[] CameraViewOptions => _cameraViewOptions;
    public int SelectedCameraViewIndex
    {
        get => Math.Max(0, Array.IndexOf(ViewOrder, SelectedVirtualCamera?.Camera?.Geometry?.View ?? CameraViewDirection.Top));
        set { if (value >= 0 && value < ViewOrder.Length) ApplyCameraView(ViewOrder[value]); }
    }

    // 측면(앞 · 뒤 · 좌 · 우)으로 바꾸면 같은 유닛의 고정 지그 제품 자리로 시야 중심 Y(축에 안 얹은 카메라는 위치 X도)를 맞추고 바뀐 값을 알린다. 지그가 없으면 방향만 바꾼다.
    private void ApplyCameraView(CameraViewDirection view)
    {
        if (!CanEditCameraMount || SelectedVirtualCamera is not { Camera: { } camera } device) { NotifyPresentationChanged(invalidateCommands: false); return; }
        var project = _projectAccessor();
        var fov = camera.NumericalInput?.FieldOfView ?? 120;
        var geometry = camera.Geometry ?? new CameraGeometryDefinition(fov, fov, camera.SingleImageSource?.Width ?? 128, camera.SingleImageSource?.Height ?? 128, camera.NumericalInput?.AxisId, 0, 0);
        if ((geometry.View ?? CameraViewDirection.Top) == view) return;
        var next = geometry with { View = view == CameraViewDirection.Top ? null : view };
        var notes = new List<string>();
        Action? moveCamera = null;
        if (view is CameraViewDirection.Front or CameraViewDirection.Back or CameraViewDirection.Left or CameraViewDirection.Right)
        {
            var layout = project.Layouts.FirstOrDefault(item => item.Components.Any(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id));
            var component = layout?.Components.FirstOrDefault(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id);
            // shortcut: 고정 지그 = 같은 유닛의 축에 안 얹힌 첫 Workpiece 부품(LibraryAutoPlacement.JigCameraShift와 같은 규칙), 지그가 여러 개면 첫 번째만 쓴다.
            var jig = component is null ? null : layout!.Components.FirstOrDefault(item => string.Equals(item.UnitId, component.UnitId, StringComparison.Ordinal) && item.Kind == LayoutComponentKind.Workpiece && item.MountedOnComponentId is null);
            if (jig is not null && component is not null && layout is not null)
            {
                if (next.CenterY != jig.Transform.Y)
                {
                    notes.Add(string.Format(OpenVisionLanguageService.T("S1E.ViewSnapY"), Num(next.CenterY), Num(jig.Transform.Y)));
                    next = next with { CenterY = jig.Transform.Y };
                }
                if (string.IsNullOrEmpty(next.AxisId) && component.Transform.X != jig.Transform.X)
                {
                    notes.Add(string.Format(OpenVisionLanguageService.T("S1E.ViewSnapX"), Num(component.Transform.X), Num(jig.Transform.X)));
                    moveCamera = () => new LayoutComponentPlacementService().Place(project, layout, component, jig.Transform.X, component.Transform.Y, snapToGrid: false);
                }
            }
        }
        // 방향 · 시야 중심 · 카메라 위치 변경을 정의 변경 한 건으로 묶어 Ctrl+Z 한 번에 되돌린다(없으면 저장 표시만 한다).
        void Commit() { moveCamera?.Invoke(); camera.Geometry = next; }
        if (_applyDefinitionChange is { } apply) apply(Commit);
        else { Commit(); _markProjectChanged(); }
        if (notes.Count > 0) _setStatus(string.Format(OpenVisionLanguageService.T("S1E.ViewSnapNotice"), device.Name, string.Join(", ", notes)));
        NotifyPresentationChanged(invalidateCommands: false);
    }

    // 옆 모습 도식(spec5 R5ZX6): 선택한 카메라의 현재 값으로 그릴 모델. 값이 바뀌어 NotifyPresentationChanged가 돌 때마다 다시 계산한다.
    public CameraSideDiagramModel? SideDiagram => SelectedVirtualCamera is { Camera: not null } device ? CameraSideDiagramModel.Build(device, _projectAccessor()) : null;
    public bool IsSideDiagramOutside => SideDiagram?.IsOutsideProduct == true;
    public bool HasSideDiagramFix => SideDiagram is { FixKind: not SideDiagramFixKind.None };
    public string SideDiagramFixText => SideDiagram switch
    {
        { FixKind: SideDiagramFixKind.FixedPosition } d => string.Format(OpenVisionLanguageService.T("S1G.DiagramFixFixed"), $"{Num(d.FixX)} · {Num(d.FixY)}"),
        { FixKind: SideDiagramFixKind.AxisOffset } d => string.Format(OpenVisionLanguageService.T("S1G.DiagramFixAxis"), Num(d.FixOffset)),
        { FixKind: SideDiagramFixKind.FixedPositionX } d => string.Format(OpenVisionLanguageService.T("S1K.DiagramFixFixedX"), Num(d.FixX)),
        _ => string.Empty
    };

    // 고정: 카메라 위치를 제품 중심 (X, Y)로, 보는 점 Y도 제품 중심 Y로. 축 장착: 카메라 오프셋만 바꾼다. 둘 다 정의 변경 한 건(Ctrl+Z 한 번)이고, 변경 경로가 없으면 저장 표시만 한다.
    private void ApplySideDiagramFix()
    {
        if (!CanEditCameraMount || SelectedVirtualCamera is not { Camera: { } camera } device || SideDiagram is not { FixKind: not SideDiagramFixKind.None } diagram) { NotifyPresentationChanged(invalidateCommands: false); return; }
        var project = _projectAccessor();
        var layout = project.Layouts.FirstOrDefault(item => item.Components.Any(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id));
        var component = layout?.Components.FirstOrDefault(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id);
        void Commit()
        {
            if (diagram.FixKind == SideDiagramFixKind.AxisOffset)
            {
                if (camera.Geometry is { } axisGeometry) camera.Geometry = axisGeometry with { OffsetX = diagram.FixOffset };
                return;
            }
            if (diagram.FixKind == SideDiagramFixKind.FixedPositionX)
            {
                // 예측 정지 자리(컨베이어 유닛): X만 옮기고 Y · 시야 중심 Y는 그대로 둔다.
                if (component is not null && layout is not null) new LayoutComponentPlacementService().Place(project, layout, component, diagram.FixX, component.Transform.Y, snapToGrid: false);
                else device.MountPosition = device.MountPosition with { X = diagram.FixX };
                return;
            }
            if (component is not null && layout is not null) new LayoutComponentPlacementService().Place(project, layout, component, diagram.FixX, diagram.FixY, snapToGrid: false);
            else device.MountPosition = device.MountPosition with { X = diagram.FixX, Y = diagram.FixY };
            if (camera.Geometry is { } fixedGeometry) camera.Geometry = fixedGeometry with { CenterY = diagram.FixY };
        }
        if (_applyDefinitionChange is { } apply) apply(Commit);
        else { Commit(); _markProjectChanged(); }
        NotifyPresentationChanged(invalidateCommands: false);
    }

    // "위치 숫자 (자세히)" 접힘 상태: 카드가 다시 그려져도 기억한다(화면 상태, 저장 안 함).
    public bool IsCameraPositionDetailsExpanded { get; set; }
    // 한 줄 요약(spec5 R5ZX1): 장착 · 보는 방향 · 보는 점 · X(또는 오프셋) · 스캔 주체.
    public string SelectedCameraSummaryText
    {
        get
        {
            if (SelectedVirtualCamera?.Camera is not { Geometry: { } g } camera) return string.Empty;
            string T(string key) => OpenVisionLanguageService.T(key);
            var mounted = !string.IsNullOrEmpty(g.AxisId);
            var view = g.View ?? CameraViewDirection.Top;
            var parts = new List<string>
            {
                // 장착 축 콤보(CameraMountAxisOptions)와 같은 축 화면 이름. 레시피에 없는 축은 축 ID 대신 "레시피에 없는 장치".
                mounted ? string.Format(T("Vision.CardSumOnAxis"), ScreenNames.Target(_projectAccessor(), g.AxisId)) : T("Vision.CardMountFixed"),
                SelectedCameraViewText,
                IsSelectedCameraLookYOffMount ? string.Format(T("Vision.CardSumLookY"), Num(g.CenterY)) : T(view == CameraViewDirection.Top ? "Vision.CardSumBelow" : view == CameraViewDirection.Bottom ? "Vision.CardSumAbove" : "Vision.CardSumSameY"),
                string.Format(T(mounted ? "Vision.CardOffsetX" : "Vision.CardFixedX"), Num(g.OffsetX)),
            };
            if (camera.ScanLength is not null) parts.Add(T(mounted ? "Vision.CardSumScanSensor" : "Vision.CardSumScanProduct"));
            return string.Join(" · ", parts);
        }
    }
    public NumericalCameraInput? CurrentNumericalInput
    {
        get
        {
            var snapshot = _lastProjection?.Snapshot;
            if (snapshot is { State: VirtualCameraState.FrameReady, Result: { } result }
                && result.AcquisitionId == snapshot.CurrentAcquisitionId)
                return result.NumericalInput ?? snapshot.NumericalInput;
            return snapshot is { State: VirtualCameraState.AwaitingExternalResult, NumericalInput: { } pending }
                && pending.Frame.FrameId == snapshot.CurrentAcquisitionId ? pending : null;
        }
    }
    public bool HasCurrentNumericalInput => CurrentNumericalInput is not null;
    public bool CanShowHeightData => Frames.HasHeightData;
    public bool IsHeightDataView
    {
        get => _isHeightDataView && CanShowHeightData;
        set
        {
            if (SetProperty(ref _isHeightDataView, value && CanShowHeightData))
            {
                OnPropertyChanged(nameof(IsImageDataView));
                OnPropertyChanged(nameof(CurrentHeightRangeText));
                OnPropertyChanged(nameof(IsUseAsRunInputVisible));
                InvalidateUseAsRunInput();
            }
        }
    }
    public bool IsImageDataView => !IsHeightDataView;
    public string CurrentCaptureOutputText => OpenVisionLanguageService.T(Frames.NumericalInput is { } input
        ? input.Frame.PixelFormat == "HeightMapFloat32LE" ? "Camera.HeightData" : "Camera.TwoDImage"
        : Frames.HasFrame ? "Camera.TwoDImage" : SelectedVirtualCamera?.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D ? "Camera.HeightData" : "Camera.TwoDImage");
    public string CurrentHeightRangeText => IsHeightDataView && Frames.NumericalInput is { } input
        ? FormatHeightRange(input.Frame.Width, input.Frame.Height, input.Samples, Frames.UnitText) : string.Empty;
    // NaN(높이를 못 잰 픽셀)은 범위에서 빼고 개수만 따로 알린다. 샘플을 한 번만 순회한다.
    internal static string FormatHeightRange(int width, int height, IReadOnlyList<double> samples, string unit)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        var invalid = 0;
        foreach (var sample in samples)
        {
            if (double.IsNaN(sample)) invalid++;
            if (!double.IsFinite(sample)) continue;
            if (sample < min) min = sample;
            if (sample > max) max = sample;
        }
        var range = min <= max ? $"{min:F3}–{max:F3} {unit}" : "—";
        var text = $"{width} × {height} · {range} · {OpenVisionLanguageService.T("Camera.FrameHeightLegend")}";
        return text + " · " + string.Format(OpenVisionLanguageService.T("S1G.InvalidPixelCount"), invalid);
    }
    public string? CurrentCameraImagePath => _presentation.CurrentCameraImagePath;
    public bool HasCurrentCameraImage => HasCurrentNumericalInput || _presentation.HasCurrentCameraImage;
    public string CurrentCameraResultSourceText => _presentation.CurrentCameraResultSourceText;
    public string CurrentCameraCaptureOriginText => _presentation.CurrentCameraCaptureOriginText;
    public string CurrentCameraVerificationLevelText => _presentation.CurrentCameraVerificationLevelText;
    public string CurrentCameraInputHashText => _presentation.CurrentCameraInputHashText;
    public string CurrentCameraModelKindText => _presentation.CurrentCameraModelKindText;
    public string CurrentCameraClockModeText => _presentation.CurrentCameraClockModeText;
    public string CurrentCameraFrameHashText => _presentation.CurrentCameraFrameHashText;
    public string CurrentCameraInspectionIdText => _presentation.CurrentCameraInspectionIdText;
    public string CurrentCameraInspectionMessageText => _presentation.CurrentCameraInspectionMessageText;
    public string CurrentCameraInspectionMetricsText => _presentation.CurrentCameraInspectionMetricsText;
    public string CurrentVisionEvidenceHashText => _visionExecutionEvidence.EvidenceHashText;
    public string VisionEvidenceStatusText => _visionExecutionEvidence.StatusText;
    public string VisionEvidenceComparisonText => _visionExecutionEvidence.ComparisonText;
    public string CurrentCameraEvidenceDetailsText => string.Join(
        Environment.NewLine,
        $"{OpenVisionLanguageService.T("Camera.ResultSource")}: {CurrentCameraResultSourceText}",
        $"{OpenVisionLanguageService.T("Camera.WorkpieceAssociation")}: {_presentation.CurrentCameraWorkpieceComponentIdText}",
        $"{OpenVisionLanguageService.T("Camera.WorkpieceInstanceId")}: {_presentation.CurrentCameraWorkpieceInstanceIdText}",
        $"{OpenVisionLanguageService.T("Camera.VerificationLevel")}: {CurrentCameraVerificationLevelText}",
        $"{OpenVisionLanguageService.T("Camera.ClockMode")}: {CurrentCameraClockModeText}",
        $"{OpenVisionLanguageService.T("Camera.InputHash")}: {CurrentCameraInputHashText}",
        $"{OpenVisionLanguageService.T("Camera.ModelKind")}: {CurrentCameraModelKindText}",
        $"{OpenVisionLanguageService.T("Camera.InspectionId")}: {CurrentCameraInspectionIdText}",
        $"{OpenVisionLanguageService.T("Camera.InspectionMessage")}: {CurrentCameraInspectionMessageText}",
        $"{OpenVisionLanguageService.T("Camera.InspectionMetrics")}: {CurrentCameraInspectionMetricsText}",
        $"{OpenVisionLanguageService.T("Camera.ExecutionEvidence")}: {CurrentVisionEvidenceHashText}",
        VisionEvidenceStatusText,
        VisionEvidenceComparisonText);
    public string CameraCommissioningHintText => _presentation.CameraCommissioningHintText;
    // 카탈로그에 이 키가 없어 한 인자 T는 키 이름을 그대로 돌려준다. MainViewModel.EquipmentSelectionStatusText와 같은 기본 문구를 쓴다.
    public string InspectionSceneSelectionText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Status.Selection", "장면 선택: {0}", "Scene selection: {0}"), CurrentCameraName);
    // 시안 H:6743: 꺼진 촬영 단추는 title에 이유를 단다. 꺼져 있으면 CaptureBlockedReason, 켜져 있으면 기존 안내 · 설명을 쓴다.
    public string CaptureSceneHintText => CaptureBlockedReason(VirtualCameraCaptureMode.Scene) ?? CameraCommissioningHintText;
    public string CaptureSampleTooltipText => CaptureBlockedReason(VirtualCameraCaptureMode.Sample) ?? OpenVisionLanguageService.T("S1R.Vision.CaptureSampleTip");

    /// <summary>
    /// [촬영] · [촬영·검사 실행](CaptureSampleCommand · CaptureSceneCommand)이 꺼진 이유. 켜져 있으면 null이다.
    /// CanCaptureSceneOrSample과 CameraCommissioningPresentation.CanTriggerCamera의 조건을 하나씩 보며, 사용자가 먼저 고쳐야 하는 것부터 고른다.
    /// 조건을 바꾸면 이 목록도 함께 바꾼다(VisionSettingsActionReasonTests · SceneSampleCaptureCommandTests가 조건별 문구를 판정한다).
    /// </summary>
    internal string? CaptureBlockedReason(VirtualCameraCaptureMode mode)
    {
        if (CanCaptureSceneOrSample) return null;
        var projection = _lastProjection;
        if (projection is not { HasCameraDefinition: true }) return OpenVisionLanguageService.T("Camera.NoCameraHint");
        if (_disposed || _sessionCloseRequested) return OpenVisionLanguageService.Tr("레시피를 닫는 중이라 촬영할 수 없습니다.");
        if (projection.NumericalInput is null) return OpenVisionLanguageService.T("Camera.SceneSampleNumericalOnly");
        // HasUsableCameraImageSource의 첫 조건(레시피 경로). 저장하지 않은 예제가 여기서 막혀 따로 알린다.
        if (string.IsNullOrWhiteSpace(projection.ProjectPath)) return OpenVisionLanguageService.Tr("저장하지 않은 레시피에서는 촬영할 수 없습니다. 파일 › 저장으로 레시피를 먼저 저장하세요.");
        if (!_presentation.HasUsableCameraImageSource) return OpenVisionLanguageService.T("Camera.ConfigureNumericalSourceHint");
        if (_isTriggering) return OpenVisionLanguageService.Tr("촬영을 진행하는 중입니다. 끝나면 다시 누를 수 있습니다.");
        if (projection.IsApplyingProject || projection.IsRuntimeDefinitionDirty) return OpenVisionLanguageService.Tr("바꾼 설정을 시뮬레이션에 반영하는 중입니다. 잠시 뒤 다시 누르세요.");
        if (projection.IsValidationBusy) return OpenVisionLanguageService.Tr("검증을 실행하는 중입니다. 끝난 뒤 다시 누르세요.");
        if (projection.IsRunning || projection.IsAutomaticRunActive || projection.ActiveSequenceStatus == SequenceExecutionStatus.Running
            || projection.ControlOwner == SimulationControlOwner.Manual && projection.RuntimeRunMode != SimulationRunMode.Paused)
            return OpenVisionLanguageService.Tr("실행 중에는 테스트 촬영을 할 수 없습니다. 실행을 멈춘 뒤 다시 누르세요.");
        if (!projection.IsRunMode || projection.ControlOwner != SimulationControlOwner.Manual)
        {
            string singlePart = OpenVisionLanguageService.T("Equipment.SinglePartCheck"), testCapture = OpenVisionLanguageService.T("R24.TestCapture");
            // 현재 장면 촬영은 촬영 영역의 제품이 필요하다는 문장까지 있는 기존 안내를 쓴다.
            return mode == VirtualCameraCaptureMode.Scene
                ? string.Format(OpenVisionLanguageService.T("Camera.SceneCapturePreparationHint"), singlePart, testCapture)
                : string.Format(OpenVisionLanguageService.Tr("{0} 중에만 촬영할 수 있습니다. 장비 배치에서 카메라를 선택하고 {0} → {1}을 누른 뒤 F10으로 촬영을 끝내고 비전 설정으로 돌아오세요."), singlePart, testCapture);
        }
        return projection.Snapshot?.State switch
        {
            VirtualCameraState.Exposing or VirtualCameraState.Transferring => OpenVisionLanguageService.Tr("이전 촬영이 아직 끝나지 않았습니다. F10으로 촬영을 끝낸 뒤 누르세요."),
            VirtualCameraState.AwaitingExternalResult => OpenVisionLanguageService.T("Camera.ExternalResultPendingHint"),
            VirtualCameraState.Faulted => OpenVisionLanguageService.Tr("카메라가 오류 상태라 촬영할 수 없습니다. 초기화한 뒤 수동 조작을 다시 시작하세요."),
            // 스냅샷이 아직 없을 때(런타임에 이 카메라가 올라오기 전).
            _ => OpenVisionLanguageService.Tr("카메라 상태를 아직 읽지 못했습니다. 잠시 뒤 다시 누르세요.")
        };
    }
    public string CaptureFeedbackText => _captureFeedbackKey is null ? string.Empty : OpenVisionLanguageService.T(_captureFeedbackKey);
    public bool HasCaptureFeedback => _captureFeedbackKey is not null;
    public bool CanStartManualCameraControl => !_disposed
        && !_sessionCloseRequested
        && _presentation.CanStartManualCameraControl;
    public bool CanTriggerCamera => !_disposed
        && !_sessionCloseRequested
        && !_isTriggering
        && _presentation.CanTriggerCamera;
    public bool CanCaptureSceneOrSample => CanTriggerCamera && _lastProjection?.NumericalInput is not null;

    internal DeterministicVisionExecutionEvidencePackage? LatestVisionEvidence =>
        _visionExecutionEvidence.LatestEvidence;

    internal DeterministicVisionExecutionComparison? VisionEvidenceComparison =>
        _visionExecutionEvidence.Comparison;

    internal DeviceDefinition? GetSelectedDefinition(string? fallbackCameraId) =>
        Selection.GetSelectedDefinition(fallbackCameraId);

    internal void LoadProject(MachineProjectDocument project, string? projectPath)
    {
        ArgumentNullException.ThrowIfNull(project);
        ClearCaptureFeedback();
        Selection.EnsureSelectionFor(project);
        ImageSourceEditor.Load(project, projectPath, Selection.SelectedCameraId);
        ImageSets?.Load(project, projectPath, Selection.SelectedCameraId);
        CaptureEditor.Load(project, Selection.SelectedCameraId);
        OnPropertyChanged(nameof(SelectedVirtualCamera));
        OnPropertyChanged(nameof(SelectedCameraId));
        OnPropertyChanged(nameof(SelectedCameraTagText));
        OnPropertyChanged(nameof(CurrentCameraRecipes));
        OnPropertyChanged(nameof(SelectedCameraRecipe));
        RefreshProjection(invalidateCommands: false);
    }

    internal void SetProjectPath(string? projectPath, bool isSaved)
    {
        ImageSourceEditor.SetProjectPath(projectPath, isSaved);
        ImageSets?.SetProjectPath(projectPath);
        RefreshProjection(invalidateCommands: false);
    }

    internal void ClearEvidence() => _visionExecutionEvidence.Clear();

    internal void RestoreEvidence() => _visionExecutionEvidence.Restore();

    internal void SetImportedEvidence(DeterministicVisionExecutionEvidencePackage? evidence) =>
        _visionExecutionEvidence.SetImportedEvidence(evidence);

    internal void RefreshLocalization()
    {
        if (_disposed)
        {
            return;
        }

        ImageSourceEditor.RefreshLocalization();
        ImageSets?.RefreshSourceState();
        CaptureEditor.RefreshLocalization();
        _heightSimulator?.RefreshLocalization();
        _roiPreview?.RefreshLocalization();
        Frames.RefreshLocalization();
        OnPropertyChanged(nameof(OriginalInspectionResultText));
        OnPropertyChanged(nameof(OriginalInspectionTooltip));
        _visionExecutionEvidence.RefreshLocalization();
        if (_lastProjection is not null) RefreshExecutionInputs(_currentSnapshotAccessor(), _lastProjection);
        foreach (var propertyName in PresentationPropertyNames)
        {
            OnPropertyChanged(propertyName);
        }

        // 옵션 교체로 ComboBox 선택이 비워지므로 목록 알림 뒤에 선택 인덱스를 다시 알린다.
        _cameraViewOptions = BuildCameraViewOptions();
        OnPropertyChanged(nameof(CameraViewOptions));
        OnPropertyChanged(nameof(SelectedCameraViewIndex));
        _cameraHwKindOptions = BuildCameraHwKindOptions();
        OnPropertyChanged(nameof(CameraHwKindOptions));
        OnPropertyChanged(nameof(SelectedCameraHwKindIndex));
    }

    internal DeterministicVisionExecutionEvidencePackage? GetCurrentEvidence() =>
        _visionExecutionEvidence.GetCurrentEvidence();

    internal ValueTask<VirtualFrameDescriptor> AcquireFrameAsync(
        VirtualCameraInspectionRequest request,
        CancellationToken cancellationToken = default) =>
        _manualCameraTriggerWorkflow.AcquireFrameAsync(request, cancellationToken);

    internal void PersistEvidenceForProjectPath(string projectPath) =>
        _visionExecutionEvidence.PersistForProjectPath(projectPath);

    internal void RefreshProjection(bool invalidateCommands = true)
    {
        if (_disposed) return;
        // 실제 화면 확인 2026-12-03: 라이브러리에서 카메라를 넣으면 카메라가 먼저 선택되고 촬영 스텝은 그 뒤 시퀀스 생성에서 생긴다.
        // 선택 레시피는 카메라 선택이 바뀔 때만 다시 골라 빈 값으로 남았고, [촬영] · [촬영·검사 실행]이
        // "수치 촬영 설정의 레시피·버전을 확인하세요"로 계속 꺼져 있었다. 정의가 바뀌어 다시 그릴 때 레시피를 촬영 스텝 값으로 맞춘다.
        if (Selection.EnsureSelectedCameraRecipe(_projectAccessor())) OnPropertyChanged(nameof(CurrentCameraRecipes));
        var projection = _projectionAccessor();
        var snapshot = _currentSnapshotAccessor();
        bool sameRuntime = _executionSnapshot?.ProjectId == snapshot.ProjectId && _executionSnapshot?.RuntimeGeneration == snapshot.RuntimeGeneration;
        var previousInputs = _executionInputs;
        if (snapshot.ProjectId is not null || projection.IsApplyingProject)
        {
            var selected = snapshot.ProjectId == _projectAccessor().Id && !projection.IsApplyingProject
                ? snapshot.Cameras.FirstOrDefault(camera => camera.Id == SelectedCameraId)
                : null;
            projection = projection with { Snapshot = selected };
        }
        RefreshExecutionInputs(snapshot, projection);
        var isModeOnlyChange = sameRuntime && ReferenceEquals(previousInputs, _executionInputs) && IsModeOnlyChange(_lastProjection, projection);
        _lastProjection = projection;
        _presentation.ApplyProjection(projection);
        CaptureEditor.RefreshAppliedSettings();
        var session = _sessionIdentityAccessor();
        Frames.Refresh(_projectAccessor().Id, _projectPath(), SelectedCameraId, session.SessionId, session.DocumentRevision, snapshot, _activeCaptures(), _completedRuns());
        ImageSets?.RefreshFrames();
        if (!CanShowHeightData) _isHeightDataView = false;
        if (_heightSimulator?.Show2DCaptureOriginal == true || _originalInspectionSource is not null)
            RefreshOriginalInspection();
        if (isModeOnlyChange)
        {
            RaiseModePresentationChanged();
        }
        else
        {
            RaisePresentationChanged();
            _notifyIntegrationContext();
        }
        if (invalidateCommands)
        {
            InvalidateCommands();
        }
        else
        {
            InvalidateUseAsRunInput();
        }
    }

    internal void NotifyPresentationChanged(bool invalidateCommands = true) =>
        RefreshProjection(invalidateCommands);

    internal void InvalidatePreparation()
    {
        _acquisitionParticipant.Invalidate();
        RaisePresentationChanged();
    }

    internal void CancelPreparation()
    {
        InvalidatePreparation();
        _visionExecutionEvidence.CancelCapture();
        RaisePresentationChanged();
    }

    internal Task<CameraAcquisitionParticipantResult> ObserveAsync(TimeSpan timeout) =>
        _acquisitionParticipant.ObserveAsync(timeout);

    internal void SetSessionCloseAdmission(bool isRequested)
    {
        if (_sessionCloseRequested == isRequested)
        {
            return;
        }

        _sessionCloseRequested = isRequested;
        if (isRequested)
        {
            CancelPreparation();
        }

        InvalidateCommands();
    }

    internal void InvalidateCommands()
    {
        if (StartManualCameraControlCommand is AsyncRelayCommand startCommand)
        {
            startCommand.RaiseCanExecuteChanged();
        }

        if (TriggerCameraCommand is AsyncRelayCommand triggerCommand)
        {
            triggerCommand.RaiseCanExecuteChanged();
        }
        ((AsyncRelayCommand)CaptureSceneCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)CaptureSampleCommand).RaiseCanExecuteChanged();
        // 촬영 진행(_isTriggering) · 닫기 요청은 투영 갱신 없이 여기서만 바뀌므로 꺼진 이유 문구도 함께 다시 읽게 한다.
        OnPropertyChanged(nameof(CaptureSceneHintText));
        OnPropertyChanged(nameof(CaptureSampleTooltipText));
        InvalidateUseAsRunInput();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var parameter in _watchedVariation) parameter.PropertyChanged -= OnVariationValueChanged;
        ClearCaptureFeedback();
        CaptureEditor.PropertyChanged -= OnOriginalInspectionProviderChanged;
        if (_heightSimulator is not null) _heightSimulator.PropertyChanged -= OnOriginalInspectionModeChanged;
        Frames.SelectionChanged -= OnFrameSelectionChanged;
        _roiPreview?.Dispose();
        if (ImageSets is { } imageSets)
        {
            imageSets.PropertyChanged -= OnImageSetsChanged;
            imageSets.Dispose();
        }
        Frames.Dispose();
        ImageSourceEditor.Dispose();
        CancelPreparation();
        _acquisitionParticipant.Dispose();
        _visionExecutionEvidence.Dispose();
        InvalidateCommands();
    }

    internal Task TriggerFromInspectorAsync() => CanTriggerCamera ? TriggerSelectedCameraAsync() : Task.CompletedTask;

    internal Func<VirtualCameraCaptureMode, object?>? CaptureObservationStarting { get; set; }
    internal Action<object?, string, string>? SceneCaptureAccepted { get; set; }

    private async Task TriggerSelectedCameraAsync(VirtualCameraCaptureMode mode = VirtualCameraCaptureMode.Configured)
    {
        if (!CanTriggerCamera) return;
        var observation = CaptureObservationStarting?.Invoke(mode);
        ClearCaptureFeedback();
        var input = _triggerRequestInputAccessor();
        bool numerical = input.CameraDefinition?.NumericalInput is not null;
        if (mode != VirtualCameraCaptureMode.Configured)
        {
            if (!input.IsAllowed || input.CurrentCamera is not { } camera) return;
            if (!numerical)
            {
                ShowCaptureFeedback("Camera.SceneSampleNumericalOnly");
                _setStatus(OpenVisionLanguageService.T("Camera.SceneSampleNumericalOnly"));
                return;
            }
            var resolved = CameraCaptureInputResolver.Resolve(_projectAccessor(), input.Snapshot, camera.Id, mode);
            if (resolved.Error != CameraCaptureInputError.None)
            {
                string key = resolved.Error == CameraCaptureInputError.SceneEmpty ? "Camera.SceneCaptureEmpty" : "Camera.SceneCaptureGeometryUnavailable";
                ShowCaptureFeedback(key);
                var message = OpenVisionLanguageService.T(key);
                _setStatus(message);
                _log("Camera", message);
                return;
            }
            input = input with { CaptureInput = resolved.Input };
        }
        var request = numerical ? null : _requestFactory.TryCreate(input);
        if (!numerical && request is null)
        {
            return;
        }

        _isTriggering = true;
        InvalidateCommands();
        try
        {
            var result = await _acquisitionParticipant.TrackAsync(async preparationToken =>
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_runtimeCancellationTokenAccessor(), preparationToken);
                return numerical ? await _manualCameraTriggerWorkflow.ExecuteNumericalAsync(input, cancellation.Token)
                    : await _manualCameraTriggerWorkflow.ExecuteAsync(request!, cancellation.Token);
            });
            PresentTriggerFailure(result);
            if (result.Outcome == ManualCameraTriggerOutcome.Accepted && input.CurrentCamera is { } previous
                && _currentSnapshotAccessor().Cameras.FirstOrDefault(camera => camera.Id == previous.Id) is { CurrentAcquisitionId: not null } accepted
                && accepted.CurrentAcquisitionId != previous.CurrentAcquisitionId)
            {
                Frames.FollowAcceptedCapture(input.ProjectId, input.SessionId, input.DocumentRevision, input.Snapshot.RuntimeGeneration, accepted);
                // 실제 화면 확인 2026-12-03: 장비 배치 카메라 [수동 조작] → [테스트 촬영](설정대로 촬영)도 따라 하기 레벨 2 과제 3의 촬영으로 알린다.
                if (accepted.CurrentAcquisitionId is { } acquisitionId)
                    SceneCaptureAccepted?.Invoke(observation, accepted.Id, acquisitionId);
            }
        }
        finally
        {
            _isTriggering = false;
            InvalidateCommands();
        }
    }

    private void ShowCaptureFeedback(string key)
    {
        _captureFeedbackKey = key;
        OnPropertyChanged(nameof(CaptureFeedbackText));
        OnPropertyChanged(nameof(HasCaptureFeedback));
        _captureFeedbackCancellation = new CancellationTokenSource();
        _ = ExpireCaptureFeedbackAsync(_captureFeedbackCancellation);
    }

    private async Task ExpireCaptureFeedbackAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(4500), cancellation.Token);
            if (ReferenceEquals(_captureFeedbackCancellation, cancellation)) ClearCaptureFeedback();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { cancellation.Dispose(); }
    }

    private void ClearCaptureFeedback()
    {
        _captureFeedbackCancellation?.Cancel();
        _captureFeedbackCancellation = null;
        if (_captureFeedbackKey is null) return;
        _captureFeedbackKey = null;
        OnPropertyChanged(nameof(CaptureFeedbackText));
        OnPropertyChanged(nameof(HasCaptureFeedback));
    }

    private void PresentTriggerFailure(ManualCameraTriggerResult result)
    {
        switch (result.Outcome)
        {
            case ManualCameraTriggerOutcome.SourceRejected:
                _setStatus(OpenVisionLanguageService.T("Camera.StatusRejected"));
                _log("Camera", string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Camera.SourceRejected"),
                    result.Detail ?? string.Empty));
                break;
            case ManualCameraTriggerOutcome.InspectionRejected:
                _setStatus(OpenVisionLanguageService.T("Camera.StatusRejected"));
                _log("Camera", string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Camera.InspectionRejected"),
                    result.Detail ?? string.Empty));
                break;
            case ManualCameraTriggerOutcome.ContextChanged:
                _setStatus(OpenVisionLanguageService.T("Camera.StatusRejected"));
                _log("Camera", OpenVisionLanguageService.T("Camera.ContextChanged"));
                break;
        }
    }

    private bool _coalescingPresentationProperties;
    private bool _presentationPropertiesPending;

    // Coalesce only the shared property list; camera state refreshes run immediately.
    internal void CoalescePresentationPropertyNotifications(Action update)
    {
        if (_coalescingPresentationProperties)
        {
            update();
            return;
        }

        _coalescingPresentationProperties = true;
        try
        {
            update();
        }
        finally
        {
            _coalescingPresentationProperties = false;
            if (_presentationPropertiesPending)
            {
                _presentationPropertiesPending = false;
                RaisePresentationPropertyNotifications(onlyChanged: true);
            }
        }
    }

    private void RaisePresentationChanged()
    {
        ((RelayCommand)ShowInputOutputCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenGhostPreviewCommand).RaiseCanExecuteChanged();
        _judgeRule?.Refresh(); OnPropertyChanged(nameof(SelectedCameraDefectAreaText));
        _heightSimulator?.Refresh();
        if (_coalescingPresentationProperties) _presentationPropertiesPending = true;
        else RaisePresentationPropertyNotifications();
    }

    private void RaisePresentationPropertyNotifications(bool onlyChanged = false)
    {
        // 아래 MemoizedPresentationPropertyNames의 이름은 여러 바인딩(장비 목록 줄마다 하나 등)이
        // 같은 값을 읽고 읽을 때마다 레시피 전체를 다시 훑으므로, 그 이름들의 알림이 이어지는 동안만 처음 계산한 값을 다시 쓴다.
        // onlyChanged(실행 중 스냅샷 적용, CoalescePresentationPropertyNotifications): 마지막으로 알린 값과 같은 이름은 알리지 않는다.
        // 같은 값을 다시 알리면 알림을 바꾸지 않는 객체(DeviceDefinition 등)를 거치는 바인딩과 선택 상자의 SelectedValue가
        // 매번 다시 연결되어 WPF 정리 작업(WeakEventTable · DataBindEngine)이 스냅샷마다 예약된다(2026-12-06 측정).
        var project = _projectAccessor();
        var revision = _sessionIdentityAccessor().DocumentRevision;
        var language = OpenVisionLanguageService.CurrentLanguage;
        var cameraId = SelectedCameraId;
        var layoutId = project.Simulation.ActiveLayoutId;
        var previous = _presentedKey;
        // 레시피 객체 · 판(Revision) · 언어가 그대로일 때만 지난 값과 비교한다. 레시피를 고치면(제자리 변경 포함) 판이 오르므로 모두 다시 알린다.
        bool sameDocument = onlyChanged && previous is { } key && ReferenceEquals(key.Project, project) && key.Revision == revision && key.Language == language;
        bool sameSelection = sameDocument && previous!.Value.CameraId == cameraId && previous.Value.LayoutId == layoutId;
        if (!sameDocument) Array.Fill(_presentedValues, PresentationValueUnset);
        _presentedKey = onlyChanged ? (project, revision, language, cameraId, layoutId) : null;
        _presentationBatchDepth++;
        ClearPresentationReadMemo();
        try
        {
            for (int index = 0; index < PresentationPropertyNames.Length; index++)
            {
                var propertyName = PresentationPropertyNames[index];
                var memoize = MemoizedPresentationPropertyNames.Contains(propertyName);
                if (!memoize) ClearPresentationReadMemo();
                _presentationReadMemoActive = memoize;
                try
                {
                    if (onlyChanged)
                    {
                        var notified = _presentedValues[index];
                        // 레시피에서만 나오는 값(카메라 목록 · 문제 목록 · 격자 안내)은 레시피 · 선택 카메라 · 활성 배치가 같으면 다시 계산하지 않는다.
                        if (sameSelection && DocumentOnlyPresentation[index] && !ReferenceEquals(notified, PresentationValueUnset)) continue;
                        var value = PresentationGetters[index](this);
                        if (!ReferenceEquals(notified, PresentationValueUnset) && PresentationValueEquals(notified, value)) continue;
                        _presentedValues[index] = value;
                    }
                    _raisingPresentationName = propertyName;
                    OnPropertyChanged(propertyName);
                }
                finally
                {
                    _raisingPresentationName = null;
                    _presentationReadMemoActive = false;
                }
            }
        }
        finally
        {
            _presentationReadMemoActive = false;
            ClearPresentationReadMemo();
            _presentationBatchDepth--;
        }
        PresentationNotificationsRaised?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>표시 속성 목록 알림이 끝날 때마다(바뀐 이름이 없어도) 한 번. 알림마다 하던 후속 갱신을 이 시점에 한 번만 하게 한다.</summary>
    internal event EventHandler? PresentationNotificationsRaised;

    /// <summary>표시 속성 목록을 알리는 중이면 true. 이 동안의 이름별 알림 뒤 후속 갱신은 <see cref="PresentationNotificationsRaised"/>로 미룬다.</summary>
    internal bool IsRaisingPresentationNotifications => _presentationBatchDepth > 0;

    // 목록 밖에서(선택 변경 · 언어 · 편집 경로) 같은 이름을 직접 알리면 바인딩은 그때 값을 읽는다. 그 이름은 다음 비교에서 반드시 다시 알리도록 기록을 지운다.
    private void ForgetDirectlyNotifiedPresentationValue(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not { Length: > 0 } name)
        {
            Array.Fill(_presentedValues, PresentationValueUnset);
            return;
        }
        if (ReferenceEquals(name, _raisingPresentationName) || name == _raisingPresentationName) return;
        if (PresentationIndex.TryGetValue(name, out var index)) _presentedValues[index] = PresentationValueUnset;
    }

    private static bool PresentationValueEquals(object? notified, object? value)
    {
        if (ReferenceEquals(notified, value)) return true;
        if (notified is null || value is null) return false;
        if (notified is string || value is string) return notified.Equals(value);
        // 읽을 때마다 새로 만드는 목록은 항목이 모두 같으면(Equals) 같은 값으로 본다. 바인딩은 이미 같은 내용의 목록을 들고 있다.
        if (notified is System.Collections.IList left && value is System.Collections.IList right)
        {
            if (left.Count != right.Count || left.GetType() != right.GetType()) return false;
            for (int index = 0; index < left.Count; index++)
                if (!Equals(left[index], right[index])) return false;
            return true;
        }
        return notified.Equals(value);
    }

    private static readonly object PresentationValueUnset = new();
    private static readonly Dictionary<string, int> PresentationIndex = PresentationPropertyNames
        .Select((name, index) => (name, index)).ToDictionary(pair => pair.name, pair => pair.index, StringComparer.Ordinal);
    private static readonly Func<CameraCommissioningViewModel, object?>[] PresentationGetters = PresentationPropertyNames.Select(CompilePresentationGetter).ToArray();
    private static readonly HashSet<string> DocumentOnlyPresentationPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(CameraCountText), nameof(HasVirtualCamera), nameof(VirtualCameras), nameof(CameraChoices), nameof(ProjectCameraProblems), nameof(ProjectProblemCount), nameof(ProjectProblemCountText),
        nameof(CaptureGridCorrection), nameof(CaptureSpotLineNoticeText), nameof(HasCaptureSpotLineNotice),
        // 2026-12-06: 고른 카메라의 문제 목록(CameraSetupProblems.For) · 장착 축 선택지 · 꼬리표도 레시피 · 고른 카메라 · 활성 배치로만 정해진다.
        // 읽을 때마다 새 목록을 만들어 스냅샷마다 문제 판정 · 축 이름 계산을 다시 하던 것을 건너뛴다.
        nameof(SelectedCameraProblems), nameof(HasSelectedCameraProblems), nameof(SelectedCameraProblemText), nameof(SelectedCameraProblemTip),
        nameof(CameraMountAxisOptions), nameof(SelectedCameraTagText),
    };
    private static readonly bool[] DocumentOnlyPresentation = PresentationPropertyNames.Select(DocumentOnlyPresentationPropertyNames.Contains).ToArray();
    private readonly object?[] _presentedValues = Enumerable.Repeat(PresentationValueUnset, PresentationPropertyNames.Length).ToArray();
    private (object Project, long Revision, OpenVisionLanguage Language, string? CameraId, string? LayoutId)? _presentedKey;
    private string? _raisingPresentationName;
    private int _presentationBatchDepth;

    private static Func<CameraCommissioningViewModel, object?> CompilePresentationGetter(string propertyName)
    {
        var property = typeof(CameraCommissioningViewModel).GetProperty(propertyName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Presentation property not found: {propertyName}");
        var owner = System.Linq.Expressions.Expression.Parameter(typeof(CameraCommissioningViewModel), "owner");
        var body = System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Property(owner, property), typeof(object));
        return System.Linq.Expressions.Expression.Lambda<Func<CameraCommissioningViewModel, object?>>(body, owner).Compile();
    }

    private void ClearPresentationReadMemo()
    {
        _problemsMemoProject = null;
        _choicesMemoProject = null;
        _gridCorrectionMemo = null;
    }

    // 알림 동안 다시 쓰는 값. 이 이름들을 읽는 쪽은 표시용 바인딩이라 알림 사이에 레시피가 바뀌지 않는다.
    // 그래도 레시피 객체 · 선택 카메라 · 활성 배치가 처음 계산 때와 다르면 다시 계산한다.
    private static readonly HashSet<string> MemoizedPresentationPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(CameraChoices), nameof(ProjectCameraProblems), nameof(ProjectProblemCount), nameof(ProjectProblemCountText),
        nameof(CaptureGridCorrection), nameof(CaptureSpotLineNoticeText), nameof(HasCaptureSpotLineNotice),
    };
    private bool _presentationReadMemoActive;
    private object? _problemsMemoProject;
    private object? _choicesMemoProject;
    private (object Project, string? CameraId, string? LayoutId, CameraCaptureGridCorrection? Value)? _gridCorrectionMemo;

    /// <summary>3단계 영상의 판정 글자. 선택한 카메라의 마지막 요청이 실패(Tone "bad")면 요청 상태를 적고, 아니면 촬영 프레임 판정을 그대로 쓴다.</summary>
    /// <remarks>카메라는 장치 ID 대신 화면 이름(ScreenNames.DeviceName)으로 보인다(사용자 지시 2026-12-03).</remarks>
    public string LiveVerdictText =>
        SelectedCameraId is { } cameraId && _latestRequest(cameraId) is { Tone: "bad" } request
            ? $"{ScreenNames.DeviceName(_projectAccessor(), cameraId)} · {request.StatusText} · {OpenVisionLanguageService.T("Camera.LiveVerdict.NoResult")}"
            : Frames.ResultText;

    /// <summary>영상 위 칩 글자("CAM-01 · OK"). 보이는 촬영에 판정이 없으면 빈 문자열이라 칩을 숨긴다.</summary>
    public string CameraVerdictChipText
    {
        get
        {
            if (SelectedCameraId is not { } cameraId || Frames.VerdictCode is not { } verdict) return string.Empty;
            // 태그가 없는 카메라는 장치 ID 대신 판정만 보인다(사용자 지시 2026-12-03).
            var tag = DeviceDisplayTag.ForDevices(_projectAccessor()).GetValueOrDefault(cameraId, string.Empty);
            return tag.Length > 0 ? $"{tag} · {verdict}" : verdict;
        }
    }

    internal void RefreshLiveVerdict() => OnPropertyChanged(nameof(LiveVerdictText));

    private void OnFrameSelectionChanged(object? sender, EventArgs e)
    {
        if (!Frames.HasHeightData) _isHeightDataView = false;
        if (_heightSimulator?.Show2DCaptureOriginal == true || _originalInspectionSource is not null)
            RefreshOriginalInspection();
        OnPropertyChanged(nameof(LiveVerdictText));
        OnPropertyChanged(nameof(CameraVerdictChipText));
        OnPropertyChanged(nameof(CanShowHeightData));
        OnPropertyChanged(nameof(IsHeightDataView));
        OnPropertyChanged(nameof(IsImageDataView));
        OnPropertyChanged(nameof(CurrentCaptureOutputText));
        OnPropertyChanged(nameof(CurrentHeightRangeText));
        OnPropertyChanged(nameof(IsUseAsRunInputVisible));
        InvalidateUseAsRunInput();
        RefreshGhostPreviewAvailability();
        _heightSimulator?.Refresh();
        _notifyIntegrationContext();
    }

    private void RefreshGhostPreviewAvailability()
    {
        OnPropertyChanged(nameof(CanOpenGhostPreview));
        ((RelayCommand)OpenGhostPreviewCommand).RaiseCanExecuteChanged();
    }

    private void OpenGhostPreview()
    {
        if (CanOpenGhostPreview) _ghostPreview?.Invoke();
    }

    private void RaiseModePresentationChanged()
    {
        foreach (var propertyName in ModePresentationPropertyNames)
        {
            OnPropertyChanged(propertyName);
        }
    }


    private void RefreshExecutionInputs(SimulationSnapshot snapshot, CameraCommissioningProjection projection)
    {
        _executionSnapshot = snapshot;
        IEnumerable<VirtualCameraSnapshot> cameras = snapshot.Cameras;
        if (projection.IsApplyingProject || snapshot.ProjectId is not null && snapshot.ProjectId != _projectAccessor().Id)
            cameras = Array.Empty<VirtualCameraSnapshot>();
        else if (snapshot.ProjectId is null && snapshot.Cameras.Count == 0 && projection.Snapshot is not null)
            cameras = [projection.Snapshot];
        var inputs = CameraCommissioningPresentation.CreateExecutionInputs(_projectAccessor(), cameras, snapshot.RuntimeGeneration);
        if (!_executionInputs.SequenceEqual(inputs)) _executionInputs = inputs;
    }

    private static bool IsModeOnlyChange(
        CameraCommissioningProjection? previous,
        CameraCommissioningProjection current)
    {
        if (previous is null || previous.IsRunMode == current.IsRunMode)
        {
            return false;
        }

        return (previous with { IsRunMode = current.IsRunMode }) == current;
    }

}

/// <summary>3. 비전 설정 카메라 선택 한 줄: 값은 장치 ID, 보이는 글은 "이름 · 화면 태그".</summary>
public sealed record CameraChoice(string Id, string Text);
