using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Extensibility;
using System.Collections.ObjectModel;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Models;
using OpenVisionLab.Machine.Sequence.Extensions;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Persistence.History;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Events;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Scenarios;
using OpenVisionLab.Machine.Vision.Models;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.Models.Simulation;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel.Simulation;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed partial class MainViewModel : ViewModelBase, IDisposable, IShellCloseHost
{
    #region Fields

    #region Constants

    private const string CycleStartInputId = "di.cycle-start";
    private const string CycleActiveOutputId = "do.cycle-active";
    private const string CycleDoneOutputId = "do.cycle-done";
    private const int SimulationFixedStepMilliseconds = 5;
    internal const int LogMessageRetentionLimit = 1000;
    internal const int OperationalDiagnosticRetentionLimit = 1000;
    internal static readonly TimeSpan RuntimeShutdownTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan SimulationFixedStep = TimeSpan.FromMilliseconds(SimulationFixedStepMilliseconds);

    #endregion

    #region Presentation Metadata

    private static readonly string[] LocalizedPropertyNames =
    [
        nameof(ModeText), nameof(ModeTransitionStatusText), nameof(StateText), nameof(SimulationEngineStateText), nameof(CurrentRunStatusText), nameof(SimulationObservationUnavailableText), nameof(RunStateCaptionText), nameof(RunTargetText), nameof(RunTargetSummaryText),
        nameof(LeftPanelHeaderText), nameof(RightPanelHeaderText), nameof(SequenceNavigationItems), nameof(SequencePipelineBadgeText), nameof(SelectedDeviceCardText), nameof(EmptyUnitCardText),
        nameof(ProjectStatusText), nameof(ProjectSaveStateText), nameof(ProjectRevisionText), nameof(ProjectRevisionTooltipText), nameof(ResultsButtonTooltipText), nameof(RunSettingsSummaryText), nameof(EquipmentCaptureConditionStatusText), nameof(EquipmentCaptureConditionLabelText), nameof(EquipmentCaptureConditionDetailText), nameof(EquipmentSelectionLabelText), nameof(EquipmentSelectionNameText), nameof(SelectionStatusText), nameof(EquipmentSelectionStatusText), nameof(NewProjectNameValidationText),
        nameof(StationUnitValidationText), nameof(StationUnitRemovalHintText), nameof(StationUnitStationChoices), nameof(SelectedStationChoiceId),
        nameof(EquipmentComponentLibraryUnits), nameof(EquipmentComponentLibraryItems), nameof(EquipmentComponentLibraryUnitValidationText),
        nameof(SimulationStatusText), nameof(SimulationSecondsStatusText), nameof(ShellRunTimeStatusText), nameof(TickStatusText), nameof(FixedStepStatusText),
        nameof(EquipmentVerdictStatusText), nameof(EquipmentTwoDStatusText), nameof(EquipmentThreeDStatusText), nameof(EquipmentAiStatusText), nameof(EquipmentExternalInspectionWaitText),
        nameof(RunStatusText), nameof(ControlOwnerHelpText), nameof(ControlOwnerText),
        nameof(SceneControlText),
        nameof(CurrentCameraName), nameof(CurrentCameraStateText), nameof(CurrentCameraResultText),
        nameof(CurrentCameraSourceModeText),
        nameof(CameraCommissioningHintText), nameof(VisionEvidenceStatusText),
        nameof(VisionEvidenceComparisonText), nameof(CurrentCameraEvidenceDetailsText),
        nameof(CurrentSequenceName), nameof(CurrentSequenceStateText), nameof(CurrentSequenceStepText),
        nameof(RecipeExecutionStatusText),
        nameof(AutomaticRunStateText),
        nameof(ConditionScenarioStateText), nameof(ConditionScenarioProgressText),
        nameof(ConditionScenarioHealthText),
        nameof(SelectedEquipmentStatus), nameof(ProcessPlanReviewPositionText)
    ];

    #endregion

    #region Dependencies

    internal readonly ProjectLifecycleCoordinator _projectLifecycle;
    private readonly ProjectDiagnosticsViewModel _projectDiagnostics;
    internal readonly SimulationSessionCoordinator _simulationSession;
    internal readonly RuntimeObservabilityJournal _runtimeObservabilityJournal;
    private readonly RuntimeObservabilityPresenter _runtimeObservabilityPresenter;
    private readonly SimulationPassedStepTracker _passedSteps = new SimulationPassedStepTracker();
    internal readonly RuntimeDefinitionApplicationWorkflow _runtimeDefinitionApplicationWorkflow;
    private readonly ProjectRuntimeApplicationWorkflow _projectRuntimeApplicationWorkflow;
    private readonly EquipmentCommandDispatcher _equipmentCommandDispatcher;
    private readonly SimulationCommandPresentationDispatcher _simulationCommandPresentationDispatcher;
    private readonly SimulationRuntimeProjectionCoordinator _runtimeProjectionCoordinator;
    private readonly ProjectSelectionSynchronizationWorkflow _selectionSynchronization;
    private readonly ManualEquipmentCommissioningViewModel _manualEquipment;
    internal readonly CameraCommissioningViewModel _camera;
    private readonly ShellNavigationViewModel _shellNavigation;
    internal readonly LayoutAuthoringWorkspace _layoutAuthoring;
    private readonly IRecipeAuthoring? _recipeAuthoring;
    private readonly ProjectFileDialogHost _projectFileDialogHost = new();
    private readonly MainMessageDialogHost _mainMessageDialogHost = new();
    internal readonly MainWpfInteractionHost _mainWpfInteractionHost = new();
    /// <summary>모듈이 실행 세션에 넣은 작업(1-c4). 모듈이 없으면 비어 있다.</summary>
    internal readonly StudioSessionParticipants _sessionParticipants;
    private readonly IRunEvidence? _runEvidence;
    internal readonly IRunTools? _runTools;
    private readonly Action _disposeShellResourcesCallback;

    #endregion

    #region State

    private string _title = "OpenVisionLab Machine Studio";
    private string _statusMessage = OpenVisionLanguageService.T("Shell.Status.Ready");
    private bool _isRunning;
    private bool _isDesignMode = true;
    internal bool _isModeTransitioning;
    private bool _pendingDesignMode;
    private int _modeTransitionGeneration;
    internal bool _isApplyingProject;
    private bool _isApplyingHistoricalDraft;
    // R233: 화면 갱신이 예외 없이 지나간 마지막 레시피 사본(메모리에만 둔다). 예약은 한 번에 한 건으로 합친다.
    private readonly ProjectDocumentStore _lastGoodRecipeStore = new();
    internal readonly System.Windows.Threading.Dispatcher _uiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    private string? _lastGoodRecipeJson;
    private bool _lastGoodRecipeCaptureScheduled;
    private bool _isResolvingPlacementDraft;
    private readonly ConveyorTransferCheck _conveyorTransfer;
    internal bool _runtimeDefinitionDirty;
    // 엔진의 런타임이 저장 이미지 재실행용(카메라 입력만 재생 세트로 바꾼 사본)으로 적용돼 있으면 true. 다음 레시피 정의 적용 때 다시 컴파일한다.
    private bool _replayRuntimeApplied;
    private bool _recipeEditedAfterRun;
    private bool _isRebuildingAfterRecipeEdit;
    private bool _isManualControlEntryReady;
    internal bool _sessionCloseRequested;
    internal bool _disposed;
    private bool _isStationUnitEditorOpen;
    private bool _isEquipmentComponentLibraryDialogOpen;
    private bool _isNewProjectNameDialogOpen;
    private bool _isNewProjectNameConfirming;
    private bool _newProjectNameValidationAttempted;
    private string _newProjectNameDraft = string.Empty;
    private string _equipmentComponentLibraryDialogStatusText = string.Empty;
    private string? _equipmentComponentLibraryUnitId;
    private bool _isCreatingNewStation;
    private string _stationNameDraft = string.Empty;
    private string _unitNameDraft = string.Empty;
    private string? _selectedStationId;
    private bool _isBulkMoveEditorOpen;
    private bool _isEquipmentSinglePartCheckOpen;
    private bool _isEquipmentDriveTabOpen;
    private string _bulkMoveXText = "0";
    private string _bulkMoveZText = "0";
    private int _bulkMoveModeIndex;
    private int _bulkMoveAnchorIndex;
    private LayoutItem[] _bulkMoveItems = [];
    private LayoutAlignmentInput? _bulkMoveInput;
    private LayoutAlignmentReview? _bulkMoveReview;

    #endregion

    #region Command Backing Fields

    private ICommand? _newProjectCommand;
    private ICommand? _startWithBasicUnitCommand;
    private ICommand? _openDeviceTemplate2DCommand;
    private ICommand? _confirmNewProjectNameCommand;
    private ICommand? _cancelNewProjectNameCommand;
    private ICommand? _openProjectCommand;
    private ICommand? _openRecoveryProjectCommand;
    private ICommand? _returnToStartScreenCommand;
    private ICommand? _openRecentRecipeCommand;
    private readonly ObservableCollection<RecentRecipeItemViewModel> _recentRecipes = new();
    private ReadOnlyObservableCollection<RecentRecipeItemViewModel>? _recentRecipesView;
    private RecentRecipeListStore? _recentRecipeStore;
    private ICommand? _navigateRuntimeErrorCommand;
    private ICommand? _navigateRuntimeAlarmListErrorCommand;
    internal Func<Action<RuntimeSequenceErrorLocation>?>? BeginAlarmListNavigationObservation { get; set; }
    private ICommand? _showCameraEquipmentLocationCommand;
    private ICommand? _focusSequenceUnitDevicesCommand;
    private ICommand? _openEquipmentCameraSettingsCommand;
    private RelayCommand? _correctCameraGridAxisCommand;
    private AsyncRelayCommand? _equipmentInspectorManualCommand;
    private bool _equipmentInspectorManualBusy;
    private ICommand? _saveProjectCommand;
    private ICommand? _saveProjectAsCommand;
    private ICommand? _exportRecipeFileCommand;
    private ICommand? _openRecipeRevisionHistoryCommand;
    private ICommand? _openProductChangeoverCommand;
    private TeachingReviewSelection? _teachingReviewSelection;
    private CommandShortcuts? _userShortcuts;
    private ICommand? _openExampleTemplateCommand;
    private ICommand? _openStandard2DTemplateCommand;
    private ICommand? _openFirstUseRecipeCommand;
    private ICommand? _openStationUnitEditorCommand;
    private ICommand? _quickAddProcessUnitCommand;
    private ICommand? _addStationUnitCommand;
    private ICommand? _cancelStationUnitEditorCommand;
    private ICommand? _removeEquipmentUnitCommand;
    private ICommand? _selectWholeUnitCommand;
    private ICommand? _moveWholeUnitCommand;
    private ICommand? _renameDeviceCommand;
    private ICommand? _showDevicePropertiesCommand;
    private ICommand? _removeSelectedStationCommand;
    private ICommand? _openBulkMoveEditorCommand;
    private ICommand? _applyBulkMoveCommand;
    private ICommand? _cancelBulkMoveCommand;
    private ICommand? _openEquipmentPropertiesCommand;
    private ICommand? _openEquipmentDriveTabCommand;
    private ICommand? _openEquipmentSinglePartCheckCommand;
    private ICommand? _openEquipmentSequenceReferencesCommand;
    private ICommand? _openCameraAcquisitionStepCommand;
    private ICommand? _openCaptureWorkStepEditorCommand;
    private ICommand? _openExperimentCameraInputCommand;
    private ICommand? _openSimulationObservationStepCommand;
    private ICommand? _openMutualWaitStepCommand;
    private ICommand? _openMutualWaitSignalCommand;
    private ICommand? _observeSimulationUnitCommand;
    private ICommand? _observeWholeSimulationCommand;
    private ICommand? _openStepAxisSettingsCommand;
    private ICommand? _addEquipmentLayoutComponentCommand;
    private ICommand? _addEquipmentLayoutComponentFromMenuCommand;
    private ICommand? _createLayoutGroupFromMenuCommand;
    private ICommand? _ungroupLayoutSelectionFromMenuCommand;
    private ICommand? _addTrayJigCommand;
    private ICommand? _openEquipmentCustomTypeFromPaletteCommand;
    private ICommand? _openEquipmentComponentLibraryDialogCommand;
    private ICommand? _closeEquipmentComponentLibraryDialogCommand;
    private ICommand? _addEquipmentComponentFromLibraryCommand;
    private ICommand? _addEquipmentComponentFromLibraryAndContinueCommand;
    private ICommand? _selectEquipmentComponentLibraryCardCommand;
    private ICommand? _openStationUnitEditorFromLibraryCommand;
    private IReadOnlyList<DeviceCardGroup> _equipmentComponentLibraryCardGroups = Array.Empty<DeviceCardGroup>();
    private IReadOnlyList<DeviceCardGroup>? _equipmentPaletteCardGroups;
    private ICommand? _addEquipmentPaletteCardCommand;
    private ICommand? _pickLineFormCommand;
    private ICommand? _startEmptySceneCommand;
    // 저장하지 않는 화면 상태: [빈 화면에서 직접]을 누른 레시피 id. 앱을 다시 열면 비워진다.
    private readonly HashSet<string> _emptySceneRecipeIds = new();
    // 레시피 id별로 고른 라인 형태 Key. 저장하지 않는 화면 상태라 앱을 다시 열면 사라진다.
    private readonly Dictionary<string, string> _pickedLineFormKeys = new();
    private IReadOnlyList<DeviceCardGroup>? _examplePaletteGroups;
    private string? _examplePaletteKey;
    private ICommand? _sceneLibraryComponentDropRequestedCommand;
    private DeviceCardItem? _selectedEquipmentComponentLibraryCard;
    private string _equipmentComponentLibraryName = string.Empty;
    private string _equipmentComponentLibraryX = string.Empty;
    private string _equipmentComponentLibraryY = string.Empty;
    private ICommand? _showEquipmentOverviewCommand;
    private ICommand? _showEquipmentUnitCommand;
    private ICommand? _showEquipmentStationCommand;
    private ICommand? _checkSimulationReadinessCommand;
    private ICommand? _setSimulationSpeedCommand;
    private ICommand? _runCommand;
    private ICommand? _pauseCommand;
    private ICommand? _toggleSimulationPauseShortcutCommand;
    private ICommand? _abortSequenceCommand;
    private ICommand? _retrySequenceCommand;
    private ICommand? _stepCommand;
    private ICommand? _resetCommand;
    private ICommand? _cycleStartCommand;
    private ICommand? _exitCommand;

    #endregion

    #endregion

    #region Constructors

    public MainViewModel(
        MachineProjectDocument? initialProject = null,
        string? initialProjectPath = null,
        string? startupSamplePath = null,
        string? integrationSettingsPath = null,
        TimeSpan? automaticExternalInspectionWallTimeout = null,
        string? largeLayoutSamplePath = null,
        Func<string, string?>? selectRecipeCopyDestination = null,
        string? largeInspectionSamplePath = null,
        Func<string, ProjectCopyDestination?>? selectApprovedRecipeCopyDestination = null)
    {
        OpenVisionLanguageService.Load();
        _largeInspectionSamplePath = largeInspectionSamplePath
            ?? Path.Combine(AppContext.BaseDirectory, "Samples", "LargeInspection120.ovmachine");
        _confirmBeforeRun = _runConfirmationPreferences.Read().ConfirmBeforeRun ?? true;
        WorkspaceMemory = new WorkspaceMemoryViewModel(this, _runConfirmationPreferences);
        UnsavedProjectPrompt = _mainMessageDialogHost.ShowUnsavedProjectPrompt;
        PlacementDraftPrompt = () => _mainMessageDialogHost.ShowPlacementDraftPrompt(_pendingDraftChangeLines);
        EquipmentStepPrompt = _mainMessageDialogHost.ChooseEquipmentStep;
        ProjectOpenFailurePresenter = _mainMessageDialogHost.ShowProjectOpenFailure;
        SelectRecoveryProjectPath = _projectFileDialogHost.SelectRecoveryProjectToOpen;
        SimulationReadinessResultPresenter = _mainMessageDialogHost.ShowSimulationReadinessResult;
        // 설정에서 삭제 확인을 껐으면 참조 영향이 없는 장치 삭제는 묻지 않고 진행한다. 영향이 있으면 설정과 무관하게 묻는다.
        LayoutComponentRemovalPrompt = (components, impacts) => (Settings?.ConfirmDeleteDeviceStep == false && impacts.Count == 0)
            || _mainMessageDialogHost.ConfirmLayoutComponentRemoval(components, impacts);
        EquipmentUnitRemovalPrompt = _mainMessageDialogHost.ConfirmEquipmentUnitRemoval;
        EquipmentUnitRemovalBlockedPresenter = _mainMessageDialogHost.ShowEquipmentUnitRemovalBlocked;
        EquipmentStationRemovalPrompt = _mainMessageDialogHost.ConfirmEquipmentStationRemoval;
        RunStartPrompt = _mainMessageDialogHost.ConfirmRunStart;
        RunCheckFixRegenerationPrompt = (caption, preview) => _mainMessageDialogHost.ConfirmRunCheckFixRegeneration(FormatRunCheckFixRegeneration(caption, preview));
        _simulationSession = new(
            SimulationFixedStep,
            automaticExternalInspectionWallTimeout);
        _runtimeObservabilityJournal = new(
            LogMessageRetentionLimit,
            OperationalDiagnosticRetentionLimit,
            // 생성자 앞부분(실행 기록 첫 읽기의 오류 보고 등)에서도 로그를 남기므로 런타임 투영을 만들기 전이면 0 좌표를 쓴다.
            getRuntimeCoordinates: () => _runtimeProjectionCoordinator is { } coordinator
                ? (coordinator.CurrentProjection.SimulationTime, coordinator.CurrentProjection.TickIndex) : (TimeSpan.Zero, 0));
        _projectLifecycle = new(
            initialProject ?? new MachineProjectDocument { Name = "Untitled" },
            initialProjectPath,
            startupSamplePath,
            ApplyProjectAsync,
            OnProjectTransitionCompleted,
            OnProjectSaveCompleted,
            _mainWpfInteractionHost.CommitFocusedEditorAsync,
            project => SimulationWorkspace!.SaveProjectScenario(project.Simulation),
            path => _runEvidence?.PersistForProjectPath(path),
            path => _sessionParticipants!.PersistForProjectPath(path),
            path => _camera!.PersistEvidenceForProjectPath(path),
            () => UnsavedProjectPrompt(),
            HandleProjectOpenFailure,
            HandleProjectSaveFailure,
            name => _projectFileDialogHost.SelectProjectSaveAs(name),
            selectApprovedRecipeCopyDestination ?? (selectRecipeCopyDestination is null
                ? _projectFileDialogHost.SelectRecipeCopyDestination
                : name => selectRecipeCopyDestination(name) is { } path ? ProjectCopyDestination.CreateNew(path) : null),
            () => OpenVisionLanguageService.T("Gallery.TemplateOverwriteRejected"),
            largeLayoutSamplePath,
            selectRecipeExportDestination: selectApprovedRecipeCopyDestination is null && selectRecipeCopyDestination is null
                ? _projectFileDialogHost.SelectRecipeExportDestination : null,
            selectPackageDirectory: _projectFileDialogHost.SelectPackageDirectory);
        _projectLifecycle.ResolvePendingAuthoring = () => TryResolvePendingClickRecording() && ResolveCameraDrafts();
        var initialRuntime = BuildRuntimeConfiguration(CurrentProject, CurrentProjectPath);
        _shellNavigation = new(
            initialProject is null,
            () => !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsValidationBusy,
            () => !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsValidationBusy &&
                  _projectLifecycle.HasStartupSample,
            OpenBundledSampleAsync,
            OnBlankLayoutStarted,
            HandleCommandException,
            canOpenLargeLayoutSample: () => !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsValidationBusy &&
                                            _projectLifecycle.HasLargeLayoutSample,
            openLargeLayoutSampleAsync: OpenLargeLayoutSampleAsync,
            resolvePendingPlacementDraft: TryResolvePendingPlacementDraft,
            canOpenRecipeConnections: () => HasVerificationModule && !_disposed && !_sessionCloseRequested && !_isApplyingProject
                && !IsNewProjectNameDialogOpen && !IsEquipmentComponentLibraryDialogOpen && !IsStationUnitEditorOpen
                && !IsBulkMoveEditorOpen && !IsRecipeGalleryOpen,
            canOpenManualCommissioning: () => !_disposed && !_sessionCloseRequested && !_isApplyingProject && IsRunMode && !IsModeTransitioning,
            selectLatestSessionRun: () => RunHistory?.SelectLatestSessionRun());
        if (!TimingChartAvailable) _shellNavigation.UseWithoutTimingChart();
        if (!InspectionLinkAvailable) _shellNavigation.UseWithoutInspectionLink();
        _runtimeDefinitionApplicationWorkflow = new(
            _simulationSession.Engine,
            SimulationFixedStep, () => CurrentProjectPath, BuildIdentity.Current);
        CreateCaptureGeneration();
        _projectRuntimeApplicationWorkflow = new(
            _runtimeDefinitionApplicationWorkflow,
            OnProjectRuntimeApplicationStateChanged,
            OnProjectRuntimeApplicationRejected,
            CompleteProjectRuntimeApplication,
            _mainWpfInteractionHost.ReconnectIndustrialSamples);
        _equipmentCommandDispatcher = new(
            _simulationSession.Engine,
            status =>
            {
                if (!_disposed)
                {
                    StatusMessage = status;
                }
            },
            _runtimeObservabilityJournal.Log);
        _simulationCommandPresentationDispatcher = new(
            _simulationSession.Engine,
            status =>
            {
                if (!_disposed)
                {
                    StatusMessage = status;
                }
            },
            _runtimeObservabilityJournal.Log,
            () => !_disposed
                  && !_sessionCloseRequested
                  && !_isApplyingProject
                  && IsRunMode);

        ProjectTree = new ProjectTreeViewModel();
        ProjectTree.ResolvePendingPlacementDraft = TryResolvePendingPlacementDraft;
        Properties = new PropertiesViewModel { Project = () => CurrentProject };
        Layout = new MachineLayoutViewModel(TryResolvePendingPlacementDraft);
        EquipmentObservation.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(EquipmentObservation.Snapshots)) OnPropertyChanged(nameof(SceneSnapshotSource));
            if (change.PropertyName == nameof(EquipmentObservation.Text) && EquipmentObservation.Snapshots is not null)
                OnPropertyChanged(nameof(SceneSelectionDetails));
        };
        PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(SelectedEquipmentStatus) or nameof(EquipmentSelectionStatusText) or nameof(SceneSnapshotSource))
                OnPropertyChanged(nameof(SceneSelectionDetails));
            if (change.PropertyName == nameof(SceneSelectionDetails)) OnPropertyChanged(nameof(EquipmentSelectionTip));
        };
        Layout.UseForNgHandler = TryUsePusherForNg;
        // 1-c3: 위치 티칭 표는 시운전 모듈 기여다. 기여가 없으면 축 설정에 표도 "teach" 칸도 없다.
        Layout.AxisTeachingFactory = target => OpenVisionLab.Machine.Extensibility.MachineModules.Current
            .GetAll<OpenVisionLab.MachineStudio.Extensibility.IStudioAxisTeachingContribution>()
            .Select(contribution => contribution.Create(StudioHost, target)).FirstOrDefault(editor => editor is not null);
        Layout.Items.CollectionChanged += OnLayoutItemsChangedForDeviceRows;
        Layout.PropertyChanged += OnLayoutSelectionChangedForDeviceRows;
        Layout.GroupSelectionNotice += (_, text) => ShowToast(text);
        Layout.AllDevicesSelected += (_, count) =>
        {
            if (count == 0) return;
            Navigation.IsEquipmentWorkspace = true;
            ShowToast(string.Format(OpenVisionLanguageService.Tr("{0}개 장치를 선택했습니다."), count));
        };
        PropertyChanged += OnLineFormInputChanged;
        PropertyChanged += ForgetDirectlyNotifiedSimulationBandValue;
        _manualEquipment = new(
            _equipmentCommandDispatcher,
            CreateManualEquipmentProjection,
            () => Layout.SelectedItem?.Component?.Kind,
            () =>
            {
                ApplyDesignMode(false);
                IsRunning = true;
                // 시안 manualCmd는 탭을 바꾸지 않지만, 여기서는 실행 중에 선택 장치 카드(설정·위치 티칭 탭 포함)가 IsSceneEditable로 막힌다.
                // 탭을 그대로 두면 티칭 탭에서 시작한 사용자가 막힌 칸에 남으므로 [수동 조작] 탭으로 옮긴다(2026-12-03 확인, 사용자 재확인 대기).
                if (Navigation.IsEquipmentWorkspace)
                {
                    IsEquipmentSinglePartCheckOpen = true;
                    IsEquipmentDriveTabOpen = false;
                    Navigation.IsInspectorOpen = true;
                }
                ApplyMonitorSnapshot(_simulationSession.Engine.CurrentSnapshot);
            },
            HandleCommandException,
            PrepareSelectedManualControlAsync,
            () =>
            {
                IsRunning = false;
                ApplyMonitorSnapshot(_simulationSession.Engine.CurrentSnapshot);
            });
        _manualEquipment.PropertyChanged += OnManualEquipmentPropertyChanged;
        SequenceEditor = new SequenceEditorViewModel(() => IsEditLockedByRun, () => ShowEditLockedHint(),
            StudioUiPreferenceStore.CreateDefault()) { EditHistory = Layout.EditHistory };
        SequenceEditor.CycleDraftUnitContext = () => Layout?.ActiveUnitId;
        SequenceEditor.DraftRevisionProvider = () => _projectLifecycle.Revision;
        SequenceEditor.StepValueHintApplied = text => ShowToast(text);
        // 확인 대화상자에 바뀐 칸("이전 → 초안")을 함께 보인다(시안 V9-b). 시험이 바꿔 끼우는 PlacementDraftPrompt 경로는 그대로다.
        SequenceEditor.PendingStepDraftPrompt = () =>
        {
            _pendingDraftChangeLines = SequenceEditor.PendingStepDraftChanges();
            try { return PlacementDraftPrompt(); }
            finally { _pendingDraftChangeLines = []; }
        };
        SequenceEditor.ResolveOtherPendingDrafts = ResolvePendingInspectorDraft;
        SequenceEditor.StepTrialProjectPath = () => CurrentProjectPath;
        SequenceEditor.CanRunStepRange = () => !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsModeTransitioning
            && !IsValidationBusy && Navigation.IsSequenceWorkspace && IsSceneEditable && !IsEditLockedByRun && !HasActiveSimulationRun && !HasPendingPropertyInput;
        SequenceEditor.ConfirmStepRange = _mainMessageDialogHost.ConfirmStepRange;
        SequenceEditor.ShowStepRangeResult = _mainMessageDialogHost.ShowStepRangeResult;
        SequenceEditor.CanShowStepTrialScene = () => Navigation.IsSequenceWorkspace;
        SequenceEditor.ShowStepReadiness = ShowSequenceStepReadiness;
        SequenceEditor.CanSelectOverviewSequence = () => CanNavigateSequenceUnits && Navigation.IsSequenceWorkspace;
        SequenceEditor.SelectOverviewSequence = sequence =>
        {
            SelectSequenceNavigationItem(SequenceNavigationItems.FirstOrDefault(item => item.SequenceId == sequence.Id)?.Key);
            return ReferenceEquals(SequenceEditor.SelectedSequence, sequence);
        };
        SequenceEditor.PropertyChanged += OnSequenceEditorPropertyChanged;
        var verificationModule = MachineModules.Current.Get<IVerificationShellModule>();
        _recipeAuthoring = verificationModule?.CreateRecipeAuthoring(this);
        if (_recipeAuthoring is not null) _recipeAuthoring.ProcessPlanReview.PropertyChanged += OnProcessPlanReviewPropertyChanged;
        SimulationWorkspace = new SimulationWorkspaceViewModel();
        VerificationCases = verificationModule?.CreateVerification(this);
        if (VerificationCases is not null) VerificationCases.PropertyChanged += OnVerificationCasesChanged;
        _idPreviewHost = new IdPreviewHost(() => CurrentProject,
            () => VerificationCases?.PreviewCases() ?? [],
            OpenIdPreviewEntry);
        IdPreviewHost.Current = _idPreviewHost;
        _sessionParticipants = new(OpenVisionLab.Machine.Extensibility.MachineModules.Current
            .GetAll<OpenVisionLab.MachineStudio.Extensibility.IStudioSessionParticipantContribution>()
            .Select(item => item.Create(StudioHost, new StudioSessionContext(this))).ToArray());
        _runEvidence = verificationModule?.CreateRunEvidence(this);
        _projectDiagnostics = new(
            new ProjectDocumentDiagnostics(),
            () => CurrentProject,
            () => CurrentProjectPath,
            () => HasUnsavedChanges,
            () => _isApplyingProject || IsValidationBusy || IsRunning || IsRunMode,
            preview => _projectLifecycle.ApplyProjectRecoveryAsync(preview),
            status =>
            {
                if (!_disposed)
                {
                    StatusMessage = status;
                }
            });
        SceneSnapshots = new SceneSnapshotStore();
        // 재생 헤드 3D는 대기 상태 스냅샷 위에 스텝까지의 장비 상태를 얹는다. 편집할 수 있을 때(실행 · 재생 기록 · 수동 조작 잠금이 아닐 때)는 늘 쓰고,
        // 실행이 끝나 실행 모드에 남은 동안에는 사용자가 재생 막대를 조작하면 쓴다(CanPreviewSequencePlaybackAfterRun).
        SequencePlayback = new SequencePlaybackViewModel(SequenceEditor,
            () => SceneSnapshots.Latest ?? _simulationSession?.Engine.CurrentSnapshot,
            () => Navigation?.IsSequenceWorkspace == true && IsSceneEditable,
            CanPreviewSequencePlaybackAfterRun);
        _camera = new(
            () => CurrentProject,
            CreateCameraCommissioningProjection,
            CreateVisionEvidenceContext,
            () => new ManualCameraSessionIdentity(
                _projectLifecycle.SessionId,
                _projectLifecycle.Revision),
            CreateManualCameraTriggerRequestInput,
            () => _simulationSession.Engine.CurrentSnapshot,
            () => _simulationSession.RuntimeLoop.CancellationToken,
            _equipmentCommandDispatcher.DispatchCameraCommandAsync,
            ApplyMonitorSnapshot,
            () => ApplyMonitorSnapshot(SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot),
            _manualEquipment.StartManualCameraControlAsync,
            () =>
            {
                _layoutAuthoring!.Reset();
                MarkCameraSourceChanged();
            },
            status =>
            {
                if (!_disposed)
                {
                    StatusMessage = status;
                }
            },
            _runtimeObservabilityJournal.Log,
            RefreshIntegrationContext,
            OpenVisionLanguageService.T,
            HandleCommandException,
            canEditCapture: () => IsSceneEditable,
            activeCaptures: () => ((ISimulationRunRecordSource)_simulationSession.Engine).ActiveCaptures,
            completedRuns: () => RunHistory?.Runs.Select(run => run.Record).ToArray() ?? [],
            projectPath: () => CurrentProjectPath,
            readCaptureSource: (path, capture, token) => RunHistory!.ReadCaptureSourceAsync(path, capture, token),
            applyDefinitionChange: change => _layoutAuthoring!.TryApplyDefinitionChange(change, includeStations: false, includeInputs: true),
            showToast: ShowToast,
            isEditLockedByRun: () => IsEditLockedByRun,
            fixedInputBlockReason: () => SequenceEditor.HasPendingStepDraft || Layout.SelectedComponentEditor?.HasPendingInspectorDraft == true ? "Camera.FixedRun.BlockedPendingInput" : InspectionLink?.HasPendingRequest == true ? "Camera.FixedRun.BlockedPendingRequest" : null,
            latestRequest: LiveVerdictRequestFor,
            runNumber: runId => RunHistory?.RunNumber(runId));
        _camera.RecordedSourceChanged = MarkCameraSourceChanged;
        _camera.CaptureEditor.ChooseIndustrialSample = _mainWpfInteractionHost.SelectIndustrialSample;
        _camera.JudgeRule.ShowDialog = _mainWpfInteractionHost.ShowCameraJudgeRule;
        SequenceGenerationInfoPresenter = _mainWpfInteractionHost.ShowSequenceGenerationInfo;
        _camera.ApplyCaptureSpotChangeWithNotice = (change, notice) => _layoutAuthoring!.TryApplyDefinitionChange(change, includeStations: false, noticeAfterCommit: () => notice);
        _camera.ApplyCameraSetting = _camera.JudgeRule.ApplyRoiDefinitionChange = change =>
        {
            if (!_layoutAuthoring!.TryApplyCameraSetting(change)) return false;
            MarkProjectChanged();
            return true;
        };
        _camera.PropertyChanged += OnCameraPropertyChanged;
        _camera.PresentationNotificationsRaised += OnCameraPresentationNotificationsRaised;
        _camera.RoiPreview.PropertyChanged += OnRoiPreviewPropertyChanged;
        _camera.Frames.SelectionChanged += OnCaptureFrameSelectionChanged;
        if (_recipeAuthoring is not null) _recipeAuthoring.Playback.PropertyChanged += OnDryRunPlaybackPropertyChanged;
        DigitalIo = new DigitalIoCommissioningViewModel(
            _simulationCommandPresentationDispatcher.DispatchDigitalIoAsync)
        {
            ProjectLookup = () => CurrentProject,
            RevisionLookup = () => _projectLifecycle.Revision,
            ForceToastActionNotifier = (text, actionText, action) => ShowToast(text, actionText, action)
        };
        DigitalIo.Signals.CollectionChanged += OnSceneIoTagSignalsChanged;
        // 대기 중 보관 강제값도 앱 막대 " · 강제 n"에 보이도록 건수가 바뀔 때 알린다.
        DigitalIo.PropertyChanged += (_, e) => { if (!_disposed && e.PropertyName == nameof(DigitalIoCommissioningViewModel.ForcedCount)) { OnPropertyChanged(nameof(RunForcedCaptionText)); OnPropertyChanged(nameof(HasRunForcedCaption)); } };
        _conditionsModule = MachineModules.Current.Get<IConditionsShellModule>();
        FaultManager = _conditionsModule?.CreateFaults(_simulationCommandPresentationDispatcher.DispatchFaultAsync, () => CurrentProject, () => _projectLifecycle.Revision) ?? new InactiveFaultManager();
        FaultManager.PropertyChanged += OnFaultEditingAvailabilityChanged;
        CreateInspectionLink(integrationSettingsPath);
        // 따라 하기는 검사 연동의 과제를, 예제 고르기는 따라 하기의 안내 패널을 읽으므로 이 순서를 지킨다.
        CreateLessons();
        RecipeGallery = CreateRecipeGallery();
        if (RecipeGallery is not null) RecipeGallery.PropertyChanged += OnRecipeGalleryPropertyChanged;
        _camera.BuiltInJudgment = () => IsBuiltInJudgment;
        RuntimeDebugger = new RuntimeDebuggerViewModel(DispatchRuntimeDebuggerCommandAsync);
        RuntimeDebugger.GetConditionsAtRunStart = () => _visionConditionsAtRunStart;
        RuntimeDebugger.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(RuntimeDebuggerViewModel.LastSequenceError)) return;
            RaiseCanExecuteChanged(_openStopTarget);
            InspectionLink?.Refresh(Extensibility.StudioInspectionRefresh.Status);
            _camera.RefreshLiveVerdict();
            if (RuntimeDebugger.LastSequenceError is { Error.Code: SequenceExecutionErrorCode.VisionResultTimedOut } timeout)
            {
                InspectionLink?.ObserveTimeout(timeout.ProjectId, timeout.TargetId);
                UpdateResponseWaitTimer();
            }
        };
        FaultManager.ToastNotifier = text => ShowToast(text);
        FaultManager.ToastActionNotifier = (text, actionText, action) => ShowToast(text, actionText, action);
        RuntimeDebugger.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(RuntimeDebuggerViewModel.IsPausedForContinuation)) FaultManager.SetPaused(RuntimeDebugger.IsPausedForContinuation); };
        var diagnosticsModule = MachineModules.Current.Get<IDiagnosticsShellModule>();
        DeviceStepMatrix = diagnosticsModule?.CreateDeviceStepMatrix() ?? new DeviceStepMatrixViewModel();
        _hasAlarmBand = diagnosticsModule is not null;
        var navigateAlarmCause = CreateRelayCommand(parameter => TryNavigateRuntimeError(parameter, fromCurrentAlarmBand: true), CanNavigateRuntimeError);
        RuntimeAlarmBand = diagnosticsModule?.CreateAlarmBand(this, navigateAlarmCause) ?? new RuntimeAlarmBandViewModel(RuntimeDebugger, () => CurrentProject);
        RuntimeAlarmBand.PropertyChanged += (_, args) => { if (args.PropertyName is nameof(RuntimeAlarmBandViewModel.TitleText) or nameof(RuntimeAlarmBandViewModel.IsVisible)) { OnPropertyChanged(nameof(RunAlarmProblemText)); OnPropertyChanged(nameof(HasRunAlarmProblem)); OnPropertyChanged(nameof(HasAnyProblemListRows)); OnPropertyChanged(nameof(ProblemListCount)); } };
        // 외부 트리거 대기 띠는 진단 모듈이 맡는다. 모듈이 없으면(공개판) 띠가 없고, 자동 트리거 설정은 실행 확인 창에서만 바꾼다.
        _externalTriggerBand = diagnosticsModule?.CreateExternalTriggerBand(this,
            command => _simulationCommandPresentationDispatcher.DispatchDigitalIoAsync(command),
            () => !IsSceneEditable || IsEditLockedByRun,
            SetAutoTrigger);
        PropertyChanged += (_, args) => { if (args.PropertyName is nameof(IsSceneEditable) or nameof(IsRunning) or nameof(IsBatchRunning) or nameof(HasAutomaticRun)) OnPropertyChanged(nameof(CanOfferCameraArmFix)); };
        PropertyChanged += (_, args) => { if (args.PropertyName is nameof(IsSceneEditable) or nameof(IsRunning) or nameof(IsBatchRunning) or nameof(HasAutomaticRun)) Layout.SelectedComponentEditor?.RefreshTableNgRepick(); };
        // [연속 실행]이 묶이는 명령은 자동 실행 정의 유무에 따라 달라진다(RunButtonCommand).
        PropertyChanged += (_, args) => { if (args.PropertyName == nameof(HasAutomaticRun)) OnPropertyChanged(nameof(RunButtonCommand)); };
        // 편집 잠금 조건 IsEditLockedByRun에 자동 실행·일괄 실행이 들어 있고, 두 상태는 이 속성 알림으로 드러난다.
        PropertyChanged += (_, args) => { if (args.PropertyName is nameof(IsSceneEditable) or nameof(IsRunning) or nameof(IsDesignMode) or nameof(IsBatchRunning) or nameof(RunButtonText)) { RuntimeAlarmBand.RefreshEditState(); _externalTriggerBand?.Refresh(); } };
        // 비전 설정의 편차 안내 · 프리셋 단추는 촬영 편집기의 CanEdit(= IsSceneEditable)를 읽는다. 실행이 끝나 편집이 풀리면 다시 읽게 한다(역할 실습 D6).
        PropertyChanged += (_, args) => { if (args.PropertyName is nameof(IsSceneEditable) or nameof(IsDesignMode)) _camera?.CaptureEditor.RefreshEditState(); };
        // 장비 배치 라이브러리 위 잠금 안내(IsEquipmentEditLockVisible)는 편집 모드 · 실행 상태 · 열린 실행이 바뀔 때 다시 정한다.
        PropertyChanged += (_, args) => { if (args.PropertyName is nameof(IsDesignMode) or nameof(IsRunning) or nameof(HasActiveSimulationRun) or nameof(IsModeTransitioning) or nameof(IsBatchRunning) or nameof(IsConditionBatchRunning)) RefreshEquipmentEditLock(); };
        RuntimeDebugger.Alarms.CollectionChanged += OnBottomAlertStateChanged;
        if (Readiness is not null) Readiness.PropertyChanged += OnBottomAlertStateChanged;
        _runtimeObservabilityPresenter = new(
            _runtimeObservabilityJournal,
            _camera.VisionEvidence,
            RuntimeDebugger);
        LogMessages = _runtimeObservabilityPresenter.LogMessages;
        _layoutAuthoring = new LayoutAuthoringWorkspace(
            Layout,
            () => CurrentProject,
            ResolveLayoutAuthoringUnitId,
            () => IsSceneEditable,
            () => _isApplyingProject,
            () => !_disposed && !_sessionCloseRequested,
            () => MarkProjectChanged(),
            UpdateRunToolAvailability,
            RefreshDefinitionPresentation,
            () =>
            {
                InvalidateCommands();
                // 배치 편집 기록이 하나 남을 때마다(자동 생성 끄기 · 켜기 · 다시 만들기 · 실행 취소 포함) 흐름도의 자동 생성 칩을 실제 상태로 맞춘다.
                SequenceEditor.RefreshGenerationState();
            },
            status =>
            {
                if (!_disposed)
                {
                    StatusMessage = status;
                }
            },
            _runtimeObservabilityJournal.Log,
            OnLayoutDefinitionChanged,
            (components, impacts) => LayoutComponentRemovalPrompt(components, impacts),
            TryResolvePendingPlacementDraft,
            addedComponentId =>
            {
                if (!Navigation.IsRecipeConnectionsOpen) return;
                Navigation.SelectedDocumentTabIndex = 0;
                if (Navigation.SelectedDocumentTabIndex != 0) return;
                Layout.Select(addedComponentId);
                Navigation.CloseRecipeConnectionsCommand.Execute(null);
            },
            generateSequences: unitId => GenerateUnitSequencesWithTableNgPick(unitId),
            previewSequences: unitId => UnitSequenceGenerationWorkflow.Preview(CurrentProject, unitId, id => SequenceEditor.HasPendingStepDraft && SequenceEditor.SelectedSequence?.UnitId == id),
            sequenceGenerationUnitIdProvider: ResolveSequenceGenerationUnitId,
            // 이 두 인자는 끌기 시작(Begin)에서만 쓰인다. 적용하지 않은 속성 입력이 있어도 끌기를 막고 사유만 다르게 알린다(spec5:637).
            isEditLocked: () => IsEditLockedByRun || HasPendingPropertyInput,
            notifyEditLocked: () => ShowToast(OpenVisionLanguageService.T(IsEditLockedByRun ? "Shell.EditLockedToast" : "Shell.DragPendingEditToast")),
            showActionNotice: ShowToast,
            showStepTableNotice: ShowStepTableNotice,
            isSimulationViewLocked: () => Navigation.IsSimulationOverviewWorkspace,
            notifySimulationViewLocked: () => ShowToast(OpenVisionLanguageService.T("Shell.SimViewDragLockedToast")),
            openStep: (sequenceId, stepId) => NavigateVerificationStep(sequenceId, stepId),
            confirmSequenceGeneration: _mainMessageDialogHost.ConfirmSequenceGeneration,
            chooseTouchedSequence: _mainMessageDialogHost.ChooseTouchedSequence,
            confirmConveyorSnap: _mainMessageDialogHost.ConfirmConveyorSnap,
            isSequenceRunLocked: () => IsEditLockedByRun,
            isCameraExitEditBlocked: () => HasActiveSimulationRun || SequenceEditor.HasPendingStepDraft,
            showRepairAndStepTableNotice: ShowRepairAndStepTableNotice,
            projectRevision: () => _projectLifecycle.Revision,
            displayRevision: () => _projectLifecycle.DisplayRevision,
            restoreDisplayRevision: RestoreProjectDisplayRevision,
            showCameraMountNotice: ShowCameraMountNotice);
        _layoutAuthoring.CompleteConfirmedGeneration = CompleteFreshAutomaticRun;
        _layoutAuthoring.PrepareCameraRestore = Camera.PrepareHistoryRestore;
        bool CanShowImpact() => !_disposed && !IsModeTransitioning && Navigation.IsEquipmentWorkspace &&
            Layout.SelectionCount == 1 && Layout.SelectedItem?.Component is not null && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen;
        ShowPlacementImpactCommand = new RelayCommand(_ =>
        {
            if (CanShowImpact()) _mainMessageDialogHost.ShowPlacementImpact(LayoutPlacementImpact.Describe(CurrentProject, Layout));
        }, _ => CanShowImpact());
        bool CanSuggestPlacement() => CanReviewAlignment() && Layout.SelectionCount == 1 &&
            Layout.SelectedItem?.Component?.Kind is LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor or LayoutComponentKind.PneumaticCylinder;
        SuggestPlacementCommand = new RelayCommand(_ =>
        {
            if (!CanSuggestPlacement()) return;
            var project = CurrentProject;
            var revision = _projectLifecycle.Revision;
            _layoutAuthoring.ReviewPlacement(_mainMessageDialogHost.ChoosePlacement,
                () => CanSuggestPlacement() && ReferenceEquals(project, CurrentProject) && revision == _projectLifecycle.Revision);
        }, _ => CanSuggestPlacement());
        var replacement = new DeviceReplacement();
        bool CanReplaceDevice() => CanReviewAlignment() && Layout.SelectionCount == 1 && Layout.SelectedItem?.Component is not null;
        ReplaceDeviceCommand = CreateAsyncCommand(_ => replacement.ReviewAsync(this, _mainMessageDialogHost.ChooseReplacement, CanReplaceDevice), _ => CanReplaceDevice());
        bool CanCheckClearance() => CanReviewAlignment() && Layout.CanCheckClearance;
        CheckLayoutClearanceCommand = new RelayCommand(_ =>
        {
            if (!CanCheckClearance()) return;
            var layout = Layout.Definition!;
            var report = LayoutClearance.Check(CurrentProject, layout, Layout.SelectedItem!.Component!);
            _mainMessageDialogHost.ShowLayoutClearance(LayoutClearanceText.Describe(report, DeviceDisplayTag.ForLayout(CurrentProject, layout)));
        }, _ => CanCheckClearance());
        ReviewAlignmentCommand = new RelayCommand(parameter =>
        {
            if (parameter is not LayoutSelectionAlignment alignment || !CanReviewAlignment()) return;
            var project = CurrentProject;
            var revision = _projectLifecycle.Revision;
            _layoutAuthoring.ReviewAlignment(alignment, _mainMessageDialogHost.ConfirmAlignment,
                () => CanReviewAlignment() && ReferenceEquals(project, CurrentProject) && revision == _projectLifecycle.Revision);
        }, _ => CanReviewAlignment());
        var alignEnds = new SceneMoveRequest(SceneViewportMoveAction.AlignConveyor, default);
        bool CanAlignEnds() => Navigation.IsEquipmentWorkspace && Layout.IsLineAlignmentActive &&
            Layout.IsSingleConveyorSelected && IsSceneEditable && SceneMoveRequestedCommand.CanExecute(alignEnds);
        AlignConveyorCommand = new RelayCommand(_ =>
        {
            if (CanAlignEnds()) SceneMoveRequestedCommand.Execute(alignEnds);
        }, _ => CanAlignEnds());
        _conveyorTransfer = new ConveyorTransferCheck(_mainMessageDialogHost.ShowConveyorTransfer, ShowToast);
        CheckConveyorTransferCommand = new AsyncRelayCommand(_ =>
        {
            var project = CurrentProject;
            var selection = Layout.SelectedItem!.Component!;
            long revision = _projectLifecycle.Revision;
            return _conveyorTransfer.RunAsync(project, Layout.Definition!, selection,
                () => CanCheckConveyorTransfer() && ReferenceEquals(project, CurrentProject) &&
                    ReferenceEquals(selection, Layout.SelectedItem?.Component) && revision == _projectLifecycle.Revision);
        }, _ => CanCheckConveyorTransfer(), HandleCommandException);
        MaterialFlowSettings = new MaterialFlowSettingsViewModel(() => CurrentProject, ResolveLayoutAuthoringUnitId,
            () => IsSceneEditable && !_isApplyingProject && !_disposed,
            () => { MarkProjectChanged(); RefreshDefinitionPresentation(null); InvalidateCommands(); },
            change => _layoutAuthoring.TryApplyDefinitionChange(change));
        UnitSettings = new UnitSettingsDialogViewModel(() => CurrentProject, TryApplyUnitSettingsAsked,
            () => IsEquipmentSlotsPanelOpen = false,
            unitId => { if (MoveWholeUnitCommand.CanExecute(unitId)) MoveWholeUnitCommand.Execute(unitId); })
        {
            CommitHandoff = plan =>
            {
                if (SequenceEditor.HasPendingStepDraft || Layout.SelectedComponentEditor?.HasPendingInspectorDraft == true ||
                    !_layoutAuthoring.TryConnectConveyors(plan)) return false;
                MarkProjectChanged();
                RefreshDefinitionPresentation(Layout.SelectedItem?.Id);
                return true;
            }
        };
        MaterialFlowSettings.RunSettingsApplied = () =>
        {
            var flow = CurrentProject.MaterialFlow;
            var lanes = MaterialFlowRuntimeProviders.FeedLaneCount(CurrentProject);
            var unit = lanes > 1 && flow.TotalFeedCount is int each ? RunStartFeedLines.LaneSummary(lanes, each)
                : flow.Enabled
                ? (flow.TotalFeedCount is { } fed ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.FeedUnit"), fed) : OpenVisionLanguageService.T("R24.UnlimitedFeed"))
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.RepeatUnit"), flow.TotalFeedCount ?? 5);
            ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.SettingsAppliedToast"), unit));
        };
        _authoringTools = MachineModules.Current.Get<IAuthoringShellModule>()?.Create(this);
        CloneUnitCommand = CreateRelayCommand(_ => _mainWpfInteractionHost.OpenUnitTool(_authoringTools, UnitTool.CloneUnit));
        ProcessTemplateCommand = CreateRelayCommand(_ => _mainWpfInteractionHost.OpenUnitTool(_authoringTools, UnitTool.ProcessTemplate));
        SaveUnitBlueprintCommand = CreateRelayCommand(_ => _mainWpfInteractionHost.OpenUnitTool(_authoringTools, UnitTool.SaveBlueprint));
        OpenUnitBlueprintLibraryCommand = CreateRelayCommand(_ => _mainWpfInteractionHost.OpenUnitTool(_authoringTools, UnitTool.BlueprintLibrary));
        OpenFloorZoneCommand = CreateRelayCommand(_ => _mainWpfInteractionHost.OpenUnitTool(_authoringTools, UnitTool.FloorZone));
        OpenSceneLayersCommand = CreateRelayCommand(_ => _mainWpfInteractionHost.OpenUnitTool(_authoringTools, UnitTool.SceneLayers));
        OpenDeviceCatalogCommand = CreateRelayCommand(_ => _mainWpfInteractionHost.OpenUnitTool(_authoringTools, UnitTool.DeviceCatalog));
        OpenBlockTemplateCommand = CreateRelayCommand(_ => OpenMenuStepDraft(StepDraftKind.BlockTemplate));
        OpenSensorCommandDraftCommand = CreateRelayCommand(_ => OpenMenuStepDraft(StepDraftKind.SensorCommand));
        OpenIntegrationWizardCommand = CreateRelayCommand(_ => _mainWpfInteractionHost.OpenIntegrationWizard(InspectionLink));
        _runTools = verificationModule?.CreateRunTools(this);
        CreateImageTools();
        OpenMaterialFlowSetupCommand = CreateRelayCommand(_ =>
        {
            if (!IsSceneEditable || !TryResolvePendingPlacementDraft()) return;
            var unitId = IsEquipmentComponentLibraryDialogOpen ? EquipmentComponentLibraryUnitId : ResolveLayoutAuthoringUnitId();
            IsEquipmentComponentLibraryDialogOpen = false;
            if (unitId is not null) Layout.ShowUnit(unitId);
            MaterialFlowSettings.OpenCommand.Execute(null);
        }, _ => IsSceneEditable && Navigation.IsEquipmentWorkspace);
        Settings = new StudioSettingsViewModel(this, StudioUiPreferenceStore.CreateDefault());
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IStudioSettings.RecentRecipeCount)) RefreshRecentRecipes();
            else if (e.PropertyName == nameof(IStudioSettings.ShowAttention)) OnPropertyChanged(nameof(HasVerificationAttention));
        };
        if (VerificationCases is not null) VerificationCases.AutoOpenCauseCard = () => Settings.AutoOpenCauseCard;
        RefreshRecentRecipes();
        // [되돌리기]는 마지막 정상 레시피 사본이 있을 때만 켜진다. 클립보드 실패는 패널이 CopyFailed 토스트로 처리한다.
        InternalError = new InternalErrorPanelViewModel(TryRestoreLastGoodRecipe, MainWpfInteractionHost.CopyToClipboard, ShowToast, () => _lastGoodRecipeJson is not null);
        ScheduleLastGoodRecipeCapture();
        var historyModule = MachineModules.Current.Get<IHistoryShellModule>();
        RunHistory = (historyModule is null ? (RunHistoryFactory)((store, project, canApply, dispatch, inspections, report, open, canOpen) => new RunHistoryViewModel(store, project, canApply, dispatch, inspections, report, open, canOpen)) : historyModule.Factory(this))(
            MachineModules.Current.Get<IRunRecordStoreFactory>()?.Open(GetRunHistoryDirectory()) ?? new SessionRunRecordStore(), () => CurrentProject,
            () => !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsValidationBusy && !IsRunning
                && !_simulationSession.IsShutdownRequested && !_simulationSession.Engine.CurrentSnapshot.AutomaticRun.IsActive
                && !_simulationSession.Engine.CurrentSnapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Running),
            action => _mainWpfInteractionHost.DispatchOnUiThreadAsync(() => { action(); return Task.CompletedTask; }),
            record => InspectionLink?.CaptureRun(record) ?? [],
            message => { if (!_disposed) StatusMessage = message; _runtimeObservabilityJournal.Log("RunHistory", message); },
            OpenRunCaptureCameraSettings, CanOpenRunCaptureCameraSettings);
        RunHistory.KeepCount = () => Settings.RunHistoryKeep;
        RunHistory.OpenCaptureInVision = OpenRunCaptureInVision;
        RunHistory.OpenProductExitStep = (sequenceId, stepId) =>
        {
            if (!CanNavigateSequenceUnits || !Navigation.HasSequenceEditing || HasPendingPropertyInput
                || SequenceEditor.HasPendingStepDraft || SequenceEditor.IsSelectingRouteDestination
                || RunHistory.HasUnfinishedChange || !NavigateVerificationStep(sequenceId, stepId)) return false;
            SequenceEditor.IsProcessSummary = false;
            return Navigation.IsSequenceWorkspace && SequenceEditor.SelectedSequence?.Id == sequenceId
                && SequenceEditor.SelectedStep?.Id == stepId;
        };
        historyModule?.Connect(this);
        var recordedRuns = (FixedStepSimulationEngine)_simulationSession.Engine;
        RunHistory.StartRecording(AttachInspectionWaits(TagTrialRuns(recordedRuns.RunRecordReader)), recordedRuns.ObserveCylinderResets());
        RunHistory.Runs.CollectionChanged += OnRunCaptureCatalogChanged;
        RunHistory.LoadProject();
        _runtimeProjectionCoordinator = new(
            _sessionParticipants.ApplySnapshot,
            SimulationWorkspace,
            DigitalIo,
            FaultManager,
            RuntimeDebugger,
            _camera.VisionEvidence,
            value =>
            {
                if (!_disposed)
                {
                    IsRunning = value;
                }
            },
            snapshot => RefreshManualEquipmentProjection(snapshot),
            () =>
            {
                if (!_disposed)
                {
                    _camera.RefreshProjection();
                }
            });
        RunResultSummary = new RunResultSummaryViewModel(RunHistory, () => CurrentProject,
            openIntegration: OpenCameraIntegrationSettings,
            isConditionStillOn: name => FaultManager?.VisionConditions is { } live && live.ResponseMode.ToString() == name,
            disableCondition: _ =>
            {
                if (FaultManager?.VisionConditions is not { } live) return;
                live.ResponseMode = InspectionResponseMode.FollowRecipe;
                ShowToast(OpenVisionLanguageService.T("Alarm.BandConditionsOffToast"));
            },
            addNgExit: unitId => { if (IsEditLockedByRun) ShowEditLockedHint(); else _layoutAuthoring.TryAddNgExit(unitId); },
            regenerate: unitId => { if (IsEditLockedByRun) ShowEditLockedHint(); else _layoutAuthoring.TryGenerateUnitSequence(unitId); },
            canEdit: () => IsSceneEditable && !IsEditLockedByRun,
            findRunFault: FindRecordedRunFault, openFaultStep: NavigateVerificationStep,
            addBranch: unitId =>
            {
                if (Navigation.ReturnFromResultsCommand.CanExecute(null)) Navigation.ReturnFromResultsCommand.Execute(null);
                TryAddJudgmentBranch(unitId);
            });
        RunResultSummary.AttachNavigation(Navigation, ShowEquipmentUnitCommand);
        FaultManager.VisionConditions.Changed += (_, _) => RunResultSummary.RefreshWaitCondition();
        PropertyChanged += (_, args) => { if (args.PropertyName is nameof(IsSceneEditable) or nameof(IsRunning) or nameof(IsBatchRunning) or nameof(HasAutomaticRun)) RunResultSummary.RefreshNgRoutes(); };
        RunHistory.PropertyChanged += OnRunHistorySessionRunChanged;
        _selectionSynchronization = new(
            ProjectTree,
            Layout,
            Properties,
            _recipeAuthoring?.Connections,
            SequenceEditor,
            _camera.Selection,
            () => CurrentProject,
            () => SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot,
            snapshot => _runtimeProjectionCoordinator.UpdateSelectedAxis(
                snapshot,
                CreateRuntimeProjectionSelection()),
            OnProjectTreeSelectionPresentationChanged,
            OnLayoutSelectionPresentationChanged,
            OnAxisDefinitionChanged,
            OnAnalogChannelDefinitionChanged,
            status =>
            {
                if (!_disposed)
                {
                    StatusMessage = status;
                }
            }, canEditAxisDefinition: () => IsSceneEditable && !_disposed,
            isSimulationOverview: () => Navigation.IsSimulationOverviewWorkspace);
        _selectionSynchronization.PropertyChanged += OnSelectionSynchronizationPropertyChanged;
        Layout.PropertyChanged += OnEquipmentLibraryLayoutPropertyChanged;
        SimulationWorkspace.PropertyChanged += OnSimulationWorkspacePropertyChanged;
        SequenceEditor.DefinitionChanged += OnSequenceDefinitionChanged;
        SequenceEditor.StartCheckErrorCountProvider = StartCheckErrorCount;
        SequenceEditor.ConfirmStepDelete = prompt => !Settings.ConfirmDeleteDeviceStep || _mainMessageDialogHost.ConfirmStepDelete(prompt);
        SequenceEditor.CommitSequenceEdit = _layoutAuthoring.TryCommitSequenceEdit;
        DockSequence.QuickEdit = SequenceEditor.QuickEdit;
        // 순서 도크 진행 막대(시안 #41): 관찰 행이 갱신될 때마다 실행 중 스텝의 경과/한도를 레인 스텝 줄에 전달한다.
        RuntimeDebugger.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(RuntimeDebuggerViewModel.SequenceStateText) or nameof(RuntimeDebuggerViewModel.SequenceObservations)) DockSequence.UpdateProgress(RuntimeDebugger.SequenceObservations); };

        _isApplyingProject = true;
        try
        {
            ApplyProjectPresentation(CurrentProject);
            RuntimeDebugger.LoadProject(CurrentProject, resetSession: true);
            _passedSteps.Reset();
            _layoutAuthoring.Reset();
            _sessionParticipants.RestoreEvidence();
            _camera.RestoreEvidence();
            var initialSnapshot = _simulationSession.Engine.CurrentSnapshot;
            SceneSnapshots.Publish(initialSnapshot);
            ApplyMonitorSnapshot(initialSnapshot);
        }
        finally
        {
            _isApplyingProject = false;
        }
        // 처음 연 레시피도 파일로 연 레시피(OnProjectRuntimeApplicationStateChanged)처럼 실행 도구 사용 가능 상태를 맞춘다. 빠지면 편집 모드에서 설비 이상 조작이 꺼진 채 남는다.
        UpdateRunToolAvailability();
        if (initialProject is null)
        {
            SimulationWorkspace.SaveProjectScenario(CurrentProject.Simulation);
        }
        AcceptCurrentProjectAsSaved();
        _runtimeObservabilityJournal.Log("System", "Deterministic machine runtime ready · fixed step 5 ms");

        _disposeShellResourcesCallback = DisposeShellResources;
        _simulationSession.Start(new SimulationSessionStartup
        {
            ProjectId = CurrentProject.Id,
            InitialRuntime = initialRuntime,
            GetRunControlState = () => new SimulationRunControlState(
                _isApplyingProject,
                IsValidationBusy,
                // 실행 뒤 장비 배치에서 편집으로 돌아왔어도 끝난 실행이 엔진에 남은 동안은 실행이 끝났을 때와 같이 "초기화 후 시작" · [초기화]를 허용한다.
                IsRunMode || IsFinishedRunKeptForEditing,
                IsRunning,
                _runtimeDefinitionDirty,
                HasAutomaticRun,
                RuntimeProjection.AutomaticRun.IsConfigured,
                RuntimeProjection.AutomaticRun.IsActive,
                HasEmbeddedSequence,
                CurrentProject.Axes.Count > 0,
                HasAuthoredLayout,
                HasVirtualCamera,
                HasCycleStartInput,
                RuntimeProjection.CycleStartInput == true,
                FaultManager.HasActiveFaults,
                RuntimeProjection.ControlOwner,
                RuntimeProjection.CurrentSequence?.Status,
                ActiveSequenceId)
            {
                ResetRetrySequenceId = _simulationSession.Engine.CurrentSnapshot.ResetRetrySequenceId,
                HasTerminalAlarm = IsTerminalAlarmSnapshot(_simulationSession.Engine.CurrentSnapshot),
                AutomaticExternalInspectionEnabled = !IsFirstUseBuiltInExample && WaitsForExternalInspection,
                AuthoredAutomaticStart = ReadAuthoredAutomaticStart(),
                RequiresLineStartQualification = CurrentProject.ExtensionData?.ContainsKey(IStudioLineStartQualification.ProjectMarker) == true,
                IsManualControlEntryPending = _manualEquipment.IsStartingManualControl,
                AutomaticExternalInspectionWaiting = WaitsForExternalInspection
                    && _simulationSession.Engine.CurrentSnapshot.RunMode == SimulationRunMode.Paused
                    && _simulationSession.Engine.CurrentSnapshot.AutomaticRun.IsActive
                    && _simulationSession.Engine.CurrentSnapshot.Cameras.Any(camera =>
                        camera.State == VirtualCameraState.AwaitingExternalResult)
            },
            EnsureRuntimeDefinitionApplied = EnsureRuntimeDefinitionAppliedAsync,
            PrepareAutomaticExternalInspection = PrepareExternalInspectionAsync,
            QualifyAutomaticStart = QualifyAutomaticStartAsync,
            SetDesignMode = value =>
            {
                if (!_disposed)
                {
                    IsDesignMode = value;
                }
            },
            SetRunning = value =>
            {
                if (!_disposed)
                {
                    IsRunning = value;
                }
            },
            ApplySnapshot = snapshot =>
            {
                if (!_disposed)
                {
                    ApplyMonitorSnapshot(snapshot);
                }
            },
            CancelVisionCapture = () =>
            {
                if (!_disposed)
                {
                    CancelManualCameraPreparation();
                    _captureGeneration?.Cancel();
                    InspectionLink?.CancelAutomaticRequest();
                }
            },
            SetStatus = status =>
            {
                if (!_disposed)
                {
                    StatusMessage = status;
                }
            },
            Log = (category, message) =>
            {
                if (!_disposed)
                {
                    _runtimeObservabilityJournal.Log(category, message);
                }
            },
            NotifyCommandsChanged = () =>
            {
                if (!_disposed)
                {
                    if (_isManualControlEntryReady) RefreshManualEquipmentProjection(invalidateCommands: false);
                    InvalidateCommands();
                    // 알람 띠 [알람 초기화]는 실행 제어가 한가할 때만 누를 수 있으므로 명령 상태가 바뀔 때 다시 정한다.
                    if (RuntimeAlarmBand?.IsVisible == true) RuntimeAlarmBand.RefreshResetAvailability();
                    // 실행 제어가 한가해지는 때(1사이클 완료 뒤 일시정지 처리 끝 등)가 실행이 끝난 마지막 신호다. 실행 제어의 직렬 구간이 풀린 뒤 UI 스레드에서 본다.
                    _uiDispatcher.BeginInvoke(new Action(() => ResumeEditingAfterFinishedRun()));
                }
            },
            Dispatch = action =>
            {
                if (_disposed && action != _disposeShellResourcesCallback)
                {
                    return Task.CompletedTask;
                }

                return _mainWpfInteractionHost.DispatchAsync(() =>
                {
                    if (!_disposed || action == _disposeShellResourcesCallback)
                    {
                        action();
                    }
                });
            },
            DispatchAfterDispose = action => _mainWpfInteractionHost.DispatchAsync(action),
            YieldToInput = _mainWpfInteractionHost.YieldToInputAsync,
            PublishSnapshot = snapshot =>
            {
                if (!_disposed)
                {
                    SceneSnapshots.Publish(snapshot);
                }
            },
            CanApplySnapshot = CanApplyRuntimeSnapshot,
            OnInitialRuntimeApplied = () =>
            {
                if (_disposed)
                {
                    return;
                }

                ApplyMonitorSnapshot(_simulationSession.Engine.CurrentSnapshot);
                _runEvidence?.Restore();
                // 런타임이 적용되면 CanRun이 참이 된다. 입력(마우스 · 키)이 없으면 WPF가 명령 상태를 다시 묻지 않아 1사이클 실행 단추가 꺼진 채 남으므로 직접 알린다. 이 콜백은 UI 디스패치 안에서 실행된다.
                InvalidateCommands();
            },
            OnInitialConfigurationRejected = detail =>
            {
                if (_disposed)
                {
                    return;
                }

                _runtimeObservabilityJournal.Log(
                    "Runtime",
                    $"Initial configuration rejected · {detail}");
                _runTools?.RefreshDiagnostics();
            },
            OnRuntimeEvent = runtimeEvent =>
            {
                if (_disposed)
                {
                    return;
                }

                _runtimeObservabilityPresenter.RecordRuntimeEventPresentation(runtimeEvent);
                InspectionLink?.ObserveEvent(runtimeEvent);
                _runTools?.RefreshDiagnostics();
                if (runtimeEvent.Code == "ImageGenerationRequestReady")
                {
                    _ = _captureGeneration?.HandleRequestReadyAsync();
                }
            },
            OnTerminated = termination =>
            {
                if (!_disposed)
                {
                    _runtimeObservabilityPresenter.RecordEngineTermination(termination);
                    _runTools?.RefreshDiagnostics();
                }
            },
            OnUnhandledException = HandleRuntimeLoopException,
            OnCanonicalEvent = runtimeEvent =>
            {
                _passedSteps.Apply(runtimeEvent);
                _runtimeObservabilityPresenter.RecordCanonicalRuntimeEvent(
                    runtimeEvent,
                    _simulationSession.Engine.CurrentSnapshot);
            },
            OnCanonicalJournalCompleted = journal =>
            {
                if (!_disposed)
                {
                    _runtimeObservabilityPresenter.RecordCanonicalEventJournalCompleted(journal);
                    _runTools?.RefreshDiagnostics();
                }
            },
            Workspace = SimulationWorkspace,
            RunEvidence = _runEvidence,
            Participants = _sessionParticipants,
            ObserveProjectSave = _projectLifecycle.ObserveSaveAsync,
            ObserveCameraAcquisition = _camera.ObserveAsync,
            ObserveScenarioBatch = timeout => _runEvidence?.ObserveBatchAsync(timeout)
                ?? Task.FromResult(new SimulationScenarioBatchParticipantResult(SimulationScenarioBatchParticipantOutcome.Idle)),
            ObserveParticipants = _sessionParticipants.ObserveAsync,
            ObserveIntegration = timeout => InspectionLink?.ObserveAsync(timeout)
                ?? Task.FromResult(new Extensibility.StudioSessionParticipantResult(Extensibility.StudioSessionParticipantOutcome.Idle)),
            ResolveUnsavedChanges = async () =>
            {
                if (_disposed)
                {
                    return false;
                }

                var resolved = await TryResolveUnsavedChangesAsync();
                return !_disposed && resolved;
            },
            SetCloseAdmission = isRequested =>
            {
                if (_disposed && !isRequested)
                {
                    return;
                }

                SetSessionCloseAdmission(isRequested);
            },
            RecordShutdownDiagnostic = diagnostic =>
            {
                if (!_disposed)
                {
                    _runtimeObservabilityPresenter.RecordShutdownDiagnostic(diagnostic);
                }
            }
        });
        _isManualControlEntryReady = true;
        RefreshManualEquipmentProjection();
        _shellNavigation.PropertyChanged += OnShellNavigationPropertyChanged;
        // 재생 헤드 미리보기는 2. 시퀀스 편집에서 편집할 수 있을 때만 켠다. 단계 · 편집 가능 여부가 바뀌면 다시 계산한다.
        _shellNavigation.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellNavigationViewModel.IsSequenceWorkspace)) SequencePlayback.Refresh();
        };
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsSceneEditable)) SequencePlayback.Refresh();
            // 실행 모드에 남은 채 새 실행 · 묶음 실행이 시작되면 재생 미리보기를 끄고 실제 장면을 보인다.
            else if (args.PropertyName is nameof(IsRunning) or nameof(HasActiveSimulationRun) or nameof(IsModeTransitioning) or nameof(IsBatchRunning)
                     or nameof(IsConditionBatchRunning))
                SequencePlayback.RefreshPreviewState();
        };
        _shellNavigation.PropertyChanged += OnInspectionWorkspaceReveal;
        DeviceStepMatrix.StepSelected = SelectDeviceStepMatrixStep;
        DeviceStepMatrix.LiveSignal = id => DigitalIo.Signals.FirstOrDefault(signal => signal.Id == id);
        DeviceStepMatrix.RunNumber = id => RunHistory?.RunNumber(id);
        DigitalIo.Signals.CollectionChanged += (_, _) => { if (!_disposed) DeviceStepMatrix.RefreshSignals(); };
        DeviceStepMatrix.UnitEventSelected = (record, range) =>
        {
            if (RunHistory.TryOpenUnitEventRange(record, range)) Navigation.IsResultsWorkspace = true;
        };
        DeviceStepMatrix.ApplyArchive(RunHistory.Selected?.Record ?? RunHistory.Runs.FirstOrDefault()?.Record);
        _shellNavigation.LanguageChanged += OnLanguageChanged;
        ObserveLessonActions();
        ObserveInspectionTrials();
    }

    #endregion

    #region Properties

    private bool IsScenarioBatchRunning => _runEvidence?.IsBatchRunning == true;
    internal bool IsValidationBusy => IsScenarioBatchRunning || _sessionParticipants.IsBusy;
    internal SimulationRuntimeSnapshotProjection RuntimeProjection => _runtimeProjectionCoordinator.CurrentProjection;
    internal MachineProjectDocument CurrentProject => _projectLifecycle.CurrentProject;

    internal bool HasCameraDevice => CurrentProject.Devices.Any(device => device.Kind == DeviceKind.Camera);
    internal string ProjectDisplayName => _projectLifecycle.DisplayName;
    private string? ActiveSequenceId => CurrentProject.Simulation.AutomaticRun?.SequenceId
        ?? CurrentProject.Sequences.FirstOrDefault()?.Id;
    private VirtualAxisDefinition? CurrentAxisDefinition => RuntimeProjection.CurrentAxis is null
        ? null
        : CurrentProject.Axes.FirstOrDefault(axis =>
            string.Equals(axis.Id, RuntimeProjection.CurrentAxis.Id, StringComparison.Ordinal));
    internal DeviceDefinition? CurrentCameraDefinition =>
        _camera.GetSelectedDefinition(RuntimeProjection.CurrentCamera?.Id);

    internal Func<UnsavedProjectDecision> UnsavedProjectPrompt { get; set; }
    internal Func<PlacementDraftDecision> PlacementDraftPrompt { get; set; }
    internal Func<string, IReadOnlyList<string>, int> EquipmentStepPrompt { get; set; }
    // 지금 묻는 초안의 바뀐 칸 줄(스텝 초안일 때만 채운다). 대화상자가 메시지 아래에 보인다.
    private IReadOnlyList<string> _pendingDraftChangeLines = [];
    internal Action<string> ProjectOpenFailurePresenter { get; set; }
    internal Func<string?> SelectRecoveryProjectPath { get; set; }
    internal Action<string, string, bool> SimulationReadinessResultPresenter { get; set; }
    internal Func<IReadOnlyList<LayoutComponentDefinition>, IReadOnlyList<LayoutComponentRemovalImpact>, bool> LayoutComponentRemovalPrompt { get; set; }
    internal Func<MachineStationDefinition, MachineUnitDefinition, bool> EquipmentUnitRemovalPrompt { get; set; }
    internal Action<string> EquipmentUnitRemovalBlockedPresenter { get; set; }
    internal Func<MachineStationDefinition, bool> EquipmentStationRemovalPrompt { get; set; }
    internal Func<RunStartRequest, RunStartChoice> RunStartPrompt { get; set; }
    internal string? CurrentProjectPath => _projectLifecycle.CurrentPath;
    private StudioHostAdapter? _studioHost;
    /// <summary>모듈 화면에 넘기는 셸 창구(0-f). 처음 부를 때 한 번 만든다.</summary>
    internal OpenVisionLab.MachineStudio.Extensibility.IStudioHost StudioHost => _studioHost ??= new StudioHostAdapter(this);
    internal bool IsSessionCloseRequested => _sessionCloseRequested;

    /// <summary>실행 세션 참여자가 쓰는 셸 쪽 구현(1-c4). 셸이 닫힌 뒤에는 화면을 바꾸지 않는다.</summary>
    private sealed class StudioSessionContext(MainViewModel main) : OpenVisionLab.MachineStudio.Extensibility.IStudioSessionContext
    {
        public TimeSpan FixedStep => SimulationFixedStep;
        public bool IsCloseRequested => main._disposed || main._sessionCloseRequested;
        public bool IsApplyingProject => main._isApplyingProject;
        public bool IsRuntimeDefinitionDirty => main._runtimeDefinitionDirty;
        public bool IsBatchRunning => main.IsScenarioBatchRunning;
        public bool IsConditionScenarioActive => main.ConditionScenario.IsActive;

        public bool CanReturnToEditing => !IsCloseRequested && main.IsRunMode && !main._isModeTransitioning && !main._isApplyingProject && !main.IsValidationBusy
            && !main.IsEditLockedByRun && !main._simulationSession.RunControl.IsBusy && !main._manualEquipment.IsStartingManualControl
            && main.RuntimeProjection.ControlOwner == SimulationControlOwner.Manual;
        public void ReturnToEditing() { if (CanReturnToEditing) main.IsDesignMode = true; }

        public async Task<bool> PrepareRunAsync()
        {
            if (IsCloseRequested || !main._isManualControlEntryReady || main._isModeTransitioning || main._isApplyingProject || main.IsValidationBusy
                || main._simulationSession.RunControl.IsBusy || main._manualEquipment.IsStartingManualControl || main.IsEditLockedByRun
                || main.RuntimeProjection.CurrentSequence?.Status == SequenceExecutionStatus.Running
                || main.IsStationUnitEditorOpen || main.IsBulkMoveEditorOpen || !main.TryResolvePendingPlacementDraft()) return false;
            var sessionId = main._projectLifecycle.SessionId;
            var revision = main._projectLifecycle.Revision;
            if (!await main.EnsureRuntimeDefinitionAppliedAsync() || IsCloseRequested || main._isModeTransitioning || main.IsRunning
                || main._projectLifecycle.SessionId != sessionId || main._projectLifecycle.Revision != revision) return false;
            main.ApplyDesignMode(false);
            return true;
        }

        public Func<bool> CaptureRunContext()
        {
            var sessionId = main._projectLifecycle.SessionId;
            var revision = main._projectLifecycle.Revision;
            var runtimeGeneration = main._simulationSession.Engine.CurrentSnapshot.RuntimeGeneration;
            return () => !IsCloseRequested && !main._isApplyingProject
                && !main._simulationSession.IsShutdownRequested && main.IsRunMode && !main.IsValidationBusy
                && main._projectLifecycle.SessionId == sessionId && main._projectLifecycle.Revision == revision
                && main._simulationSession.Engine.CurrentSnapshot.RuntimeGeneration == runtimeGeneration;
        }

        public string SerializeProject() => main._projectLifecycle.SerializeForEvidence();
        public string ComputeRunInput(string producer, string projectJson) => main.SimulationWorkspace.ComputeRunInput(producer, projectJson);
        public SimulationRuntimeConfiguration BuildRuntime() => BuildRuntimeConfiguration(main.CurrentProject);
        public Task DispatchAsync(Action action) => main._mainWpfInteractionHost.DispatchAsync(action);
        public Task<SimulationCommandResult> EnqueueAsync(SimulationCommand command) => main._simulationSession.Engine.EnqueueCommandAsync(command);
        public Task<SimulationCommandResult> SendAxisAsync(SimulationCommand command, string actionKey, Func<bool>? shouldPresent) => shouldPresent is null
            ? main._equipmentCommandDispatcher.DispatchAxisCommandAsync(command, actionKey)
            : main._equipmentCommandDispatcher.DispatchAxisCommandAsync(command, actionKey, shouldPresent);
        public void SetRunning(bool isRunning) { if (!main._disposed) main.IsRunning = isRunning; }
        public void SetStatus(string text) { if (!main._disposed) main.StatusMessage = text; }
        public void Log(string category, string message) => main._runtimeObservabilityJournal.Log(category, message);
        public void NotifyChanged(bool invalidateCommands) => main.OnSessionParticipantChanged(invalidateCommands);

        public void ShowValidationRecords()
        {
            if (main._disposed) return;
            main.IsValidationRecordsSelected = true;
            main.Navigation.IsResultsWorkspace = true;
        }

        public bool MarkProjectChanged()
        {
            if (main._disposed) return false;
            main.MarkProjectChanged(requiresRuntimeRebuild: false);
            main.Properties.ShowNode(main.ProjectTree.SelectedNode);
            return true;
        }

        public bool ShowDevice(string targetId)
        {
            if (main._disposed) return false;
            var part = main.Layout.Items.FirstOrDefault(item =>
                string.Equals(item.BehaviorBindingId, targetId, StringComparison.Ordinal)
                || string.Equals(item.Id, targetId, StringComparison.Ordinal));
            if (part is not null)
            {
                main.Layout.Select(part.Id);
                main.Navigation.IsEquipmentWorkspace = true;
            }
            return true;
        }
    }

    private sealed class StudioHostAdapter : OpenVisionLab.MachineStudio.Extensibility.IStudioHost,
        OpenVisionLab.MachineStudio.Extensibility.IStudioSelection, OpenVisionLab.MachineStudio.Extensibility.IStudioRunState,
        OpenVisionLab.MachineStudio.Extensibility.IStudioCommands, OpenVisionLab.MachineStudio.Extensibility.IStudioEditing,
        OpenVisionLab.MachineStudio.Extensibility.IStudioLocalizedNotifications
    {
        private readonly MainViewModel _main;

        public StudioHostAdapter(MainViewModel main)
        {
            _main = main;
            main._projectLifecycle.ProjectChanged += () => ProjectChanged?.Invoke(this, EventArgs.Empty);
        }

        public MachineProjectDocument CurrentProject => _main.CurrentProject;
        public string? CurrentProjectPath => _main.CurrentProjectPath;
        public event EventHandler? ProjectChanged;
        public void Notify(string message) => _main.ShowToast(message);
        public void NotifyLocalized(string resourceKey) => _main.ShowLocalizedToast(resourceKey);
        public System.Windows.Window? OwnerWindow => _main.ShellOwner;
        public double ShellScale => _main._mainWpfInteractionHost.CurrentScale;
        public void SetDocumentBackdrop(bool open) => MainWpfInteractionHost.SetDocumentBackdrop(open);
        public string? LatestRunId => _main.LatestRunId is { Length: > 0 } runId ? runId : null;
        public string? SignalDisplayName(string traceTag) => SequenceAuthoringTargetCatalog.TraceTagDeviceName(_main.CurrentProject, traceTag);

        // 1-c 창구 네 갈래. 한 객체가 모두 맡고 Changed는 갈래마다 따로 둔다.
        public OpenVisionLab.MachineStudio.Extensibility.IStudioSelection Selection => this;
        public OpenVisionLab.MachineStudio.Extensibility.IStudioRunState RunState => this;
        public OpenVisionLab.MachineStudio.Extensibility.IStudioCommands Commands => this;
        public OpenVisionLab.MachineStudio.Extensibility.IStudioEditing Editing => this;

        OpenVisionLab.Machine.Core.Layouts.LayoutComponentDefinition? OpenVisionLab.MachineStudio.Extensibility.IStudioSelection.Component => _main.Layout.SelectedItem?.Component;
        OpenVisionLab.Machine.Core.Axes.VirtualAxisDefinition? OpenVisionLab.MachineStudio.Extensibility.IStudioSelection.Axis => _main.CurrentAxisDefinition;
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioSelection.IsAxisStage => _main.HasSelectedAxisStage;
        private EventHandler? _selectionChanged;
        event EventHandler? OpenVisionLab.MachineStudio.Extensibility.IStudioSelection.Changed { add => _selectionChanged += value; remove => _selectionChanged -= value; }

        OpenVisionLab.Machine.Simulation.Snapshots.SimulationSnapshot? OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.Snapshot => _main._simulationSession.Engine.CurrentSnapshot;
        OpenVisionLab.Machine.Simulation.Axis.AxisSnapshot? OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.CurrentAxis => _main.RuntimeProjection.CurrentAxis;
        OpenVisionLab.Machine.Simulation.Snapshots.SimulationSnapshot? OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.DisplaySnapshot => _main.PresentationSnapshot;
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.IsRunMode => _main.IsRunMode;
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.IsRunning => _main.IsRunning;
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.IsBusy => _main._isApplyingProject || _main.IsValidationBusy || _main._runtimeDefinitionDirty;
        SimulationControlOwner OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.ControlOwner => _main.RuntimeProjection.ControlOwner;
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.IsAutomaticRunActive => _main.RuntimeProjection.AutomaticRun.IsActive;
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.IsSequenceRunning => _main.RuntimeProjection.CurrentSequence?.Status == SequenceExecutionStatus.Running;
        private EventHandler? _runStateChanged;
        event EventHandler? OpenVisionLab.MachineStudio.Extensibility.IStudioRunState.Changed { add => _runStateChanged += value; remove => _runStateChanged -= value; }

        /// <summary>셸이 축 시운전 투영을 갱신하는 자리(NotifyAxisCommissioningChanged)에서 부른다. 고른 것 · 실행 상태를 함께 알린다.</summary>
        internal void RaiseRuntimeProjectionChanged()
        {
            _selectionChanged?.Invoke(this, EventArgs.Empty);
            _runStateChanged?.Invoke(this, EventArgs.Empty);
        }

        Task<OpenVisionLab.Machine.Simulation.Commands.SimulationCommandResult> OpenVisionLab.MachineStudio.Extensibility.IStudioCommands.SendAsync(
            OpenVisionLab.Machine.Simulation.Commands.SimulationCommand command, string actionKey, OpenVisionLab.MachineStudio.Extensibility.StudioCommandTarget target) => target switch
            {
                OpenVisionLab.MachineStudio.Extensibility.StudioCommandTarget.Sensor => _main._equipmentCommandDispatcher.DispatchSensorCommandAsync(command, actionKey),
                OpenVisionLab.MachineStudio.Extensibility.StudioCommandTarget.Cylinder => _main._equipmentCommandDispatcher.DispatchCylinderCommandAsync(command, actionKey),
                OpenVisionLab.MachineStudio.Extensibility.StudioCommandTarget.Conveyor => _main._equipmentCommandDispatcher.DispatchConveyorCommandAsync(command, actionKey),
                OpenVisionLab.MachineStudio.Extensibility.StudioCommandTarget.Equipment => _main._equipmentCommandDispatcher.DispatchInspectorCommandAsync(command, actionKey),
                _ => _main._equipmentCommandDispatcher.DispatchAxisCommandAsync(command, actionKey),
            };
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioCommands.CanSendDeviceCommand => _main._manualEquipment.CanSendDeviceCommand;
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioCommands.CanRunManualAction => _main.CanRunInspectorManualAction();
        Task OpenVisionLab.MachineStudio.Extensibility.IStudioCommands.RunManualActionAsync(Func<Task> action) => _main.RunInspectorManualActionAsync(_ => action());
        Task OpenVisionLab.MachineStudio.Extensibility.IStudioCommands.PauseManualControlAsync() => _main.ManualEquipment.PauseInspectorControlAsync();
        bool IStudioCommands.CanStageManualAxisTeaching(VirtualAxisDefinition axis, string name) => _main.CanStageManualAxisTeaching(axis, name);
        Task IStudioCommands.StageManualAxisTeachingAsync(VirtualAxisDefinition axis, string name, Func<bool> isSelectionCurrent) =>
            _main.StageManualAxisTeachingAsync(axis, name, isSelectionCurrent);
        void OpenVisionLab.MachineStudio.Extensibility.IStudioCommands.ReportException(Exception exception) => _main.HandleCommandException(exception);

        bool OpenVisionLab.MachineStudio.Extensibility.IStudioEditing.CanEdit => _main._layoutAuthoring.CanApplyDefinitionChange;
        bool IStudioEditing.TryApplyTeachingBatch(TeachingBatchSelection selection) => _main.TryApplyTeachingBatch(selection);

        bool IStudioEditing.TryConnectTeachingMove(OpenVisionLab.Machine.Sequence.Authoring.TeachingMoveConnection move, bool wait)
        {
            if (!_main.CanReviewAlignment() || _main.IsEquipmentRunOpen || _main.IsEquipmentSinglePartCheckOpen
                || _main.Layout.SelectionCount != 1 || _main.Layout.SelectedItem?.Id != move.ComponentId
                || !_main._layoutAuthoring.CanApplyDefinitionChange || _main.SequenceEditor.IsStepTestBusy
                || !move.TryApply(_main.CurrentProject, wait, _main._layoutAuthoring.TryCommitSequenceEdit)) return false;
            _main.MarkProjectChanged();
            _main.RefreshDefinitionPresentation(move.ComponentId);
            _main.Layout.SelectMany([move.ComponentId], move.ComponentId);
            _main.InvalidateCommands();
            return true;
        }

        bool IStudioEditing.TryOpenTeachingMove(string componentId, string sequenceId, string stepId)
        {
            if (!_main.CanReviewAlignment() || !_main.CanNavigateSequenceUnits || _main.IsEquipmentRunOpen
                || _main.Layout.SelectionCount != 1 || _main.Layout.SelectedItem?.Id != componentId
                || !_main.Layout.EquipmentSelectionStepReferences.Any(item => item.SequenceId == sequenceId && item.StepId == stepId)) return false;
            _main.SequenceEditor.SelectStep(sequenceId, stepId);
            if (_main.SequenceEditor.SelectedSequence?.Id != sequenceId || _main.SequenceEditor.SelectedStep?.Id != stepId) return false;
            _main.Navigation.SelectSimulationTab(1);
            return true;
        }

        // 기존 배치 편집과 같은 경로(변경 전 상태 담기 → 바꾸기 → 되돌리기 한 건)를 쓴다. 바꾼 것이 없다고 하면 변경 표시를 하지 않는다.
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioEditing.Edit(string editName, Func<MachineProjectDocument, bool> change)
        {
            var changed = false;
            using (_main.Layout.EditHistory.BeginEdit(editName))
            {
                if (!_main._layoutAuthoring.TryApplyDefinitionChange(() => changed = change(_main.CurrentProject))) return false;
            }
            if (changed) _main.MarkProjectChanged();
            return changed;
        }

        // 1-c3 전 셸의 [현재값 티칭]과 같은 동작: 되돌리기 기록 없이 바로 바꾸고 변경 표시 · 설정 초안 다시 읽기를 한다.
        bool OpenVisionLab.MachineStudio.Extensibility.IStudioEditing.RecordFromMachine(Func<MachineProjectDocument, bool> change)
        {
            if (_main._disposed || _main._sessionCloseRequested || !change(_main.CurrentProject)) return false;
            _main.MarkProjectChanged();
            _main.Layout.SelectedComponentEditor?.DiscardSettingsDraft();
            return true;
        }
    }

    public string Title
    {
        get => _title;
        private set
        {
            if (SetProperty(ref _title, value)) OnPropertyChanged(nameof(RecipeTitleText));
        }
    }

    public string RecipeTitleText => IsStartupChoiceVisible ? "Machine Studio" : string.IsNullOrWhiteSpace(ProjectDisplayName) ? OpenVisionLanguageService.T("Shell.RecipeUnnamed", "이름 없는 레시피", "Unnamed recipe") : ProjectDisplayName;
    public string RecipeIdentityText => IsStartupChoiceVisible ? string.Empty : $"{ProjectDisplayName} ({CurrentProject.Id})";

    // ---- 시안 셸 대조(A1 T3 · T5 · T8 · T12 · P1 · W5 · FT1 · FT2 · 도움말 · 용어집) ----
    // 창을 띄우는 일은 뷰모델이 Window를 모르므로 ShellWindow가 DataContext를 받을 때 이 훅을 채운다.
    internal Func<string, string?>? RenameRecipePrompt { get; set; }
    internal Func<ProjectStateRows, ProjectStateChoice>? ProjectStatePrompt { get; set; }
    /// <summary>셸 창. 모듈 창의 소유 창으로 쓴다(IStudioHost.OwnerWindow).</summary>
    internal System.Windows.Window? ShellOwner
    {
        get => _mainWpfInteractionHost.Owner;
        set => _mainWpfInteractionHost.Owner = value;
    }
    private ICommand? _openRenameRecipeCommand;
    private ICommand? _openProjectStateCommand;
    private ICommand? _openHelpGlossaryCommand;
    private ICommand? _setThemeModeCommand;

    /// <summary>T3: 제목 줄 레시피 이름 단추 → "레시피 이름 변경" 대화상자.</summary>
    public ICommand OpenRenameRecipeCommand => _openRenameRecipeCommand ??= new RelayCommand(_ => RenameRecipe(), _ => !IsStartupChoiceVisible && RenameRecipePrompt is not null);

    /// <summary>T8: 저장 상태 칩 → "편집·저장·실행 상태" 대화상자.</summary>
    public ICommand OpenProjectStateCommand => _openProjectStateCommand ??= new RelayCommand(_ => OpenProjectState(), _ => !IsStartupChoiceVisible && ProjectStatePrompt is not null);

    /// <summary>
    /// [도움말 · 용어집] 명령. 도움말은 모듈이 더한다(StudioMenuPlacements.Help). 모듈이 없으면 null이고
    /// 셸은 단추 · 메뉴 항목을 만들지 않는다(HasHelp).
    /// </summary>
    public ICommand? OpenHelpGlossaryCommand => _openHelpGlossaryCommand ??= ModuleMenuCommand(OpenVisionLab.MachineStudio.Extensibility.StudioMenuPlacements.Help);

    /// <summary>용어집 탭으로 바로 여는 명령([?] 키). 모듈이 없으면 null.</summary>
    public ICommand? OpenGlossaryTabCommand => _openGlossaryTabCommand ??= ModuleMenuCommand(OpenVisionLab.MachineStudio.Extensibility.StudioMenuPlacements.HelpGlossary);

    public bool HasHelp => OpenHelpGlossaryCommand is not null;

    private ICommand? _openGlossaryTabCommand;

    private ICommand? ModuleMenuCommand(string placementId) => ModuleMenuCommand(
        OpenVisionLab.Machine.Extensibility.MachineModules.Current.GetAll<OpenVisionLab.MachineStudio.Extensibility.IStudioMenuContribution>(), placementId, StudioHost);

    /// <summary>그 자리의 모듈 명령. 기여가 없으면 null(셸은 단추 · 메뉴 · 단축키를 만들지 않는다). 같은 자리에 여럿이면 먼저 올라온 모듈의 것을 쓴다.</summary>
    internal static ICommand? ModuleMenuCommand(IEnumerable<OpenVisionLab.MachineStudio.Extensibility.IStudioMenuContribution> contributions,
        string placementId, OpenVisionLab.MachineStudio.Extensibility.IStudioHost host) =>
        contributions.FirstOrDefault(item => string.Equals(item.PlacementId, placementId, StringComparison.Ordinal))?.CreateCommand(host);

    /// <summary>W5: 매개변수 "Light" · "Dark" · "System". 고른 값은 메모리에만 둔다(저장 설정 없음).</summary>
    public ICommand SetThemeModeCommand => _setThemeModeCommand ??= new RelayCommand(p =>
    {
        if (p is string name && Enum.TryParse<OpenVisionLab.MachineStudio.Theme.OvlThemeMode>(name, out var mode))
        {
            OpenVisionLab.MachineStudio.Theme.OvlTheme.Apply(mode);
            OnPropertyChanged(nameof(ThemeModeName));
            var modeKorean = mode switch { OpenVisionLab.MachineStudio.Theme.OvlThemeMode.Light => "라이트", OpenVisionLab.MachineStudio.Theme.OvlThemeMode.Dark => "다크", _ => "시스템" };
            ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.ThemeToast", "테마: {0}", "Theme: {0}"), OpenVisionLanguageService.Tr(modeKorean)));
        }
    });

    /// <summary>W5: 지금 고른 테마 모드("Light" · "Dark" · "System"). 메뉴의 ✓ 표시용.</summary>
    public string ThemeModeName => OpenVisionLab.MachineStudio.Theme.OvlTheme.Mode.ToString();

    private void RenameRecipe()
    {
        if (RenameRecipePrompt?.Invoke(ProjectDisplayName) is not { } input
            || !ProjectLifecycleCoordinator.TryNormalizeNewProjectName(input, out var name)
            || name == CurrentProject.Name) return;
        if (IsEditLockedByRun) { ShowEditLockedHint(); return; }
        // 저장된 파일이 있으면 제목 줄 이름은 파일 이름이라 다음 저장 때 반영된다.
        CurrentProject.Name = name;
        MarkProjectChanged(requiresRuntimeRebuild: false);
        OnPropertyChanged(nameof(RecipeTitleText));
        OnPropertyChanged(nameof(RecipeIdentityText));
        OnPropertyChanged(nameof(SceneTitleText));
    }

    private void OpenProjectState()
    {
        int draftCount = (HasPendingPropertyInput ? 1 : 0) + (SequenceEditor.HasPendingStepDraft ? 1 : 0);
        var draft = draftCount == 0
            ? OpenVisionLanguageService.T("Shell.State.NoDraft")
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.State.DraftCount"), draftCount);
        var rev = _projectLifecycle.DisplayRevision;
        var runCount = RunHistory.SessionRunCount;
        var working = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.State.Working"), rev, runCount)
            + " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.State.WorkingImageSets"), CurrentProject.ImageSets?.Count ?? 0)
            + (HasUnsavedChanges ? " " + OpenVisionLanguageService.T("Shell.State.Unsaved") : string.Empty);
        var path = CurrentProjectPath;
        var saved = ProjectDocumentFileStore.GetLastSavedTime(path) is { } savedAt
            ? $"{Path.GetFileName(path)} · {savedAt:yyyy-MM-dd HH:mm}"
            : OpenVisionLanguageService.T("Shell.State.NoSaved");
        var runNo = RunHistory.SessionRunNumberText;
        var run = string.IsNullOrEmpty(runNo)
            ? OpenVisionLanguageService.T("Shell.State.NoRun")
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.State.Run"), runNo, rev);
        var rows = new ProjectStateRows(draft, working, saved, run);
        switch (ProjectStatePrompt?.Invoke(rows))
        {
            case ProjectStateChoice.Resave: SaveProjectCommand.Execute(null); break;
            // 복구 파일 전용 저장 기능이 없어 "다른 이름으로 저장"(.ovmachine)으로 같은 목적(현재 작업 보관)을 낸다.
            case ProjectStateChoice.SaveRecovery: SaveProjectAsCommand.Execute(null); break;
        }
    }

    /// <summary>T5: Rev 툴팁. 저장한 적 없으면 "지금까지 N번 고쳤습니다"를 붙인다(N = Revision − 1).</summary>
    public string ProjectRevisionTooltipText => string.IsNullOrWhiteSpace(CurrentProjectPath)
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RevTipUnsaved", "레시피를 고칠 때마다 1씩 올라가는 번호, 저장 횟수 아님. 아직 저장한 적 없고 지금까지 {0}번 고쳤습니다.", "A number that goes up by 1 on every recipe edit, not a save count. Never saved yet; edited {0} times so far."), Math.Max(0, _projectLifecycle.DisplayRevision - 1))
        : OpenVisionLanguageService.T("Shell.RevTipSaved", "레시피를 고칠 때마다 1씩 올라가는 번호, 저장 횟수 아님(장치 넣기 · 자동 생성 포함)", "A number that goes up by 1 on every recipe edit, not a save count (including device adds and auto-generation)");

    /// <summary>T12: [결과 보기] 툴팁. 이번 실행 번호가 있으면 "#N"을 넣는다.</summary>
    public string ResultsButtonTooltipText => string.IsNullOrEmpty(RunHistory.SessionRunNumberText)
        ? OpenVisionLanguageService.T("Shell.ResultsTipNoRun", "마지막 실행의 결과(제품별 판정 · 알람)", "Results of the last run (per-product verdicts · alarms)")
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.ResultsTipRun", "마지막 실행 {0}의 결과(제품별 판정 · 알람)", "Results of last run {0} (per-product verdicts · alarms)"), RunHistory.SessionRunNumberText);

    // P1: 실행 방식 항목을 이름(12/500)과 보조 글(11/400 muted)로 나눈다. 나누는 자리는 " · " — 1사이클 · 설정대로는 첫째, 연속은 마지막(이름이 "연속 실행 · 별도 확인").
    private static (string Name, string Sub) SplitRunOption(string text, bool lastSeparator)
    {
        const string separator = " · ";
        var index = lastSeparator ? text.LastIndexOf(separator, StringComparison.Ordinal) : text.IndexOf(separator, StringComparison.Ordinal);
        return index < 0 ? (text, string.Empty) : (text[..index], "· " + text[(index + separator.Length)..]);
    }
    public string RunOneCycleOptionNameText => SplitRunOption(RunOneCycleOptionText, false).Name;
    public string RunOneCycleOptionSubText => SplitRunOption(RunOneCycleOptionText, false).Sub;
    public string RunAsConfiguredOptionNameText => SplitRunOption(RunAsConfiguredOptionText, false).Name;
    // 시안의 보조 글에는 "(결함을 넣어 투입하는 테스트 제품)" 풀이가 없다(별도 줄 P2).
    public string RunAsConfiguredOptionSubText => SplitRunOption(RunAsConfiguredOptionText, false).Sub.Replace(" " + OpenVisionLanguageService.T("Shell.Run.Dialog.NgSampleGloss"), string.Empty);
    public string RunContinuousOptionNameText => SplitRunOption(RunContinuousOptionText, true).Name;
    public string RunContinuousOptionSubText => SplitRunOption(RunContinuousOptionText, true).Sub;

    /// <summary>FT1 · P3: 촬영 조건 한 줄. 지금 앱은 "기준"(편차 없음)만 지원한다. 비면 상태 줄에서 숨는다.</summary>
    public string EquipmentCaptureConditionStatusText => OpenVisionLanguageService.T("Shell.Status.CaptureCondition", "촬영 조건: 기준 (편차 없음 · 기본값 그대로)", "Capture conditions: Baseline (no variation · defaults)");
    /// <summary>상태 줄에서 두 조각(span)으로 나누어 보이는 앞부분. 앞부분 + 뒷부분 = EquipmentCaptureConditionStatusText.</summary>
    public string EquipmentCaptureConditionLabelText { get { string t = EquipmentCaptureConditionStatusText; int i = t.IndexOf(" (", StringComparison.Ordinal); return i < 0 ? t : t[..i]; } }
    /// <summary>앞 공백을 포함한 괄호 설명(없으면 빈 문자열).</summary>
    public string EquipmentCaptureConditionDetailText { get { string t = EquipmentCaptureConditionStatusText; int i = t.IndexOf(" (", StringComparison.Ordinal); return i < 0 ? string.Empty : t[i..]; } }

    /// <summary>P3: "실행 설정…" 단추 보조 글. 예) "투입 5개 · NG 샘플: 3개마다 NG 샘플 1개 · 촬영 조건: 기준".</summary>
    public string RunSettingsSummaryText
    {
        get
        {
            var flow = CurrentProject.MaterialFlow;
            var parts = new List<string>();
            if (flow.Enabled && flow.TotalFeedCount is { } count)
                parts.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RunSettings.SummaryFeed", "투입 {0}개", "Feed {0}"), count));
            var ng = (HasMaterialHandling ? flow.NgSampleRule : null) switch
            {
                NgSampleRule.Every3 => OpenVisionLanguageService.T("Shell.Run.Dialog.NgEvery3"),
                NgSampleRule.Random20 => OpenVisionLanguageService.T("Shell.Run.Dialog.NgRandom20"),
                _ => null
            };
            if (flow.Enabled && ng is not null)
                parts.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RunSettings.SummaryNg", "NG 샘플: {0}", "NG sample: {0}"), ng));
            parts.Add(OpenVisionLanguageService.T("Shell.RunSettings.SummaryCondition", "촬영 조건: 기준", "Capture conditions: Baseline"));
            return string.Join(" · ", parts);
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        internal set => SetProperty(ref _statusMessage, value);
    }

    // spec5:1940 편집 잠금: 실행 중 · 일시정지 중(자동 실행 활성) · 일괄 실행 중.
    internal bool IsEditLockedByRun => IsRunning || RuntimeProjection.AutomaticRun.IsActive || IsScenarioBatchRunning;

    // 장치 속성 입력칸에 적용·되돌리기를 하지 않은 입력이 있는지(배치 · 구동 · 설정 초안).
    internal bool HasPendingPropertyInput => Layout?.SelectedComponentEditor?.HasPendingInspectorDraft == true;

    // 3D 장면의 로봇 팔 경로 겹침 경고 옆 [카메라 옮기기] 단추를 낼 수 있는 때(R5ZF1). 설계 변경을 막는 조건과 같다: 장면 편집 가능 + 실행 잠금 아님. 3D 보기는 시뮬레이션 개요 화면에만 있어서 그 화면 여부는 조건이 아니다.
    public bool CanOfferCameraArmFix => IsSceneEditable && !IsEditLockedByRun;

    private string _toastText = string.Empty;
    private string? _toastResourceKey;
    private System.Windows.Threading.DispatcherTimer? _toastTimer;
    // 시퀀스 편집 드래그 안내 토스트를 띄울 때의 문구. 그 화면을 떠날 때 이 토스트만 골라 닫는 데 쓴다.
    private string _sequenceDragHintText = string.Empty;

    public string ToastText
    {
        get => _toastText;
        private set => SetProperty(ref _toastText, value);
    }

    private string _toastActionText = string.Empty;
    private ICommand? _toastActionCommand;

    /// <summary>토스트 단추 문구(비면 단추 없음).</summary>
    public string ToastActionText
    {
        get => _toastActionText;
        private set => SetProperty(ref _toastActionText, value);
    }

    private string _toastSecondaryActionText = string.Empty;
    private ICommand? _toastSecondaryActionCommand;

    /// <summary>토스트의 둘째 단추 문구(비면 둘째 단추 없음). 판정 분기 만들기 실패 알림처럼 고칠 길이 둘일 때만 쓴다.</summary>
    public string ToastSecondaryActionText
    {
        get => _toastSecondaryActionText;
        private set => SetProperty(ref _toastSecondaryActionText, value);
    }

    public ICommand? ToastSecondaryActionCommand
    {
        get => _toastSecondaryActionCommand;
        private set => SetProperty(ref _toastSecondaryActionCommand, value);
    }

    private string? _toastSecondaryActionToolTip;
    public string? ToastSecondaryActionToolTip
    {
        get => _toastSecondaryActionToolTip;
        private set => SetProperty(ref _toastSecondaryActionToolTip, value);
    }

    private string? _toastActionToolTip;

    /// <summary>spec5:780 [바꾸기] 단추 툴팁(그 밖의 토스트는 null).</summary>
    public string? ToastActionToolTip
    {
        get => _toastActionToolTip;
        private set => SetProperty(ref _toastActionToolTip, value);
    }

    /// <summary>토스트 단추를 누르면 동작을 한 번 실행하고 토스트를 지운다.</summary>
    public ICommand? ToastActionCommand
    {
        get => _toastActionCommand;
        private set => SetProperty(ref _toastActionCommand, value);
    }

    private string _toastDetail = string.Empty;
    private bool _toastDetailOpen;
    private ICommand? _toastDetailToggleCommand;

    /// <summary>R5ZP2: 토스트 본문 아래 [자세히 ▾]를 열어야 보이는 나머지 글(비면 [자세히] 단추 없음).</summary>
    public string ToastDetail
    {
        get => _toastDetail;
        private set { if (SetProperty(ref _toastDetail, value)) OnPropertyChanged(nameof(ToastHasDetail)); }
    }

    public bool ToastHasDetail => _toastDetail.Length > 0;

    public bool ToastDetailOpen
    {
        get => _toastDetailOpen;
        private set { if (SetProperty(ref _toastDetailOpen, value)) OnPropertyChanged(nameof(ToastDetailToggleText)); }
    }

    /// <summary>RunCheckListViewModel(R5ZP4)와 같은 문구: 닫혀 있으면 "자세히 ▾", 열려 있으면 "접기 ▴".</summary>
    public string ToastDetailToggleText => OpenVisionLanguageService.T(_toastDetailOpen ? "R5ZP4.Collapse" : "R5ZP4.Details");

    public ICommand ToastDetailToggleCommand => _toastDetailToggleCommand ??= new RelayCommand(_ => ToggleToastDetail());

    /// <summary>[자세히]를 열면 자동 숨김 타이머를 멈추고(읽는 동안 사라지지 않게), 닫으면 처음부터 다시 잰다.</summary>
    internal void ToggleToastDetail()
    {
        if (!ToastHasDetail) return;
        ToastDetailOpen = !ToastDetailOpen;
        if (ToastDetailOpen) PauseToast(); else ResumeToast();
    }

    private void ClearToast()
    {
        _toastTimer?.Stop();
        _toastResourceKey = null;
        ToastText = string.Empty;
        ToastActionText = string.Empty;
        ToastActionCommand = null;
        ToastSecondaryActionText = string.Empty;
        ToastSecondaryActionCommand = null;
        ToastSecondaryActionToolTip = null;
        ToastActionToolTip = null;
        ToastDetailOpen = false;
        ToastDetail = string.Empty;
    }

    /// <summary>화면 아래 토스트를 4.5초 보인다. 같은 문구를 다시 요청하면 타이머만 다시 시작한다.</summary>
    internal void ShowToast(string text) => ShowToast(text, null, null);

    internal void ShowLocalizedToast(string resourceKey) =>
        ShowToast(OpenVisionLanguageService.T(resourceKey), null, null, null, null, null, resourceKey);

    /// <summary>단추가 하나 있는 토스트. actionText가 비면 단추 없는 토스트다.</summary>
    internal void ShowToast(string text, string? actionText, Action? action) => ShowToast(text, actionText, action, null);

    /// <summary>R5ZP2: 쓰이지 않은 장치 알림. 본문 한 줄 + [장치별 스텝 표로] 단추 하나만 보이고 나머지 글(detail)은 [자세히 ▾]에 접는다. 단추 동작은 준비 점검 "GoToStepTable"과 같다.</summary>
    internal void ShowStepTableNotice(string headline, string detail) => ShowStepTableNotice(headline, detail, null);

    internal void ShowStepTableNotice(string headline, string detail, DeviceStepMatrixTarget? target)
    {
        ShowToast(headline, OpenVisionLanguageService.T("RunCheck.Fix.GoToStepTable"), StepTableNoticeAction(target), detail);
        if (target is not null) ToastActionToolTip = OpenVisionLanguageService.T("R5A2.StepTableTip");
    }

    private void ShowRepairAndStepTableNotice(string headline, string label, Action repair, DeviceStepMatrixTarget? target)
    {
        ShowToast(headline, label, repair, null, OpenVisionLanguageService.T("RunCheck.Fix.GoToStepTable"), StepTableNoticeAction(target));
        if (target is not null) ToastSecondaryActionToolTip = OpenVisionLanguageService.T("R5A2.StepTableTip");
    }

    /// <summary>카메라 자동 장착 알림: 본문 + [고정으로] + [바꾸기]. [바꾸기]에는 전과 같은 장착 축 고르기 도움말을 단다.</summary>
    internal void ShowCameraMountNotice(string text, string fixedLabel, Action makeFixed, string changeLabel, Action changeMount)
    {
        ShowToast(text, fixedLabel, makeFixed, null, changeLabel, changeMount);
        ToastSecondaryActionToolTip = OpenVisionLanguageService.T("S1M.MountChangeTip");
    }

    private Action StepTableNoticeAction(DeviceStepMatrixTarget? target)
    {
        var document = CurrentProject;
        return () =>
        {
            if (target is null) { OpenStepTableTab(); return; }
            if (IsEditLockedByRun) { ShowEditLockedHint(); return; }
            if (!ReferenceEquals(CurrentProject, document)
                || !CurrentProject.Layouts.SelectMany(layout => layout.Components)
                    .Any(part => part.Id == target.DeviceId && part.UnitId == target.UnitId))
            {
                ShowToast(OpenVisionLanguageService.T("R5A2.NotFound"));
                return;
            }
            OpenStepTableTab();
            DeviceStepMatrix.RevealDevice(target);
        };
    }

    private void OpenStepTableTab()
    {
        Navigation.SelectedEquipmentEvidenceTabIndex = ShellNavigationViewModel.DeviceStepsEquipmentEvidenceTabIndex;
        Navigation.IsEvidenceExpanded = true;
    }

    /// <summary>토스트 본문 · 단추에 더해 detail이 비어 있지 않으면 [자세히 ▾] 단추로 여는 접힌 글을 단다.</summary>
    internal void ShowToast(string text, string? actionText, Action? action, string? detail) => ShowToast(text, actionText, action, detail, null, null);

    /// <summary>단추 둘짜리 토스트. 둘째 단추는 첫째 단추가 있을 때만 붙고, 누르면 첫째와 같이 토스트를 지운 뒤 동작을 실행한다.</summary>
    internal void ShowToast(string text, string? actionText, Action? action, string? detail, string? secondaryActionText, Action? secondaryAction) =>
        ShowToast(text, actionText, action, detail, secondaryActionText, secondaryAction, null);

    private void ShowToast(string text, string? actionText, Action? action, string? detail, string? secondaryActionText,
        Action? secondaryAction, string? resourceKey)
    {
        if (_disposed || string.IsNullOrEmpty(text)) return;
        _toastResourceKey = resourceKey;
        var hasAction = !string.IsNullOrEmpty(actionText) && action is not null;
        var hasSecondary = hasAction && !string.IsNullOrEmpty(secondaryActionText) && secondaryAction is not null;
        ToastDetailOpen = false;
        ToastDetail = detail ?? string.Empty;
        ToastText = text;
        ToastActionText = hasAction ? actionText! : string.Empty;
        ToastActionCommand = hasAction ? new RelayCommand(_ => { ClearToast(); action!(); }) : null;
        ToastSecondaryActionText = hasSecondary ? secondaryActionText! : string.Empty;
        ToastSecondaryActionCommand = hasSecondary ? new RelayCommand(_ => { ClearToast(); secondaryAction!(); }) : null;
        ToastSecondaryActionToolTip = null;
        var isMountChange = hasAction && actionText == OpenVisionLanguageService.T("S1M.MountChange");
        ToastActionToolTip = isMountChange ? OpenVisionLanguageService.T("S1M.MountChangeTip") : null;
        _toastTimer ??= new System.Windows.Threading.DispatcherTimer();
        _toastTimer.Tick -= OnToastTick;
        _toastTimer.Tick += OnToastTick;
        // 시안 toast/toastUndo: 일반 4.5초, 되돌리기 단추 5초, 그 밖의 단추 10초.
        _toastTimer.Interval = !hasAction ? ToastDuration
            : IsUndoLabel(actionText!) ? ToastUndoDuration
            : isMountChange ? ToastMountChangeDuration
            : actionText == OpenVisionLanguageService.T("Layout.DeleteToastUndo") ? ToastDeleteUndoDuration : ToastActionDuration;
        if (hasAction && !isMountChange) ToastActionToolTip = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.ToastActionTip", "{0} · {1}초 안에 누르세요 · Tab으로 이동할 수 있습니다", "{0} · press within {1} s · Tab to move here"), actionText, (int)_toastTimer.Interval.TotalSeconds);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnToastTick(object? sender, EventArgs e) => ClearToast();

    private static bool IsUndoLabel(string label) =>
        label == "되돌리기" || label == OpenVisionLanguageService.T("R24.Revert");

    internal TimeSpan ToastInterval => _toastTimer?.Interval ?? TimeSpan.Zero;

    /// <summary>마우스를 올리거나 포커스가 들어간 동안 자동 숨김 타이머를 멈춘다.</summary>
    internal void PauseToast() => _toastTimer?.Stop();

    /// <summary>마우스가 나가거나 포커스가 빠지면 타이머를 처음부터 다시 잰다. 토스트가 없으면 아무것도 하지 않는다.</summary>
    internal void ResumeToast()
    {
        if (_toastTimer is null || ToastText.Length == 0 || ToastDetailOpen) return; // 자세히를 연 동안은 사라지지 않는다(R5ZP2)
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>단추 없는 토스트 시간(시험이 덮어쓴다).</summary>
    internal static TimeSpan ToastDuration { get; set; } = TimeSpan.FromMilliseconds(4500);

    internal static TimeSpan ToastUndoDuration { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>spec5:795 장치 삭제 토스트 [실행 취소] 단추의 표시 시간.</summary>
    internal static TimeSpan ToastDeleteUndoDuration { get; set; } = TimeSpan.FromSeconds(6);

    internal static TimeSpan ToastActionDuration { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>spec5:780 카메라 자동 장착 알림 [바꾸기] 단추의 표시 시간.</summary>
    internal static TimeSpan ToastMountChangeDuration { get; set; } = TimeSpan.FromSeconds(5);

    public string ConditionBatchStatusText => _runTools?.ConditionBatchStatusText ?? string.Empty;
    public bool IsConditionBatchRunning => _runTools?.IsConditionBatchRunning == true;

    internal void OnConditionBatchChanged()
    {
        OnPropertyChanged(nameof(ConditionBatchStatusText));
        OnPropertyChanged(nameof(IsConditionBatchRunning));
        RaiseCanExecuteChanged(_abortSequenceCommand);
    }

    public bool IsRunning
    {
        get => _isRunning;
        internal set
        {
            if (!SetProperty(ref _isRunning, value))
            {
                return;
            }

            // 시안 R292: 새 실행이 시작되면 "고친 뒤" 표시는 끝난다.
            if (value)
            {
                _recipeEditedAfterRun = false;
                _finishedRunKeptForEditing = false;
                _terminalSensorFaultEdit = null;
            }
            OnPropertyChanged(nameof(CanEditSelectedResponseLimit));
            // 실행 중에는 설비 이상 조작을 잠그고, 실행이 시작되면 미리 켜 둔 이상을 엔진에 보낸다.
            UpdateRunToolAvailability();
            if (value) _ = FaultManager.ApplyPendingAsync();
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(SimulationSpeedText));
            OnPropertyChanged(nameof(IsRunAllImageSetsVisible));
        OnPropertyChanged(nameof(SimulationEngineStateText));
        OnPropertyChanged(nameof(CurrentRunStatusText));
        RaiseActiveSimulationRunChanged();
        InspectionLink?.Refresh(Extensibility.StudioInspectionRefresh.Status);
        RunHistory?.SetRunActive(value);
        OnPropertyChanged(nameof(RunStateCaptionText));
            OnPropertyChanged(nameof(HasRecipeExecutionStatus));
            OnPropertyChanged(nameof(RecipeExecutionStatusText));
            OnPropertyChanged(nameof(RunStatusText));
            NotifyManualCommissioningChanged(invalidateCommands: false);
            NotifyAxisCommissioningChanged(invalidateCommands: false);
            NotifyCameraCommissioningChanged(invalidateCommands: false);
            _sessionParticipants.Refresh(invalidateCommands: false);
            InvalidateCommands();
        }
    }

    public bool IsDesignMode
    {
        get => _isDesignMode;
        set
        {
            if (_disposed)
            {
                return;
            }

            if (_isManualControlEntryReady && _manualEquipment.IsStartingManualControl)
            {
                OnPropertyChanged(nameof(IsDesignMode));
                OnPropertyChanged(nameof(IsRunMode));
                return;
            }

            if (_isModeTransitioning)
            {
                _pendingDesignMode = value;
                OnPropertyChanged(nameof(ModeText));
                OnPropertyChanged(nameof(ModeTransitionStatusText));
                StatusMessage = GetModeTransitionStatusText();
                InvalidateCommands();
                return;
            }

            if (value == _isDesignMode)
            {
                return;
            }

            if (value && IsRunMode)
            {
                _ = BeginDesignModeTransitionAsync();
                return;
            }

            ApplyDesignMode(value);
        }
    }

    public bool IsModeTransitioning => _isModeTransitioning;

    public bool IsRunMode
    {
        get => !_isDesignMode;
        set => IsDesignMode = !value;
    }

    public bool HasUnsavedChanges
        => _projectLifecycle.HasUnsavedChanges;

    public ShellNavigationViewModel Navigation => _shellNavigation;
    private ICommand? _openWorkbenchCommand;
    private bool _workbenchOpen;
    public ICommand OpenWorkbenchCommand => _openWorkbenchCommand ??= new RelayCommand(OpenWorkbench, CanOpenWorkbench);

    internal bool CanOpenWorkbench(object? section)
    {
        if (_workbenchOpen || section is not string id || !CanNavigateSequenceUnits || IsStartupChoiceVisible || IsValidationBusy
            || IsBatchRunning || Navigation.IsModalOverlayOpen || _simulationSession.RunControl.IsBusy) return false;
        if (id == "Commission") return true;
        if (id == "Positions" && IsRunMode && RuntimeProjection.ControlOwner == SimulationControlOwner.Manual)
            return Navigation.HasSequenceEditing && !HasPendingPropertyInput && !SequenceEditor.HasPendingStepDraft
                && !RuntimeProjection.AutomaticRun.IsActive && RuntimeProjection.CurrentSequence?.Status != SequenceExecutionStatus.Running;
        if (!CanChangeWorkspaceMemory || !_layoutAuthoring.CanApplyDefinitionChange) return false;
        return id switch
        {
            "Positions" or "Blocks" => Navigation.HasSequenceEditing,
            "Study" or "Guide" or "Library" or "Validation" => true,
            _ => false
        };
    }

    private void OpenWorkbench(object? section)
    {
        if (!CanOpenWorkbench(section) || section is not string id) return;
        _workbenchOpen = true;
        Action? followUp = null;
        try { followUp = _mainWpfInteractionHost.ShowWorkbench(this, id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _runtimeObservabilityJournal.Log("Project", e.Message);
            ShowToast(OpenVisionLanguageService.T("Workbench.Failed"));
        }
        finally { _workbenchOpen = false; }
        followUp?.Invoke();
    }

    public WorkspaceMemoryViewModel WorkspaceMemory { get; }
    internal bool CanChangeWorkspaceMemory => CanNavigateSequenceUnits && IsSceneEditable && !IsRunMode && !IsValidationBusy
        && !IsEditLockedByRun && !HasActiveSimulationRun && !IsBatchRunning && !IsDryRunPlaybackActive
        && !_equipmentInspectorManualBusy && !_manualEquipment.IsStartingManualControl && !_simulationSession.RunControl.IsBusy
        && !IsEquipmentSinglePartCheckOpen && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen && !Navigation.IsModalOverlayOpen
        && !Navigation.IsSceneFullscreen && !Navigation.IsDockMaximized && !Layout.IsLineAlignmentActive && !Layout.IsHintDragging
        && !Layout.IsHintPicking && !HasPendingPropertyInput && !SequenceEditor.HasPendingStepDraft
        && !SequenceEditor.IsSelectingRouteDestination && Layout.SelectedComponentEditor?.Teaching?.IsBatchReview != true;

    public bool IsCompactLayout
    {
        get => Navigation.IsCompactLayout;
        set => Navigation.IsCompactLayout = value;
    }

    public ProjectTreeViewModel ProjectTree { get; }
    public ProjectDiagnosticsViewModel ProjectDiagnostics => _projectDiagnostics;
    public PropertiesViewModel Properties { get; }
    public AxisDriveTuningEditorViewModel? AxisDriveTuningEditor => _selectionSynchronization.AxisDriveTuningEditor;
    public AnalogIoAuthoringViewModel? AnalogIoAuthoring => _selectionSynchronization.AnalogIoAuthoring;

    public int SelectedDocumentTabIndex
    {
        get => Navigation.SelectedDocumentTabIndex;
        set => Navigation.SelectedDocumentTabIndex = value;
    }

    public int SelectedLeftToolTabIndex
    {
        get => Navigation.SelectedLeftToolTabIndex;
        set => Navigation.SelectedLeftToolTabIndex = value;
    }

    public bool IsStartupChoiceVisible => Navigation.IsStartupChoiceVisible;

    public bool IsNewProjectNameDialogOpen
    {
        get => _isNewProjectNameDialogOpen;
        private set
        {
            if (!SetProperty(ref _isNewProjectNameDialogOpen, value)) return;
            RaiseCanExecuteChanged(_newProjectCommand);
            RaiseCanExecuteChanged(_confirmNewProjectNameCommand);
            RaiseCanExecuteChanged(_cancelNewProjectNameCommand);
        }
    }

    public bool IsNewProjectNameEntryEnabled => !_isNewProjectNameConfirming;

    private bool IsNewProjectNameConfirming
    {
        get => _isNewProjectNameConfirming;
        set
        {
            if (!SetProperty(ref _isNewProjectNameConfirming, value)) return;
            OnPropertyChanged(nameof(IsNewProjectNameEntryEnabled));
            RaiseCanExecuteChanged(_confirmNewProjectNameCommand);
            RaiseCanExecuteChanged(_cancelNewProjectNameCommand);
        }
    }

    public string NewProjectNameDraft
    {
        get => _newProjectNameDraft;
        set
        {
            if (!SetProperty(ref _newProjectNameDraft, value ?? string.Empty)) return;
            if (_newProjectNameValidationAttempted)
            {
                OnPropertyChanged(nameof(NewProjectNameValidationText));
                OnPropertyChanged(nameof(HasNewProjectNameValidationError));
            }
        }
    }

    public bool HasNewProjectNameValidationError => _newProjectNameValidationAttempted
        && !ProjectLifecycleCoordinator.TryNormalizeNewProjectName(NewProjectNameDraft, out _);

    public string NewProjectNameValidationText => !HasNewProjectNameValidationError
        ? string.Empty
        : string.IsNullOrWhiteSpace(NewProjectNameDraft)
            ? OpenVisionLanguageService.T("Project.NewRecipeNameRequired")
            : OpenVisionLanguageService.T("Project.NewRecipeNameTooLong");

    public bool IsStationUnitEditorOpen
    {
        get => _isStationUnitEditorOpen;
        private set
        {
            if (!SetProperty(ref _isStationUnitEditorOpen, value)) return;
            OnPropertyChanged(nameof(StationUnitValidationText));
            OnPropertyChanged(nameof(StationUnitRemovalHintText));
            OnPropertyChanged(nameof(HasSelectedStationChildren));
            RaiseCanExecuteChanged(_addStationUnitCommand);
            RaiseCanExecuteChanged(_cancelStationUnitEditorCommand);
            RaiseCanExecuteChanged(_removeEquipmentUnitCommand);
            RaiseCanExecuteChanged(_removeSelectedStationCommand);
            RaiseCanExecuteChanged(_openStationUnitEditorCommand);
            RaiseCanExecuteChanged(_openBulkMoveEditorCommand);
            RaiseCanExecuteChanged(_openEquipmentCameraSettingsCommand);
        RaiseCanExecuteChanged(_openEquipmentPropertiesCommand);
            RaiseCanExecuteChanged(_openEquipmentDriveTabCommand);
            RaiseCanExecuteChanged(_openEquipmentSinglePartCheckCommand);
            RaiseCanExecuteChanged(_openEquipmentSequenceReferencesCommand);
            RaiseCanExecuteChanged(_addEquipmentLayoutComponentCommand);
            RaiseCanExecuteChanged(_addEquipmentLayoutComponentFromMenuCommand);
            RaiseCanExecuteChanged(_addTrayJigCommand);
            RaiseCanExecuteChanged(_openEquipmentCustomTypeFromPaletteCommand);
            RaiseCanExecuteChanged(_removeEquipmentUnitCommand);
        }
    }

    public bool IsEquipmentComponentLibraryDialogOpen
    {
        get => _isEquipmentComponentLibraryDialogOpen;
        private set
        {
            if (!SetProperty(ref _isEquipmentComponentLibraryDialogOpen, value)) return;
            if (!value)
            {
                _equipmentCustomTypeEditor?.Close();
                EquipmentComponentLibraryDialogStatusText = string.Empty;
                EquipmentComponentLibraryUnitId = null;
            }
            OnPropertyChanged(nameof(EquipmentComponentLibraryUnitValidationText));
            RaiseCanExecuteChanged(_openEquipmentComponentLibraryDialogCommand);
            RaiseCanExecuteChanged(_openEquipmentCustomTypeFromPaletteCommand);
            RaiseCanExecuteChanged(_closeEquipmentComponentLibraryDialogCommand);
            RaiseCanExecuteChanged(_selectEquipmentComponentLibraryCardCommand);
            RaiseCanExecuteChanged(_openStationUnitEditorFromLibraryCommand);
            RaiseAddEquipmentComponentFromLibraryCanExecute();
        }
    }

    public string EquipmentComponentLibraryDialogStatusText
    {
        get => _equipmentComponentLibraryDialogStatusText;
        private set => SetProperty(ref _equipmentComponentLibraryDialogStatusText, value ?? string.Empty);
    }

    public IReadOnlyList<KeyValuePair<string, string>> EquipmentComponentLibraryUnits
    {
        get
        {
            var duplicateNames = ProjectStations.SelectMany(station => station.Units)
                .GroupBy(unit => unit.Name, StringComparer.CurrentCultureIgnoreCase).Where(group => group.Count() > 1)
                .Select(group => group.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            return ProjectStations.SelectMany(station => station.Units.Select(unit => new KeyValuePair<string, string>(unit.Id,
                duplicateNames.Contains(unit.Name) ? $"{station.Name} / {unit.Name} [{unit.Id}]" : unit.Name))).ToArray();
        }
    }

    public string? EquipmentComponentLibraryUnitId
    {
        get => _equipmentComponentLibraryUnitId;
        set
        {
            if (!SetProperty(ref _equipmentComponentLibraryUnitId, value)) return;
            EquipmentComponentLibraryDialogStatusText = string.Empty;
            OnPropertyChanged(nameof(EquipmentComponentLibraryUnitValidationText));
            OnPropertyChanged(nameof(EquipmentComponentLibraryTargetUnitName));
            RebuildEquipmentComponentLibraryPositions();
            RaiseAddEquipmentComponentFromLibraryCanExecute();
        }
    }

    private IReadOnlyList<StepInsertPosition> _equipmentComponentLibraryPositions = [];
    private StepInsertPosition? _selectedEquipmentComponentLibraryPosition;

    /// <summary>대화상자 "시퀀스 편집 위치" 콤보 항목. 대상 유닛(EquipmentComponentLibraryUnitId)의 시퀀스 스텝으로 만든다(spec5:354-361).</summary>
    public IReadOnlyList<StepInsertPosition> EquipmentComponentLibraryPositions => _equipmentComponentLibraryPositions;

    public StepInsertPosition? SelectedEquipmentComponentLibraryPosition
    {
        get => _selectedEquipmentComponentLibraryPosition;
        set => SetProperty(ref _selectedEquipmentComponentLibraryPosition, value);
    }

    // 유닛 · 선택 장치가 바뀌거나 추가 뒤 시퀀스가 바뀌면 항목과 기본 선택(대화상자용 규칙)을 다시 계산한다. 유닛이 없으면 비운다.
    private void RebuildEquipmentComponentLibraryPositions()
    {
        var sequence = _equipmentComponentLibraryUnitId is null ? null
            : CurrentProject.Sequences.FirstOrDefault(item => item.UnitId == _equipmentComponentLibraryUnitId);
        var steps = sequence?.Steps;
        _equipmentComponentLibraryPositions = _equipmentComponentLibraryUnitId is null ? [] : StepInsertPositionList.BuildForDialog(
            steps ?? [], sequence?.Id, OpenVisionLab.Machine.Recipes.RecipeCopyService.ExampleSourceId(CurrentProject));
        OnPropertyChanged(nameof(EquipmentComponentLibraryPositions));
        SelectedEquipmentComponentLibraryPosition = _equipmentComponentLibraryUnitId is null ? null
            : StepInsertPositionList.DefaultPositionForDialog(_equipmentComponentLibraryPositions, steps ?? []);
    }

    public string EquipmentComponentLibraryUnitValidationText => IsEquipmentComponentLibraryDialogOpen
        && !EquipmentComponentLibraryUnits.Any(unit => unit.Key == EquipmentComponentLibraryUnitId)
            ? OpenVisionLanguageService.T("Equipment.LibraryTargetRequired") : string.Empty;

    public IReadOnlyList<ComponentLibraryItem> EquipmentComponentLibraryItems
    {
        get
        {
            var items = Layout.LibraryItems.Where(item => item.Kind != LayoutComponentKind.Camera).Concat(new[]
            {
                new ComponentLibraryItem(LayoutComponentKind.Camera, OpenVisionLanguageService.T("Equipment.LibraryCamera2D"),
                    OpenVisionLanguageService.T("Layout.Library.Category.Vision"), OpenVisionLanguageService.T("Equipment.LibraryCamera2DHint"), NumericalCameraInputKind.Image2D),
                new ComponentLibraryItem(LayoutComponentKind.Camera, OpenVisionLanguageService.T("Equipment.LibraryCamera3D"),
                    OpenVisionLanguageService.T("Layout.Library.Category.Vision"), OpenVisionLanguageService.T("Equipment.LibraryCamera3DHint"), NumericalCameraInputKind.HeightMap3D)
            });
            var presetItems = LayoutComponentPresetCatalog.All
                .Where(preset => !preset.IsDefault && (preset.Id != "cam-line" || AcquisitionRuntime.IsAvailable))
                .Select(preset => new ComponentLibraryItem(
                preset.Kind, OpenVisionLanguageService.T($"Layout.Library.Preset.{preset.Id}.Name"), (items.FirstOrDefault(item => item.Kind == preset.Kind)?.Category ?? OpenVisionLanguageService.T("Layout.Library.Category.Motion")),
                OpenVisionLanguageService.T($"Layout.Library.Preset.{preset.Id}.Description"), PresetId: preset.Id));
            var search = Layout.LibrarySearchText.Trim();
            var customItems = EquipmentCustomTypes.Select(type => new ComponentLibraryItem(
                type.Kind, type.Name, OpenVisionLanguageService.Tr(CustomEquipmentTypeEditorViewModel.CategoryName(type.Category)),
                type.Description, type.CameraInputKind, type.Id));
            return items.Concat(presetItems).Concat(customItems).Where(item => search.Length == 0 || (item.Name + " " + item.Description + " " + item.Category)
                .Contains(search, StringComparison.CurrentCultureIgnoreCase)).OrderBy(item => item.PresetId is not null).ThenBy(item => item.Kind switch
                {
                    LayoutComponentKind.Conveyor => 0,
                    LayoutComponentKind.FeedPosition => 0,
                    LayoutComponentKind.ExitPosition => 0,
                    LayoutComponentKind.DigitalSensor => 1,
                    LayoutComponentKind.LinearStage => 2,
                    LayoutComponentKind.PneumaticCylinder => 3,
                    LayoutComponentKind.Camera => 4,
                    LayoutComponentKind.DigitalIo => 5,
                    _ => 6
                }).ToArray();
        }
    }

    public bool EquipmentComponentLibraryHasNoMatches => EquipmentComponentLibraryItems.Count == 0;

    private CustomEquipmentTypeEditorViewModel? _equipmentCustomTypeEditor;
    public CustomEquipmentTypeEditorViewModel EquipmentCustomTypeEditor => _equipmentCustomTypeEditor ??= new(
        () => EquipmentCustomTypes, RegisterEquipmentCustomType, RemoveEquipmentCustomType,
        () => IsEquipmentComponentLibraryDialogOpen && IsSceneEditable && Navigation.IsEquipmentWorkspace);

    private IReadOnlyList<CustomEquipmentTypeDefinition> EquipmentCustomTypes =>
        CurrentProject.CustomEquipmentTypes?.Where(type => type.IsUsable).ToArray() ?? [];

    private void RegisterEquipmentCustomType(CustomEquipmentTypeDefinition type)
    {
        (CurrentProject.CustomEquipmentTypes ??= []).Add(type);
        OnEquipmentCustomTypesChanged(type.Id);
    }

    private void RemoveEquipmentCustomType(CustomEquipmentTypeDefinition type)
    {
        if (CurrentProject.CustomEquipmentTypes?.Remove(type) != true) return;
        if (CurrentProject.CustomEquipmentTypes.Count == 0) CurrentProject.CustomEquipmentTypes = null;
        OnEquipmentCustomTypesChanged(null);
    }

    private void OnEquipmentCustomTypesChanged(string? selectedTypeId)
    {
        MarkProjectChanged(requiresRuntimeRebuild: false);
        OnPropertyChanged(nameof(EquipmentComponentLibraryItems));
        RebuildEquipmentComponentLibraryCards(selectedTypeId);
        _equipmentPaletteCardGroups = null;
        _examplePaletteGroups = null;
        OnPropertyChanged(nameof(EquipmentPaletteCardGroups));
    }

    public IReadOnlyList<DeviceCardGroup> EquipmentComponentLibraryCardGroups => _equipmentComponentLibraryCardGroups;

    public DeviceCardItem? SelectedEquipmentComponentLibraryCard => _selectedEquipmentComponentLibraryCard;

    // 오른쪽 장치 라이브러리 팔레트 카드. 대화상자와 같은 카탈로그를 쓰되 선택 상태가 섞이지 않게 별도 카드를 한 번만 만든다.
    private MachineProjectDocument? _equipmentPaletteProject;
    private IReadOnlyList<DeviceCardGroup> EquipmentPaletteBaseGroups
    {
        get
        {
            if (!ReferenceEquals(_equipmentPaletteProject, CurrentProject))
            {
                _equipmentPaletteProject = CurrentProject;
                _equipmentPaletteCardGroups = null;
                _examplePaletteGroups = null;
            }
            return _equipmentPaletteCardGroups ??= BuildDeviceCardGroups(BuildDeviceCards());
        }
    }

    // 화면용 목록: 형태를 고른 레시피에 장치가 있으면 맨 앞에 "예제에 쓰인 장치 · 형태" 묶음(같은 카드 인스턴스)을 둔다.
    public IReadOnlyList<DeviceCardGroup> EquipmentPaletteCardGroups
    {
        get
        {
            var baseGroups = EquipmentPaletteBaseGroups;
            var form = _pickedLineFormKeys.TryGetValue(CurrentProject.Id, out var key) ? LineFormCatalog.All.FirstOrDefault(candidate => candidate.Key == key) : null;
            if (form is null || Layout.Items.Count == 0) return baseGroups;
            var title = string.Format(OpenVisionLanguageService.T("LineForm.ExampleDevices"), OpenVisionLanguageService.T(form.NameLocKey));
            var cacheKey = form.Key + "|" + title;
            if (_examplePaletteGroups is not null && _examplePaletteKey == cacheKey) return _examplePaletteGroups;
            var all = baseGroups.SelectMany(group => group.Cards).ToArray();
            var cards = form.FirstDeviceNames.Select(name => all.FirstOrDefault(card => card.Spec.Name == name)).OfType<DeviceCardItem>().ToArray();
            _examplePaletteKey = cacheKey;
            return _examplePaletteGroups = cards.Length == 0 ? baseGroups : new[] { new DeviceCardGroup(title, cards) }.Concat(baseGroups).ToArray();
        }
    }

    // 팔레트 종류 단추: 대화상자의 추가와 같은 경로(TryAddComponent)로 기본 이름 · 기본 위치에 바로 넣는다. 대상 유닛은 왼쪽 유닛 필터(시안 ⑤-6).
    public ICommand AddEquipmentPaletteCardCommand => _addEquipmentPaletteCardCommand ??= CreateRelayCommand(
        parameter =>
        {
            // spec5:763 끌어 놓은 직후 0.4 s의 클릭은 중복 추가라서 무시한다.
            if (OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.IsWithinClickGuard(_libraryDragEndedMs, Environment.TickCount64)) return;
            AddEquipmentPaletteCard(parameter as DeviceCardItem, reviewBelts: true);
        },
        parameter => CanAddEquipmentPaletteCard(parameter as DeviceCardItem));

    /// <summary>오른쪽 라이브러리의 [+ 내 장비 종류 추가…]: 장치 추가 창을 열고 그 안의 종류 편집기를 바로 연다. 종류는 프로젝트의 CustomEquipmentTypes에 저장된다.</summary>
    public ICommand OpenEquipmentCustomTypeFromPaletteCommand => _openEquipmentCustomTypeFromPaletteCommand ??= CreateRelayCommand(
        _ =>
        {
            if (!IsEquipmentComponentLibraryDialogOpen) OpenEquipmentComponentLibraryDialog();
            if (IsEquipmentComponentLibraryDialogOpen && EquipmentCustomTypeEditor.OpenCommand.CanExecute(null)) EquipmentCustomTypeEditor.OpenCommand.Execute(null);
        },
        _ => IsEquipmentComponentLibraryDialogOpen
            ? EquipmentCustomTypeEditor.OpenCommand.CanExecute(null)
            : OpenEquipmentComponentLibraryDialogCommand.CanExecute(null));

    /// <summary>왼쪽 [+ 추가] 팝업의 빠른 추가 줄. 오른쪽 팔레트와 같은 카드를 쓰므로 추가 경로와 대상 유닛 규칙이 팔레트 단추와 같다.</summary>
    public IReadOnlyList<EquipmentQuickAddEntry> CreateEquipmentQuickAddEntries()
    {
        var cards = EquipmentPaletteBaseGroups.SelectMany(group => group.Cards).ToArray();
        DeviceCardItem? Find(string name) => cards.FirstOrDefault(card => card.Spec.Name == name);
        return
        [
            new(OpenVisionLanguageService.T("QuickAdd.Sensor"), Find("광전 센서")),
            new(OpenVisionLanguageService.T("QuickAdd.Cylinder"), Find("공압 실린더")),
            new(OpenVisionLanguageService.T("QuickAdd.Axis"), Find("서보 축")),
            new(OpenVisionLanguageService.T("QuickAdd.Camera2D"), Find("2D 에어리어 카메라")),
            new(OpenVisionLanguageService.T("QuickAdd.Camera3D"), Find("3D 프로파일 센서"))
        ];
    }

    // 라이브러리 끌기가 끝난 시각(Environment.TickCount64). 끌기 전에는 가드가 걸리지 않게 아주 먼 과거로 둔다.
    private long _libraryDragEndedMs = long.MinValue / 2;
    private long _liveTimingAppliedMs = long.MinValue / 2;

    private ICommand? _libraryDragEndedCommand;
    public ICommand LibraryDragEndedCommand => _libraryDragEndedCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.DragOutcome outcome)
            OnLibraryDragEnded(outcome, Environment.TickCount64);
    });

    // spec5:763 장면 밖에 놓으면 추가하지 않고 안내만 한다. Esc 취소(spec5:764)는 안내 없이 끝낸다.
    internal void OnLibraryDragEnded(OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.DragOutcome outcome, long nowMs)
    {
        _libraryDragEndedMs = nowMs;
        if (outcome == OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.DragOutcome.Outside)
            StatusMessage = OpenVisionLanguageService.T("Equipment.LibraryDropOutside", "장면 밖에 놓아서 추가하지 않았습니다.", "Dropped outside the scene, so nothing was added.");
    }

    // 라인 형태 고르기 카드(시안 R190). 편집 뷰 1단계에서 장치가 0개일 때만 장면 가운데에 뜬다.
    // 첫 2D 연동 체험 레시피 · 배치 후보 보기는 이 코드에 해당 상태가 없어 조건에서 뺐다.
    public bool ShowLineFormPick => !_disposed && Navigation.IsEquipmentWorkspace && IsSceneEditable && !IsRunning
        && !Navigation.IsSceneFullscreen && !IsStationUnitEditorOpen && !IsEquipmentComponentLibraryDialogOpen
        && Layout.Items.Count == 0 && EquipmentComponentLibraryUnits.Count > 0 && !_emptySceneRecipeIds.Contains(CurrentProject.Id);

    // 로봇 형태는 예제 29 복사라 장치 이름 대신 실제로 만들어 센 장치 · 스텝 수를 보인다.
    public IReadOnlyList<LineFormButtonItem> LineFormButtons => LineFormCatalog.All.Select(form => new LineFormButtonItem(
        form.Key, OpenVisionLanguageService.T(form.NameLocKey), string.Join(" · ", form.BaseDeviceNames.Select(OpenVisionLanguageService.Tr))))
        .Append(new LineFormButtonItem(RobotPickPlaceCard.Key, OpenVisionLanguageService.T("LineForm.Robot"), string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("LineForm.RobotExample"), RobotPickPlaceCard.RobotExampleCounts.Devices, RobotPickPlaceCard.RobotExampleCounts.Steps)))
        .Where(item => item.Key != RobotPickPlaceCard.Key || RobotPickPlaceCard.IsAvailable)
        .OrderBy(form => form.Key == "axis" ? 1 : 0).ToArray();

    // 형태 버튼: 표의 바탕 장치를 순서대로 팔레트 클릭과 같은 경로(AddEquipmentPaletteCard)로 넣고, 되돌리기 한 건으로 묶는다.
    public ICommand PickLineFormCommand => _pickLineFormCommand ??= CreateRelayCommand(
        parameter => PickLineForm(parameter as string), parameter => ShowLineFormPick && parameter is string key &&
            (key == RobotPickPlaceCard.Key && RobotPickPlaceCard.IsAvailable ||
             key == LineFormCatalog.InspectionKey && CanBuildInspectionLine ||
             key == LineFormCatalog.SortKey && Layout.AutoConnectDefaultSteps && CanBuildInspectionLine ||
             LineFormCatalog.All.Any(form => form.Key == key)));

    private bool CanBuildInspectionLine => ShowLineFormPick && LineFormCatalog.Inspection.BaseDeviceNames.All(name =>
        EquipmentPaletteBaseGroups.SelectMany(group => group.Cards).Any(card => card.Spec.Name == name && CanAddEquipmentPaletteCard(card)));

    public ICommand StartEmptySceneCommand => _startEmptySceneCommand ??= CreateRelayCommand(_ =>
    {
        _emptySceneRecipeIds.Add(CurrentProject.Id);
        OnPropertyChanged(nameof(ShowLineFormPick));
    }, _ => ShowLineFormPick);

    private void PickLineForm(string? key)
    {
        if (key == RobotPickPlaceCard.Key) { PickRobotPickPlace(); return; }
        var separate = key == LineFormCatalog.SortKey;
        if (separate && !Layout.AutoConnectDefaultSteps) return;
        var form = separate || key == LineFormCatalog.InspectionKey ? LineFormCatalog.Inspection
            : LineFormCatalog.All.FirstOrDefault(candidate => candidate.Key == key);
        if (form is null || !ShowLineFormPick) return;
        var palette = EquipmentPaletteBaseGroups.SelectMany(group => group.Cards).ToArray();
        var cards = form.BaseDeviceNames.Select(name => palette.FirstOrDefault(card => card.Spec.Name == name)).ToArray();
        if (cards.Any(card => card is null || !CanAddEquipmentPaletteCard(card))) return;
        _layoutAuthoring.TryRunAsOneEdit(() =>
        {
            var before = _layoutAuthoring.CaptureRollbackPoint();
            foreach (var card in cards) AddEquipmentPaletteCard(card);
            var unit = Layout.SelectedItem?.Component?.UnitId;
            if (Layout.Items.Count < cards.Length || separate &&
                (string.IsNullOrEmpty(unit) || !_layoutAuthoring.TryAddPusher(unit) ||
                 !CurrentProject.Sequences.Any(sequence => sequence.UnitId == unit &&
                     sequence.Steps.Any(step => step.Action == SequenceStepAction.BranchInspection)) ||
                 !Layout.Items.Any(item => item.Component is { MaterialRoute: "NG", Kind: LayoutComponentKind.ExitPosition })))
            {
                _layoutAuthoring.Rollback(before);
                ShowToast(OpenVisionLanguageService.T("LineForm.Rollback"));
            }
        });
        if (Layout.Items.Count > 0) _pickedLineFormKeys[CurrentProject.Id] = form == LineFormCatalog.Inspection ? "conveyor" : form.Key;
        OnPropertyChanged(nameof(EquipmentPaletteCardGroups));
    }

    // 예제 29 카드: 예제 장치를 지금 레시피에 놓고, 카메라를 P1 위쪽으로 옮기고, 유닛 시퀀스 자동 생성을 돈다. 전부 편집 1건(Ctrl+Z 한 번).
    private void PickRobotPickPlace()
    {
        if (!ShowLineFormPick || !TryResolvePendingPlacementDraft()) return;
        var unitId = ResolveActiveEquipmentUnitId() ?? EquipmentComponentLibraryUnits[0].Key;
        Layout.ShowUnit(unitId);
        var added = false;
        var edited = _layoutAuthoring.TryRunAsOneEdit(() =>
        {
            _layoutAuthoring.TryApplyDefinitionChange(() => added = RobotPickPlaceCard.TryAddParts(CurrentProject, unitId, cameraAtPickPoint: true) is null);
            if (added) _layoutAuthoring.TryGenerateUnitSequence(unitId);
        });
        if (!edited || !added) return;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        OnPropertyChanged(nameof(EquipmentPaletteCardGroups));
    }

    private void OnLineFormInputChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ShowLineFormPick) or nameof(IsNewProjectNameEntryEnabled) or nameof(IsNewProjectNameDialogOpen))
        {
            RaiseCanExecuteChanged(_pickLineFormCommand);
            RaiseCanExecuteChanged(_startEmptySceneCommand);
            return;
        }
        if (args.PropertyName is nameof(IsDesignMode) or nameof(IsRunMode) or nameof(IsRunning) or nameof(IsSceneEditable) or nameof(HasAuthoredLayout)
            or nameof(IsStationUnitEditorOpen) or nameof(IsEquipmentComponentLibraryDialogOpen) or nameof(CurrentProject))
        {
            OnPropertyChanged(nameof(ShowLineFormPick));
            OnPropertyChanged(nameof(EquipmentPaletteCardGroups));
        }
    }

    // 대화상자 "놓을 유닛: 이름" 한 줄의 이름 부분. 콤보를 뺀 대신 현재 유닛 규칙(EquipmentComponentLibraryUnitId)을 그대로 보인다.
    public string EquipmentComponentLibraryTargetUnitName => EquipmentComponentLibraryUnits
        .Where(unit => unit.Key == EquipmentComponentLibraryUnitId).Select(unit => unit.Value).FirstOrDefault() ?? string.Empty;

    public string EquipmentComponentLibraryName
    {
        get => _equipmentComponentLibraryName;
        set => SetEquipmentComponentLibraryInput(ref _equipmentComponentLibraryName, value, nameof(EquipmentComponentLibraryName));
    }

    public string EquipmentComponentLibraryX
    {
        get => _equipmentComponentLibraryX;
        set => SetEquipmentComponentLibraryInput(ref _equipmentComponentLibraryX, value, nameof(EquipmentComponentLibraryX));
    }

    public string EquipmentComponentLibraryY
    {
        get => _equipmentComponentLibraryY;
        set => SetEquipmentComponentLibraryInput(ref _equipmentComponentLibraryY, value, nameof(EquipmentComponentLibraryY));
    }

    private bool _isEquipmentSlotsPanelOpen;
    private ICommand? _openUnitSettingsCommand;

    /// <summary>[유닛 설정] 창의 열림 플래그. 토글 단추로 열면 활성 유닛으로 채운다. 실행 중이면 열지 않고 잠김 알림을 띄운다.</summary>
    public bool IsEquipmentSlotsPanelOpen
    {
        get => _isEquipmentSlotsPanelOpen;
        set
        {
            if (value && !_isEquipmentSlotsPanelOpen)
            {
                OpenUnitSettings(Layout.ActiveUnitId);
                return;
            }
            SetProperty(ref _isEquipmentSlotsPanelOpen, value);
        }
    }

    public UnitSettingsDialogViewModel UnitSettings { get; }

    /// <summary>줄의 [유닛 설정] 단추 글자. 그 유닛의 고정 지그 제품이 켜져 있으면 X · Y를 덧붙인다(spec5:341).</summary>
    public string UnitSettingsButtonText
    {
        get
        {
            var text = OpenVisionLanguageService.Tr("유닛 설정");
            var activeId = Layout.ActiveUnitId;
            var units = CurrentProject.Stations.SelectMany(station => station.Units).ToList();
            var unit = units.FirstOrDefault(item => item.Id == activeId) ?? units.FirstOrDefault();
            return unit is { FixedJigEnabled: true }
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.UnitSettings.FixedProduct"),
                    (unit.FixedProductX ?? 0).ToString("0.###", CultureInfo.CurrentCulture), (unit.FixedProductY ?? 0).ToString("0.###", CultureInfo.CurrentCulture))
                : text;
        }
    }

    private void OpenUnitSettings(string? unitId)
    {
        if (!IsSceneEditable)
        {
            ShowEditLockedHint();
            OnPropertyChanged(nameof(IsEquipmentSlotsPanelOpen)); // 토글 단추의 눌림을 되돌린다.
            return;
        }
        if (ToastActionCommand is null && ToastSecondaryActionCommand is null) ClearToast();
        UnitSettings.Open(unitId);
        SetProperty(ref _isEquipmentSlotsPanelOpen, true, nameof(IsEquipmentSlotsPanelOpen));
    }

    public bool IsBulkMoveEditorOpen
    {
        get => _isBulkMoveEditorOpen;
        private set
        {
            if (!SetProperty(ref _isBulkMoveEditorOpen, value)) return;
            if (!value)
            {
                BulkMoveModeIndex = 0;
                _bulkMoveItems = [];
                _bulkMoveReview = null;
                _bulkMoveInput = null;
            }
            RaiseCanExecuteChanged(_openBulkMoveEditorCommand);
            RaiseCanExecuteChanged(_applyBulkMoveCommand);
            RaiseCanExecuteChanged(_cancelBulkMoveCommand);
            RaiseCanExecuteChanged(_removeEquipmentUnitCommand);
            RaiseCanExecuteChanged(_removeSelectedStationCommand);
            RaiseCanExecuteChanged(_openStationUnitEditorCommand);
            RaiseCanExecuteChanged(_openEquipmentCameraSettingsCommand);
        RaiseCanExecuteChanged(_openEquipmentPropertiesCommand);
            RaiseCanExecuteChanged(_openEquipmentDriveTabCommand);
            RaiseCanExecuteChanged(_openEquipmentSinglePartCheckCommand);
            RaiseCanExecuteChanged(_openEquipmentSequenceReferencesCommand);
            RaiseCanExecuteChanged(_addEquipmentLayoutComponentCommand);
            RaiseCanExecuteChanged(_addEquipmentLayoutComponentFromMenuCommand);
            RaiseCanExecuteChanged(_addTrayJigCommand);
            RaiseCanExecuteChanged(_openEquipmentCustomTypeFromPaletteCommand);
        }
    }

    public bool IsEquipmentSinglePartCheckOpen
    {
        get => _isEquipmentSinglePartCheckOpen;
        private set
        {
            if (!SetProperty(ref _isEquipmentSinglePartCheckOpen, value)) return;
            if (!value) EquipmentObservation.Close();
            OnPropertyChanged(nameof(RightPanelHeaderText));
        }
    }

    public EquipmentSinglePartObservation EquipmentObservation { get; } = new();

    public bool IsEquipmentDriveTabOpen
    {
        get => _isEquipmentDriveTabOpen;
        private set => SetProperty(ref _isEquipmentDriveTabOpen, value);
    }

    public IReadOnlyList<string> BulkMoveAnchorNames { get; private set; } = [];
    public bool CanChooseBulkMoveMode => _bulkMoveItems.Length >= 2;
    public bool UsesBulkMoveAnchor => BulkMoveModeIndex > 0;
    public bool UsesBulkMoveGap => BulkMoveModeIndex is 2 or 3;
    public string BulkMovePreviewText => _bulkMoveReview?.Message ?? string.Empty;

    public int BulkMoveModeIndex
    {
        get => _bulkMoveModeIndex;
        set
        {
            if (value is < 0 or > 3 || value != 0 && !CanChooseBulkMoveMode || !SetProperty(ref _bulkMoveModeIndex, value)) return;
            OnPropertyChanged(nameof(UsesBulkMoveAnchor));
            OnPropertyChanged(nameof(UsesBulkMoveGap));
            RefreshBulkMovePreview();
        }
    }

    public int BulkMoveAnchorIndex
    {
        get => _bulkMoveAnchorIndex;
        set
        {
            if (value < 0 || value >= _bulkMoveItems.Length || !SetProperty(ref _bulkMoveAnchorIndex, value)) return;
            RefreshBulkMovePreview();
        }
    }

    public string BulkMoveXText
    {
        get => _bulkMoveXText;
        set
        {
            if (!SetProperty(ref _bulkMoveXText, value ?? string.Empty)) return;
            RefreshBulkMovePreview();
        }
    }

    public string BulkMoveZText
    {
        get => _bulkMoveZText;
        set
        {
            if (!SetProperty(ref _bulkMoveZText, value ?? string.Empty)) return;
            RefreshBulkMovePreview();
        }
    }

    public string BulkMoveTitleText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.BulkMoveTitle"),
        Layout.SelectionCount);

    public string BulkMoveValidationText => UsesBulkMoveAnchor
        ? _bulkMoveInput is null ? OpenVisionLanguageService.T("Layout.Relative.Invalid") :
            _bulkMoveReview is null ? OpenVisionLanguageService.T("Layout.Arrange.Stale") : string.Empty
        : TryGetBulkMoveOffsets(out _, out _) ? string.Empty : OpenVisionLanguageService.T("Equipment.BulkMoveInvalid");

    public bool IsCreatingNewStation
    {
        get => _isCreatingNewStation;
        set
        {
            if (!SetProperty(ref _isCreatingNewStation, value)) return;
            OnPropertyChanged(nameof(SelectedStationChoiceId));
            OnPropertyChanged(nameof(StationUnitValidationText));
            OnPropertyChanged(nameof(StationUnitRemovalHintText));
            OnPropertyChanged(nameof(HasSelectedStationChildren));
            RaiseCanExecuteChanged(_addStationUnitCommand);
            RaiseCanExecuteChanged(_removeSelectedStationCommand);
        }
    }

    public string StationNameDraft
    {
        get => _stationNameDraft;
        set
        {
            if (!SetProperty(ref _stationNameDraft, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(StationUnitValidationText));
            RaiseCanExecuteChanged(_addStationUnitCommand);
        }
    }

    public string UnitNameDraft
    {
        get => _unitNameDraft;
        set
        {
            if (!SetProperty(ref _unitNameDraft, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(StationUnitValidationText));
            RaiseCanExecuteChanged(_addStationUnitCommand);
        }
    }

    public string? SelectedStationId
    {
        get => _selectedStationId;
        set
        {
            if (!SetProperty(ref _selectedStationId, value)) return;
            OnPropertyChanged(nameof(SelectedStationChoiceId));
            OnPropertyChanged(nameof(StationUnitValidationText));
            OnPropertyChanged(nameof(StationUnitRemovalHintText));
            OnPropertyChanged(nameof(HasSelectedStationChildren));
            RaiseCanExecuteChanged(_addStationUnitCommand);
            RaiseCanExecuteChanged(_removeSelectedStationCommand);
        }
    }

    public IReadOnlyList<SequenceUnitNavigationItem> SequenceNavigationItems
    {
        get
        {
            var units = CurrentProject.Stations.SelectMany(station => station.Units).ToArray();
            var items = units.Select(unit =>
            {
                var sequence = CurrentProject.Sequences.FirstOrDefault(candidate => candidate.UnitId == unit.Id);
                // Same device rule as MachineLayoutViewModel.EquipmentScopeDeviceCountText: placed component, not a workpiece, owned by the unit.
                var deviceCount = Layout.Items.Count(item => IsUnitDevice(item, unit.Id));
                return new SequenceUnitNavigationItem($"unit:{unit.Id}", unit.Name, unit.Id, unit.Id, sequence?.Id, sequence?.Steps.Count ?? 0, deviceCount);
            });
            return items.Concat(CurrentProject.Sequences.Where(sequence => string.IsNullOrEmpty(sequence.UnitId) || !units.Any(unit => unit.Id == sequence.UnitId))
                .Select(sequence => new SequenceUnitNavigationItem($"sequence:{sequence.Id}", sequence.Name, sequence.Id, null, sequence.Id, sequence.Steps.Count))).ToArray();
        }
    }

    public string SequencePipelineBadgeText
    {
        get
        {
            var units = SequenceNavigationItems.Where(item => item.UnitId is not null).ToArray();
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.PipelineBadge"), units.Length, units.Sum(item => item.DeviceCount));
        }
    }

    // 시퀀스 편집 오른쪽 패널 카드(spec5:244). 장치 카드: 고른 장치(배치 구성 요소)를 target으로 쓰는 전체 시퀀스 스텝 수.
    // 장치 연결은 BehaviorBindingId(없으면 구성 요소 Id) 기준이다.
    public bool HasSelectedDeviceCard => !_disposed && Navigation.IsSequenceWorkspace && Layout.SelectionCount == 1
        && Layout.SelectedItem?.Component is { Kind: not LayoutComponentKind.Workpiece };

    public string SelectedDeviceCardText
    {
        get
        {
            if (Layout.SelectedItem is not { Component: { } component } item) return string.Empty;
            var targets = new HashSet<string> { item.Id };
            if (!string.IsNullOrEmpty(component.BehaviorBindingId)) targets.Add(component.BehaviorBindingId);
            var count = CurrentProject.Sequences.Sum(sequence => sequence.Steps.Count(step => targets.Contains(step.TargetId)));
            // 부품 ID 대신 장비 목록 행과 같은 "이름 · 화면 태그"(사용자 지시 2026-12-03). 태그가 없는 종류는 이름만.
            var tag = Layout.SceneChannelCodeResolver(item);
            var name = string.IsNullOrWhiteSpace(item.CurrentName) ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : item.CurrentName;
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.DeviceCardTitle"), tag.Length > 0 ? $"{name} · {tag}" : name, count);
        }
    }

    private SequenceUnitNavigationItem? EmptyUnitCardItem => SequenceNavigationItems.FirstOrDefault(item => item.Key == SelectedSequenceNavigationKey) is { UnitId: not null, StepCount: 0 } empty ? empty : null;

    public bool HasEmptyUnitCard => !_disposed && Navigation.IsSequenceWorkspace && EmptyUnitCardItem is not null;

    public string EmptyUnitCardText => string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.EmptyUnitCardTitle"), EmptyUnitCardItem?.DeviceCount ?? 0);

    private void RaiseSequenceCardsChanged()
    {
        // 실행 중에는 스냅샷마다(RefreshSimulationDeviceRows → RaiseSelectedDeviceChanged) 불린다. 두 카드는 시퀀스 작업 화면에서만 보이는데(Has…),
        // 카드 글은 읽을 때마다 레시피 · 배치를 훑어(EmptyUnitCardText는 SequenceNavigationItems를 새로 만든다) 스냅샷마다 할당이 생겼다(2026-12-06 측정).
        // 시퀀스 작업 화면이 아니었고 지금도 아니면 숨은 카드의 글은 알리지 않는다. 화면에 들어오면(IsSequenceWorkspace 변경 경로) 글도 함께 알린다.
        bool sequenceWorkspace = !_disposed && Navigation.IsSequenceWorkspace;
        bool raiseText = sequenceWorkspace || _sequenceCardsWorkspace;
        _sequenceCardsWorkspace = sequenceWorkspace;
        OnPropertyChanged(nameof(HasSelectedDeviceCard)); if (raiseText) OnPropertyChanged(nameof(SelectedDeviceCardText));
        OnPropertyChanged(nameof(HasEmptyUnitCard)); if (raiseText) OnPropertyChanged(nameof(EmptyUnitCardText));
    }
    private bool _sequenceCardsWorkspace = true;

    // 시퀀스 단계 카드의 [+ 장치 추가]: 장비 배치 단계로 바꾼 뒤 기존 장치 라이브러리 대화상자 명령을 실행한다(그 명령은 장비 배치 단계에서만 실행된다).
    public ICommand AddDeviceFromSequenceCommand => _addDeviceFromSequenceCommand ??= CreateRelayCommand(
        _ =>
        {
            Navigation.OpenEquipmentWorkspaceCommand.Execute(null);
            if (Navigation.IsEquipmentWorkspace && OpenEquipmentComponentLibraryDialogCommand.CanExecute(null)) OpenEquipmentComponentLibraryDialogCommand.Execute(null);
        },
        _ => Navigation.OpenEquipmentWorkspaceCommand.CanExecute(null));
    private RelayCommand? _addDeviceFromSequenceCommand;

    // 장비·공정 메뉴의 세 줄은 시안처럼 항상 켜 두고, 할 수 없으면 원래 명령 대신 이유를 알린다(시안 r76Paste · moveDlg · 장치 추가).
    public ICommand AddDeviceMenuCommand => _addDeviceMenuCommand ??= CreateRelayCommand(_ =>
    {
        if (!IsSceneEditable || !AddDeviceFromSequenceCommand.CanExecute(null)) ShowEditLockedHint();
        else AddDeviceFromSequenceCommand.Execute(null);
    });
    private RelayCommand? _addDeviceMenuCommand;

    public ICommand EquipmentPaletteFromMenuCommand => _equipmentPaletteFromMenuCommand ??= CreateRelayCommand(_ =>
    {
        if (!Navigation.IsEquipmentWorkspace)
        {
            if (!IsSceneEditable || IsModeTransitioning || IsEditLockedByRun
                || !Navigation.OpenEquipmentWorkspaceCommand.CanExecute(null))
            {
                ShowEditLockedHint();
                return;
            }
            Navigation.OpenEquipmentWorkspaceCommand.Execute(null);
            if (!Navigation.IsEquipmentWorkspace) return;
        }
        Navigation.EquipmentPaletteMenuCommand.Execute(null);
    });
    private RelayCommand? _equipmentPaletteFromMenuCommand;

    public ICommand BulkMoveMenuCommand => _bulkMoveMenuCommand ??= CreateRelayCommand(_ =>
    {
        if (OpenBulkMoveEditorCommand.CanExecute(null)) OpenBulkMoveEditorCommand.Execute(null);
        else ShowToast(OpenVisionLanguageService.T(!Layout.HasSelection ? "Menu.MoveNeedSelection" : "Shell.EditLockedToast"));
    });
    private RelayCommand? _bulkMoveMenuCommand;

    public ICommand PasteStepMenuCommand => _pasteStepMenuCommand ??= CreateRelayCommand(_ =>
    {
        if (SequenceEditor.PasteStepCommand.CanExecute(null)) SequenceEditor.PasteStepCommand.Execute(null);
        else ShowToast(OpenVisionLanguageService.T(IsSceneEditable ? "Seq.PasteNone" : "Shell.EditLockedToast"));
    });
    private RelayCommand? _pasteStepMenuCommand;

    public bool CanNavigateSequenceUnits => !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsModeTransitioning && !SequenceEditor.IsStepTestBusy;

    public string? SelectedSequenceNavigationKey
    {
        get => SequenceEditor.SelectedSequence is { } sequence
            ? SequenceNavigationItems.FirstOrDefault(item => item.SequenceId == sequence.Id)?.Key
            : Layout.ActiveUnitId is { } unitId ? $"unit:{unitId}" : null;
        set => SelectSequenceNavigationItem(value);
    }

    public IReadOnlyList<MachineStationDefinition> ProjectStations => CurrentProject.Stations;
    public IReadOnlyList<VirtualAxisDefinition> ProjectAxes => CurrentProject.Axes;
    public IReadOnlyList<DeviceDefinition> ProjectDevices => CurrentProject.Devices;
    // 3D 이송 띠용 전체 유닛 목록(R6C12). 유닛 추가 · 삭제 · 불러오기 때 같이 알린다.
    public IReadOnlyList<MachineUnitDefinition> ProjectUnits => CurrentProject.Stations.SelectMany(station => station.Units).ToArray();

    public IReadOnlyList<KeyValuePair<string, string>> StationUnitStationChoices => ProjectStations
        .Select(station => new KeyValuePair<string, string>(station.Id, station.Name))
        .Append(new KeyValuePair<string, string>(string.Empty, OpenVisionLanguageService.T("Equipment.StationUnitNewStationOption")))
        .ToArray();

    public string? SelectedStationChoiceId
    {
        get => IsCreatingNewStation ? string.Empty : SelectedStationId;
        set
        {
            if (value is null) return;
            if (value.Length > 0) SelectedStationId = value;
            IsCreatingNewStation = value.Length == 0;
        }
    }

    public string StationUnitValidationText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(UnitNameDraft) || UnitNameDraft.Trim().Length > 80)
            {
                return OpenVisionLanguageService.T("Equipment.StationUnitUnitNameRequired");
            }

            if (IsCreatingNewStation)
            {
                return string.IsNullOrWhiteSpace(StationNameDraft) || StationNameDraft.Trim().Length > 80
                    ? OpenVisionLanguageService.T("Equipment.StationUnitStationNameRequired")
                    : string.Empty;
            }

            return ProjectStations.Any(station => string.Equals(station.Id, SelectedStationId, StringComparison.Ordinal))
                ? string.Empty
                : OpenVisionLanguageService.T("Equipment.StationUnitStationRequired");
        }
    }

    public string StationUnitRemovalHintText
    {
        get
        {
            var station = SelectedExistingStation;
            return station is { Units.Count: > 0 }
                ? string.Format(CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Equipment.StationRemovalRequiresEmpty"), station.Units.Count)
                : string.Empty;
        }
    }

    public bool HasSelectedStationChildren => SelectedExistingStation is { Units.Count: > 0 };

    private MachineStationDefinition? SelectedExistingStation => !IsCreatingNewStation
        ? ProjectStations.FirstOrDefault(station => string.Equals(station.Id, SelectedStationId, StringComparison.Ordinal))
        : null;

    private bool CanRemoveSelectedStation => IsStationUnitEditorOpen
        && IsSceneEditable
        && (Navigation.IsEquipmentWorkspace || Navigation.IsSimulationWorkspace)
        && !IsCreatingNewStation
        && !IsBulkMoveEditorOpen
        && !_isApplyingProject
        && !_sessionCloseRequested
        && !_disposed
        && SelectedExistingStation is { Units.Count: 0 };

    public bool HasProcessPlanReturnContext => _recipeAuthoring is { ProcessPlanReview.HasReturnContext: true };
    public string? ProcessPlanReturnStepId => _recipeAuthoring?.ProcessPlanReview.ReturnStepId;
    public string ProcessPlanReviewPositionText => _recipeAuthoring?.ProcessPlanReview.ReviewPositionText ?? string.Empty;
    public bool HasSelectedAxisDefinition => AxisDriveTuningEditor is not null;
    public bool HasSelectedAnalogChannel => AnalogIoAuthoring is not null;
    public MachineLayoutViewModel Layout { get; }
    public LayoutAuthoringWorkspace LayoutAuthoring => _layoutAuthoring;
    /// <summary>화면이 이름으로 묶는 모듈 화면 모델. 검증 모듈이 없으면 null이다.</summary>
    public object? RecipeAuthoring => _recipeAuthoring;
    public object? RecipeConnections => _recipeAuthoring?.Connections;
    public object? DryRunPlayback => _recipeAuthoring?.Playback;
    public object? Verification => VerificationCases;
    public bool HasVerificationModule => _recipeAuthoring is not null;
    internal IVerificationCases? VerificationCases { get; }
    private ISimulationReadiness? Readiness => _recipeAuthoring?.Connections.DryRun;
    public SequenceEditorViewModel SequenceEditor { get; }
    public SequenceSceneLabelFocus SequenceSceneLabels => _selectionSynchronization.GetSequenceSceneLabels();
    /// <summary>시안 v24 2. 시퀀스 편집 재생 막대 · 재생 헤드(3D · 흐름도 · 표 · 트랙 공통).</summary>
    public SequencePlaybackViewModel SequencePlayback { get; private set; } = null!;

    /// <summary>시안 v24 3D 스텝 번호: 고른 시퀀스의 스텝이 3D에 그려진 부품 하나로 정해지면 그 장면 항목 ID.</summary>
    internal string? SequenceStepSceneItemId(string stepId) =>
        SequenceEditor.Steps.FirstOrDefault(step => step.Id == stepId) is { } step ? _selectionSynchronization.FindSequenceStepSceneItemId(step) : null;
    public DockSequenceLaneViewModel DockSequence { get; } = new();
    private VisionDockContextViewModel? _visionDock;
    /// <summary>3단계 도크 카메라 맥락 줄 자료(처음 쓸 때 만든다).</summary>
    public VisionDockContextViewModel VisionDock => _visionDock ??= new(_camera, SequenceEditor);
    public SimulationWorkspaceViewModel SimulationWorkspace { get; }

    /// <summary>상태 표시줄 왼쪽 "확인 필요 N" 칩이 쓰는 값. N은 실패 또는 준비 안 됨 상태인 검증 항목 수이며 0이면 칩을 숨긴다.</summary>
    // 설정의 "확인 필요 수 표시"가 꺼져 있으면 상태 표시줄 칩만 숨긴다. 명령 가능 여부도 같은 값을 따른다.
    public bool HasVerificationAttention => (Settings is null || Settings.ShowAttention) && VerificationCases?.AttentionCount > 0;
    public string VerificationAttentionText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("확인 필요 {0}"), VerificationCases?.AttentionCount ?? 0);
    /// <summary>칩을 누르면 4단계 검증 작업대를 열고 첫 실패 · 준비 안 됨 항목을 고른다.</summary>
    public ICommand OpenVerificationAttentionCommand => _openVerificationAttentionCommand ??= CreateRelayCommand(_ => OpenVerificationAttention(), _ => HasVerificationAttention);
    private ICommand? _openVerificationAttentionCommand;
    public ICommand EquipmentInspectorManualCommand => _equipmentInspectorManualCommand ??= new AsyncRelayCommand(
        parameter => ExecuteEquipmentInspectorManualAsync(parameter as string ?? string.Empty),
        parameter => CanExecuteEquipmentInspectorManual(parameter as string ?? string.Empty), HandleCommandException);
    // 속성 칸 수동 단추의 셸 공통 조건. 모듈 단추(IStudioCommands.CanRunManualAction)도 같은 조건을 쓴다.
    private bool CanRunInspectorManualAction() =>
        !(_disposed || _sessionCloseRequested || !_isManualControlEntryReady || _equipmentInspectorManualBusy || _isApplyingProject || IsValidationBusy || EquipmentObservation.IsVisible
            || _isModeTransitioning || Layout.SelectionCount != 1 || !Navigation.IsEquipmentWorkspace
            || RuntimeProjection.AutomaticRun.IsActive || RuntimeProjection.CurrentSequence?.Status == SequenceExecutionStatus.Running
            || IsRunning && RuntimeProjection.ControlOwner != SimulationControlOwner.Manual);

    // 원점 · 목표 이동 · 조그는 시운전 모듈 칸이 맡는다(1-c1). 여기에는 셸에 남은 단추만 있다.
    private bool CanExecuteEquipmentInspectorManual(string action)
    {
        if (!CanRunInspectorManualAction()) return false;
        var component = Layout.SelectedItem?.Component;
        return action switch
        {
            "capture" => component?.Kind == LayoutComponentKind.Camera,
            _ => false
        };
    }

    private Task ExecuteEquipmentInspectorManualAsync(string action) =>
        CanExecuteEquipmentInspectorManual(action) ? RunInspectorManualActionAsync(requested => ExecuteShellInspectorActionAsync(action, requested)) : Task.CompletedTask;

    /// <summary>
    /// 속성 칸 수동 단추 하나: 진행 중 표시 → 수동 조작 준비(필요하면 확인) → 레시피 · 고른 부품이 그대로면 실행 → 화면 갱신.
    /// 셸 단추와 모듈 단추(IStudioCommands.RunManualActionAsync)가 같은 순서를 쓴다.
    /// </summary>
    private async Task RunInspectorManualActionAsync(Func<LayoutComponentDefinition, Task> action)
    {
        if (!CanRunInspectorManualAction() || Layout.SelectedItem?.Component is not { } requested) return;
        var project = CurrentProject;
        _equipmentInspectorManualBusy = true;
        _equipmentInspectorManualCommand?.RaiseCanExecuteChanged();
        _studioHost?.RaiseRuntimeProjectionChanged();
        try
        {
            if (!await ManualEquipment.PrepareInspectorActionAsync() || !ReferenceEquals(project, CurrentProject)
                || !ReferenceEquals(requested, Layout.SelectedItem?.Component)) return;
            await action(requested);
            ApplyMonitorSnapshot(_simulationSession.Engine.CurrentSnapshot);
        }
        finally
        {
            _equipmentInspectorManualBusy = false;
            RefreshEquipmentInspectorManualPresentation();
            _studioHost?.RaiseRuntimeProjectionChanged();
        }
    }

    private bool CanStageManualAxisTeaching(VirtualAxisDefinition axis, string name) =>
        CanRunInspectorManualAction() && IsManualAxisTeachingTarget(axis, name)
        && !_runtimeDefinitionDirty && !_simulationSession.RunControl.IsBusy && !_manualEquipment.IsStartingManualControl
        && TryReadStoppedTeachingPosition(_simulationSession.Engine.CurrentSnapshot, axis.Id, out _);

    private bool IsManualAxisTeachingTarget(VirtualAxisDefinition axis, string name) =>
        !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsValidationBusy
        && IsEquipmentSinglePartCheckOpen && Navigation.IsEquipmentWorkspace && Navigation.IsInspectorOpen
        && Layout.SelectionCount == 1 && HasSelectedAxisStage && ReferenceEquals(axis, CurrentAxisDefinition)
        && !HasPendingPropertyInput && !SequenceEditor.HasPendingStepDraft
        && !string.IsNullOrWhiteSpace(name) && axis.TeachingPositions?.ContainsKey(name) == true;

    private bool TryReadStoppedTeachingPosition(SimulationSnapshot snapshot, string axisId, out double position)
    {
        position = default;
        if (snapshot.ProjectId != CurrentProject.Id || snapshot.AutomaticRun.IsActive
            || snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Running)
            || (IsRunMode ? snapshot.ControlOwner != SimulationControlOwner.Manual : snapshot.ControlOwner != SimulationControlOwner.Definition)) return false;
        var axis = snapshot.Axes.FirstOrDefault(candidate => candidate.Id == axisId);
        if (axis is not { State: AxisState.Idle or AxisState.Stopped, Velocity: 0, DriveAlarmActive: false } || !double.IsFinite(axis.Position)) return false;
        position = axis.Position;
        return true;
    }

    private async Task StageManualAxisTeachingAsync(VirtualAxisDefinition axis, string name, Func<bool> isSelectionCurrent)
    {
        if (!CanStageManualAxisTeaching(axis, name) || !isSelectionCurrent()) return;
        var project = CurrentProject;
        var revision = _projectLifecycle.Revision;
        var component = Layout.SelectedItem?.Component;
        bool IsTargetCurrent() => ReferenceEquals(project, CurrentProject) && revision == _projectLifecycle.Revision
            && ReferenceEquals(component, Layout.SelectedItem?.Component) && IsManualAxisTeachingTarget(axis, name) && isSelectionCurrent();

        _equipmentInspectorManualBusy = true;
        _equipmentInspectorManualCommand?.RaiseCanExecuteChanged();
        _studioHost?.RaiseRuntimeProjectionChanged();
        try
        {
            var snapshot = _simulationSession.Engine.CurrentSnapshot;
            if (!IsTargetCurrent() || !TryReadStoppedTeachingPosition(snapshot, axis.Id, out var position)) return;
            if (IsRunMode)
            {
                if (!await ManualEquipment.PauseInspectorControlAsync() || !IsTargetCurrent() || _isModeTransitioning) return;
                var paused = _simulationSession.Engine.CurrentSnapshot;
                if (paused.RunMode != SimulationRunMode.Paused || paused.RuntimeGeneration != snapshot.RuntimeGeneration
                    || !TryReadStoppedTeachingPosition(paused, axis.Id, out position)) return;
                await BeginDesignModeTransitionAsync(new SimulationRuntimeIdentity(paused.ProjectId, paused.RuntimeGeneration));
            }

            if (!IsSceneEditable || IsEditLockedByRun || _isModeTransitioning || !IsTargetCurrent()
                || !OpenEquipmentDriveTabCommand.CanExecute(null)
                || Layout.SelectedComponentEditor?.Teaching?.TryStageRecordedPosition(name, position) != true) return;
            ShowEquipmentDriveTab();
        }
        finally
        {
            _equipmentInspectorManualBusy = false;
            RefreshEquipmentInspectorManualPresentation();
            _studioHost?.RaiseRuntimeProjectionChanged();
        }
    }

    private async Task ExecuteShellInspectorActionAsync(string action, LayoutComponentDefinition requested)
    {
        switch (action)
        {
            case "capture":
                await Camera.TriggerFromInspectorAsync();
                break;
        }
    }

    private void RefreshEquipmentInspectorManualPresentation()
    {
        OnPropertyChanged(nameof(ShowNoInspectorManualCommand));
        _equipmentInspectorManualCommand?.RaiseCanExecuteChanged();
    }

    public ManualEquipmentCommissioningViewModel ManualEquipment => _manualEquipment;
    public CameraCommissioningViewModel Camera => _camera;
    // Compatibility for existing callers; the Camera inspector binds directly to Camera.
    public CameraImageSourceEditorViewModel CameraImageSourceEditor => _camera.ImageSourceEditor;

    /// <summary>통합 설정 창의 이 PC 설정. 다른 화면은 IStudioSettings로만 읽는다.</summary>
    public StudioSettingsViewModel Settings { get; }

    /// <summary>설정 창 열기(Ctrl+,). 매개변수는 처음 보일 분류 ID(없으면 general). 창은 SettingsPresenter를 채운 ShellWindow가 띄운다.</summary>
    internal CommandShortcuts UserShortcuts => _userShortcuts ??= new(this, StudioUiPreferenceStore.CreateDefault());
    public ICommand OpenSettingsCommand => _openSettingsCommand ??= new RelayCommand(p => SettingsPresenter?.Invoke(p as string ?? "general"), _ => SettingsPresenter is not null);
    private ICommand? _openSettingsCommand;
    public Action<string>? SettingsPresenter { get; set; }
    public SceneSnapshotStore SceneSnapshots { get; }
    public EquipmentMaterialFlowViewModel EquipmentMaterialFlow { get; } = new();
    public bool HasMaterialHandling => MaterialFlowRuntimeProviders.IsAvailable;
    public MaterialFlowSettingsViewModel MaterialFlowSettings { get; }
    public RunHistoryViewModel RunHistory { get; }
    public InternalErrorPanelViewModel InternalError { get; }
    public RunResultSummaryViewModel RunResultSummary { get; }
    // 3D 장면 I/O 태그 칩. 칩 자료는 IoChannelAddressing 항목(장치 → 신호 id)과 DigitalIo.Signals 행(값 · 강제)이다.
    // Assign은 호출마다 전체를 도니 구성요소 id → 신호 목록을 신호 구성(Signals 컬렉션)·프로젝트가 바뀔 때까지 캐시하고, 값 · 강제는 칩을 만들 때 행에서 직접 읽는다.
    private int _sceneIoTagRevision;
    private Dictionary<string, List<(string SignalId, DigitalIoSignalItemViewModel? Signal)>>? _sceneIoTagCache;
    private MachineProjectDocument? _sceneIoTagCacheProject;
    private readonly List<DigitalIoSignalItemViewModel> _sceneIoTagSubscribed = new();

    /// <summary>3D 뷰가 신호 값 · 강제가 바뀐 것을 알아채는 값(바뀔 때마다 1 올라간다).</summary>
    public int SceneIoTagRevision
    {
        get => _sceneIoTagRevision;
        private set
        {
            if (_sceneIoTagRevision == value) return;
            _sceneIoTagRevision = value;
            OnPropertyChanged();
        }
    }

    public Func<LayoutItem, IReadOnlyList<Scene3DIoTagChip>> SceneIoTagChipResolver => ResolveSceneIoTagChips;

    private IReadOnlyList<Scene3DIoTagChip> ResolveSceneIoTagChips(LayoutItem item)
    {
        if (item.Component is not { } component) return Array.Empty<Scene3DIoTagChip>();
        var project = CurrentProject;
        if (_sceneIoTagCache is null || !ReferenceEquals(_sceneIoTagCacheProject, project))
        {
            var cache = new Dictionary<string, List<(string, DigitalIoSignalItemViewModel?)>>(StringComparer.Ordinal);
            foreach (var entry in IoChannelAddressing.Assign(project))
            {
                var signalId = IoChannelAddressing.SignalId(entry.Component, entry.Device);
                // 실행 전에는 Signals 행이 아직 없다(스냅샷이 올 때 채워진다). 행이 없으면 꺼짐·강제 없음으로 그린다.
                var row = DigitalIo.Signals.FirstOrDefault(signal => signal.Id == signalId);
                if (!cache.TryGetValue(entry.Component.Id, out var list)) cache[entry.Component.Id] = list = new();
                list.Add((signalId, row));
            }

            (_sceneIoTagCache, _sceneIoTagCacheProject) = (cache, project);
        }

        if (!_sceneIoTagCache.TryGetValue(component.Id, out var rows)) return Array.Empty<Scene3DIoTagChip>();
        // ON/OFF/FORCED는 시안 고정 글자라 번역하지 않는다. 강제 중이면 표시 값도 강제값이다(행 Value는 유효 값).
        return rows.Select(row => new Scene3DIoTagChip($"{row.SignalId}: {(row.Signal?.Value == true ? "ON" : "OFF")}{(row.Signal?.OverrideValue.HasValue == true ? " · FORCED" : string.Empty)}", row.Signal?.OverrideValue.HasValue == true)).ToList();
    }

    // Signals 구성이 바뀌면 캐시를 버리고 행 구독을 다시 건다. Clear는 이전 항목을 알려 주지 않으므로 구독 목록을 따로 들고 있다.
    private void OnSceneIoTagSignalsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_disposed) return;
        UnsubscribeSceneIoTagSignals();
        foreach (var signal in DigitalIo.Signals)
        {
            signal.PropertyChanged += OnSceneIoTagSignalChanged;
            _sceneIoTagSubscribed.Add(signal);
        }

        _sceneIoTagCache = null;
        BumpSceneIoTagRevision();
    }

    private void OnSceneIoTagSignalChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_disposed && e.PropertyName is nameof(DigitalIoSignalItemViewModel.Value) or nameof(DigitalIoSignalItemViewModel.OverrideValue)) BumpSceneIoTagRevision();
    }

    private void UnsubscribeSceneIoTagSignals()
    {
        foreach (var signal in _sceneIoTagSubscribed) signal.PropertyChanged -= OnSceneIoTagSignalChanged;
        _sceneIoTagSubscribed.Clear();
    }

    private void BumpSceneIoTagRevision()
    {
        void Raise() { if (!_disposed) SceneIoTagRevision++; }
        if (_uiDispatcher.CheckAccess()) Raise(); else _uiDispatcher.BeginInvoke(Raise);
    }

    public SceneSnapshotStore SceneSnapshotSource => EquipmentObservation.Snapshots
        ?? (IsDryRunPlaybackActive ? _recipeAuthoring!.Playback.PlaybackSnapshots : SceneSnapshots);
    private SimulationSnapshot PresentationSnapshot =>
        (IsDryRunPlaybackActive ? _recipeAuthoring!.Playback.PlaybackSnapshots.Latest : null)
        ?? SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot;
    public bool IsSceneEditable => IsDesignMode && !IsDryRunPlaybackActive && _manualEquipment?.IsManualControlAdmissionLocked != true && _sessionParticipants?.IsBusy != true;
    private bool _sessionParticipantsBusyShown;
    private bool CanAddStationUnit => IsStationUnitEditorOpen
        && IsSceneEditable
        && Navigation.IsEquipmentWorkspace
        && !IsBulkMoveEditorOpen
        && !_isApplyingProject
        && !_sessionCloseRequested
        && !_disposed
        && string.IsNullOrEmpty(StationUnitValidationText);
    public bool IsDryRunPlaybackActive => _recipeAuthoring is { Playback.IsActive: true };
    public bool AreSimulationObservationsCurrent => !_runtimeDefinitionDirty && !IsDryRunPlaybackActive;
    public string SimulationObservationUnavailableText => OpenVisionLanguageService.T(IsDryRunPlaybackActive ? "SimObservation.Playback" : "SimObservation.PendingDefinition");
    public DigitalIoCommissioningViewModel DigitalIo { get; }
    /// <summary>아래 도크 타이밍 차트(1-b, 진단 모듈). 모듈이 없으면 null이고 타이밍 탭 · 기록 단추 · [타이밍 보기]를 만들지 않는다.</summary>
    public OpenVisionLab.MachineStudio.Extensibility.IStudioTimingChart? TimingChart => _timingChart ??= CreateTimingChart();
    public bool HasTimingChart => TimingChart is not null;
    /// <summary>타이밍 차트 모듈이 올라왔는지(셸 인스턴스 없이 묻는 곳: 설정 행 · 실패 카드 단추).</summary>
    internal static bool TimingChartAvailable => OpenVisionLab.Machine.Extensibility.MachineModules.Current.GetAll<OpenVisionLab.MachineStudio.Extensibility.IStudioTimingChartContribution>().Count > 0;
    public System.Windows.FrameworkElement? TimingChartView => TimingChart?.View;

    /// <summary>속성 칸 모듈 자리(1-c1). 자리마다 처음 읽을 때 UI 스레드에서 한 번 만든다. 기여가 없으면 빈 목록이다.</summary>
    public IReadOnlyList<System.Windows.FrameworkElement> AxisMotionInspectorSections => InspectorSections(OpenVisionLab.MachineStudio.Extensibility.StudioInspectorPlacements.AxisMotion);
    public IReadOnlyList<System.Windows.FrameworkElement> AxisManualInspectorSections => InspectorSections(OpenVisionLab.MachineStudio.Extensibility.StudioInspectorPlacements.ManualAxis);
    public IReadOnlyList<System.Windows.FrameworkElement> AxisSinglePartInspectorSections => InspectorSections(OpenVisionLab.MachineStudio.Extensibility.StudioInspectorPlacements.SinglePartAxis);
    public IReadOnlyList<System.Windows.FrameworkElement> DeviceManualInspectorSections => InspectorSections(OpenVisionLab.MachineStudio.Extensibility.StudioInspectorPlacements.ManualDevices);
    public IReadOnlyList<System.Windows.FrameworkElement> DeviceSinglePartInspectorSections => InspectorSections(OpenVisionLab.MachineStudio.Extensibility.StudioInspectorPlacements.SinglePartDevices);

    /// <summary>
    /// 단일 부품 확인의 "이 부품은 수동 명령이 없습니다" 줄. 장치 편집기 판정에 더해, 시운전 모듈이 없어 장치 부분(실린더 · 컨베이어 · 센서 · 출력 · 투입 위치)이
    /// 비어 있을 때도 보인다(1-c2). 빈 패널 대신 셸의 기존 안내 줄을 쓴다.
    /// </summary>
    public bool ShowNoInspectorManualCommand => Layout.SelectedComponentEditor is { } editor && (editor.ShowNoManualCommand
        || DeviceSinglePartInspectorSections.Count == 0 && Layout.SelectedItem?.Component?.Kind is LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.Conveyor
            or LayoutComponentKind.DigitalSensor or LayoutComponentKind.DigitalIo or LayoutComponentKind.FeedPosition);
    /// <summary>티칭 표 행을 고르면 목표 칸을 채울 대상(축 이동 칸의 화면 모델). 모듈이 없으면 null.</summary>
    public object? AxisMotionInspectorTarget => _mainWpfInteractionHost.InspectorTarget(AxisMotionInspectorSections);
    /// <summary>"전체 장비" 속성의 모듈 칸과 결과 작업면 검증 기록 탭의 모듈 화면(1-c4).</summary>
    public IReadOnlyList<System.Windows.FrameworkElement> EquipmentOverviewSections => InspectorSections(OpenVisionLab.MachineStudio.Extensibility.StudioInspectorPlacements.EquipmentOverview);
    /// <summary>결과 작업면에서 검증 기록 탭을 골랐는지. 모듈의 [기록 보기]가 켠다.</summary>
    public bool IsValidationRecordsSelected { get => _isValidationRecordsSelected; set => SetProperty(ref _isValidationRecordsSelected, value); }
    private bool _isValidationRecordsSelected;
    public bool HasValidationRecords => HasInspectorSection(OpenVisionLab.MachineStudio.Extensibility.StudioInspectorPlacements.ValidationRecords);
    public System.Windows.FrameworkElement? ValidationRecordsView => InspectorSections(OpenVisionLab.MachineStudio.Extensibility.StudioInspectorPlacements.ValidationRecords).FirstOrDefault();

    // 화면을 만들지 않고 기여가 있는지만 본다. 속성 판정은 UI 스레드 밖에서도 불릴 수 있다.
    private static bool HasInspectorSection(string placementId) => OpenVisionLab.Machine.Extensibility.MachineModules.Current
        .GetAll<OpenVisionLab.MachineStudio.Extensibility.IStudioInspectorSectionContribution>().Any(item => string.Equals(item.PlacementId, placementId, StringComparison.Ordinal));

    private IReadOnlyList<System.Windows.FrameworkElement> InspectorSections(string placementId) =>
        _mainWpfInteractionHost.InspectorSections(placementId, _disposed ? null : StudioHost);

    private OpenVisionLab.MachineStudio.Extensibility.IStudioTimingChart? _timingChart;
    private bool _timingChartResolved;

    private OpenVisionLab.MachineStudio.Extensibility.IStudioTimingChart? CreateTimingChart()
    {
        if (_timingChartResolved || _disposed) return null;
        _timingChartResolved = true;
        return OpenVisionLab.Machine.Extensibility.MachineModules.Current.GetAll<OpenVisionLab.MachineStudio.Extensibility.IStudioTimingChartContribution>().FirstOrDefault()?.Create(StudioHost);
    }
    public DeviceStepMatrixViewModel DeviceStepMatrix { get; }
    public IFaultManager FaultManager { get; }
    public RuntimeDebuggerViewModel RuntimeDebugger { get; }
    private ICommand? _openRuntimeDebuggerCommand;
    public ICommand OpenRuntimeDebuggerCommand => _openRuntimeDebuggerCommand ??= CreateRelayCommand(
        _ => _mainWpfInteractionHost.OpenRuntimeDebugger(this),
        _ => !_disposed && !_sessionCloseRequested && RuntimeDebugger.IsEnabled);
    public RuntimeAlarmBandViewModel RuntimeAlarmBand { get; }
    /// <summary>외부 트리거 대기 띠(진단 모듈). 바인딩용이며 모듈이 없으면 null.</summary>
    public object? ExternalTriggerBand => _externalTriggerBand;
    private readonly IExternalTriggerBand? _externalTriggerBand;

    /// <summary>
    /// 자동 트리거 설정을 레시피 수정 1건(Ctrl+Z 한 번)으로 바꾼다. 실행 확인 창과 외부 트리거 대기 띠가 함께 쓴다.
    /// 편집 잠금이면 바꾸지 않고 이유를 알린 뒤 false.
    /// </summary>
    internal bool SetAutoTrigger(bool auto)
    {
        if (!IsSceneEditable || IsEditLockedByRun)
        {
            ShowToast(OpenVisionLanguageService.T("Shell.EditLockedToast"));
            return false;
        }

        var project = CurrentProject;
        var changed = _layoutAuthoring!.TryApplyDefinitionChange(() => project.Simulation.AutoTrigger = auto);
        if (changed) ShowToast(OpenVisionLanguageService.T(auto ? "R5ZD1.AutoOnToast" : "R5ZD1.ManualOnToast"));
        _externalTriggerBand?.Refresh();
        return changed;
    }
    public ReadOnlyObservableCollection<string> LogMessages { get; }
    public IReadOnlyList<SimulationOperationalDiagnostic> OperationalDiagnostics =>
        _runtimeObservabilityPresenter.OperationalDiagnostics;
    public IReadOnlyList<OpenVisionLanguageOption> LanguageOptions => Navigation.LanguageOptions;

    private static readonly IConditionScenarioPresentation InactiveScenario = new InactiveConditionScenarioPresentation();
    public IConditionScenarioPresentation ConditionScenario => RuntimeProjection.ConditionScenario
        ?? _conditionsModule?.DescribeScenario(null) ?? InactiveScenario;
    public IReadOnlyList<SimulationScenarioTargetOption> ConditionScenarioTargets
    {
        get
        {
            var snapshot = SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot;
            return snapshot.Axes
                .Select(axis => new SimulationScenarioTargetOption(axis.Id, axis.Name))
                .Concat(snapshot.LayoutComponents.Select(component =>
                    new SimulationScenarioTargetOption(component.Id, component.Name)))
                .DistinctBy(target => target.Id, StringComparer.Ordinal)
                .OrderBy(target => target.Id, StringComparer.Ordinal)
                .ToArray();
        }
    }
    public IReadOnlyList<SimulationScenarioTargetOption> ScheduledFaultTargets =>
        _conditionsModule?.GetScheduledFaultTargets(
            SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot, SimulationWorkspace) ?? [];
    public IReadOnlyList<SimulationScenarioTargetOption> RecoverySequences =>
        (SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot).Sequences
            .Select(sequence => new SimulationScenarioTargetOption(
                sequence.SequenceId,
                sequence.SequenceId))
            .OrderBy(sequence => sequence.Id, StringComparer.Ordinal)
            .ToArray();
    public string ConditionScenarioStateText => ConditionScenario.StateText;
    public string ConditionScenarioProgressText => ConditionScenario.ProgressText;
    public string ConditionScenarioHealthText => ConditionScenario.HealthText;
    public bool CanAbortSequence => _simulationSession.RunControl.CanAbortSequence();

    public bool IsRunStopEndingAlarm =>
        !_isModeTransitioning && !IsBatchRunning && !IsConditionBatchRunning
        && !CanAbortSequence && _simulationSession.RunControl.CanEndAlarmStop();
    public bool CanRetrySequence => _simulationSession.RunControl.CanRetrySequence();
    public bool IsBatchRunning => _runEvidence?.IsBatchRunning == true;
    public bool IsBatchCancellationRequested => _runEvidence?.IsBatchCancellationRequested == true;
    public bool IsScenarioConfigurationEnabled => _runEvidence?.IsScenarioConfigurationEnabled ?? !IsValidationBusy;
    public object? RunEvidence => _runEvidence;
    public object? ConditionBatch => _runTools?.ConditionBatch;
    public object? TaskTimer => _runTools?.TaskTimer;
    public object? IoTagCsv => _runTools?.IoTagCsv;
    public object? SupportDiagnostics => _runTools?.SupportDiagnostics;

    public OpenVisionLanguageOption SelectedLanguageOption
    {
        get => Navigation.SelectedLanguageOption;
        set => Navigation.SelectedLanguageOption = value;
    }

    public bool HasSelectedEquipment => Layout.SelectedItem?.Component is not null;
    public bool HasSelectedAxisStage => Layout.SelectedItem?.Component?.Kind is
        LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage;
    public bool HasSelectedManualEquipment => _manualEquipment.HasSelectedManualEquipment;
    public EquipmentStatusPresentation? SelectedEquipmentStatus => Layout.SelectedItem is null
        ? null
        : EquipmentStatusPresentation.Create(
            Layout.SelectedItem,
            PresentationSnapshot,
            CurrentProject);

    // 시뮬레이션 선택 장치 카드 상태 글: 정상 완료 뒤 켜지지도 고장 나지도 않은 장치는 "완료"(시안 49). 그 밖에는 자세한 상태 글 그대로.
    // 멈춘 컨베이어("정지")는 실행 전이면 시안 08처럼 "대기"로 적고, 속도 값 대신 OFF를 보인다.
    public string SelectedSimulationStateText => SelectedEquipmentStatus is { IsActive: false, IsFaulted: false } && IsSimulationTrailFinished
        ? OpenVisionLanguageService.T("Equipment.State.Completed")
        : SelectedEquipmentStatus is { IsActive: false, IsFaulted: false } stopped && stopped.StateText == OpenVisionLanguageService.T("Equipment.State.Stopped")
            ? OpenVisionLanguageService.T("Equipment.State.Idle")
            : SelectedEquipmentStatus?.StateText ?? string.Empty;
    public string SelectedSimulationSignalValueText => SelectedEquipmentStatus is { IsActive: false, IsFaulted: false } status && status.PrimaryValue.EndsWith(" mm/s", StringComparison.Ordinal)
        ? "OFF" : SelectedEquipmentStatus?.PrimaryValue ?? string.Empty;

    // 시뮬레이션 목록 카드 줄: 줄 객체는 장치 구성이 바뀔 때만 만들고, 틱에서는 값만 갱신한다.
    public System.Collections.ObjectModel.ObservableCollection<SimulationDeviceRow> SimulationDeviceRows { get; } = new();
    public string SelectedDeviceChannelCode => SimulationDeviceRows.FirstOrDefault(row => row.Item == Layout.SelectedItem)?.ChannelCode ?? string.Empty;
    public bool HasSelectedDeviceChannelCode => SelectedDeviceChannelCode.Length > 0;
    // 시안 "DO-00.run": 채널 코드 + 신호 ID의 마지막 마디. 신호 ID가 없는 장치(축 등)는 상태 문구를 쓴다.
    public string SelectedDeviceSignalLabel => HasSelectedDeviceChannelCode ? $"{SelectedDeviceChannelCode}.{SelectedSignalSuffix()}" : SelectedEquipmentStatus?.PrimaryLabel ?? string.Empty;

    private string SelectedSignalSuffix()
    {
        var item = Layout.SelectedItem;
        var entry = item is null ? null : IoChannelAddressing.Assign(CurrentProject).FirstOrDefault(e => e.Component.Id == item.Id);
        var id = entry is null ? null : IoChannelAddressing.SignalId(entry.Component, entry.Device);
        return id is { Length: > 0 } ? id[(id.LastIndexOf('.') + 1)..] : SelectedEquipmentStatus?.PrimaryLabel ?? string.Empty;
    }

    private void OnLayoutItemsChangedForDeviceRows(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(ShowLineFormPick));
        OnPropertyChanged(nameof(EquipmentPaletteCardGroups));
        OnPropertyChanged(nameof(SequenceNavigationItems)); OnPropertyChanged(nameof(SequencePipelineBadgeText)); RaiseSequenceCardsChanged();
        var items = Layout.Items.OrderBy(Layout.DefinitionOrder).ToList();
        for (var index = 0; index < items.Count; index++)
        {
            if (index < SimulationDeviceRows.Count && SimulationDeviceRows[index].Item == items[index])
            {
                continue;
            }

            var existing = -1;
            for (var scan = index + 1; scan < SimulationDeviceRows.Count && existing < 0; scan++)
            {
                existing = SimulationDeviceRows[scan].Item == items[index] ? scan : -1;
            }

            if (existing >= 0)
            {
                SimulationDeviceRows.Move(existing, index);
            }
            else
            {
                SimulationDeviceRows.Insert(index, new SimulationDeviceRow(items[index]));
            }
        }

        while (SimulationDeviceRows.Count > items.Count)
        {
            SimulationDeviceRows.RemoveAt(SimulationDeviceRows.Count - 1);
        }

        if (_simulationSession is not null)
        {
            RefreshSimulationDeviceRows(CurrentProject);
        }
    }

    private void OnLayoutSelectionChangedForDeviceRows(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Layout.SelectedItem))
        {
            if (!_isApplyingProject && Navigation.IsEquipmentWorkspace && !Navigation.IsSequenceWorkspace && !IsRunning)
                _selectionSynchronization.RememberEquipmentChoice();
            RaiseSelectedDeviceChanged();
            if (Navigation.IsSimulationDevicesOpen) _executionConditions?.Refresh();
        }
        else if (e.PropertyName == nameof(Layout.HasLockedSelection))
        {
            RaiseCanExecuteChanged(_openBulkMoveEditorCommand);
            RaiseCanExecuteChanged(_applyBulkMoveCommand);
        }
        else if (e.PropertyName == nameof(Layout.SelectedComponentEditor))
        {
            Layout.SelectedComponentEditor?.AttachTableNgRepick(TableNgRepickDisabledReason, TryRepickTableNg); // S1: 회전 테이블 속성의 [NG 배출 칸 다시 고르기]
        }
        else if (e.PropertyName is nameof(Layout.ActiveUnitId) or nameof(Layout.ActiveStationId))
        {
            SyncDeviceStepMatrixScope();
            if (Navigation.IsSimulationDevicesOpen) _executionConditions?.Refresh();
            SequenceEditor?.NotifyCycleDraftUnitContext();
        }
    }

    // 장치 × 스텝 표는 상단 범위 막대(전체 라인 · 스테이션 · 유닛) 선택을 따른다. 시안에는 표 위 범위 콤보가 없다.
    private void SyncDeviceStepMatrixScope()
    {
        if (Layout.ActiveUnitId is { } unitId) DeviceStepMatrix.SetScope(DeviceStepMatrixScope.Unit, unitId);
        else if (Layout.ActiveStationId is { } stationId) DeviceStepMatrix.SetScope(DeviceStepMatrixScope.Station, stationId);
        else DeviceStepMatrix.SetScope(DeviceStepMatrixScope.AllLines, null);
    }

    private void RefreshSimulationDeviceRows(MachineProjectDocument project)
    {
        var snapshot = PresentationSnapshot;
        // 사용자 결정 2026-12-05(D4 b): 목록 줄 코드는 장비 목록 · 속성 열과 같은 화면 태그(CV-01 · AX-01 …)다. 0부터 세는 채널 코드는 줄 도움말에만 남는다.
        var displayTagOf = Layout.SceneChannelCodeResolver;
        // 스냅샷마다 부르므로 채널 코드는 줄마다 따로 세지 않고 목록 전체를 한 번에 센다(값은 줄마다 센 것과 같다).
        var channelCodes = SimulationDeviceRows.Count == 0 ? null : SimulationDeviceRow.ResolveChannelCodes(project);
        var runCompleted = IsSimulationTrailFinished;
        foreach (var row in SimulationDeviceRows)
        {
            row.Update(snapshot, project, displayTagOf(row.Item), runCompleted, channelCodes);
        }

        RaiseSelectedDeviceChanged();
    }

    private void RaiseSelectedDeviceChanged()
    {
        OnPropertyChanged(nameof(SelectedDeviceChannelCode));
        OnPropertyChanged(nameof(HasSelectedDeviceChannelCode));
        OnPropertyChanged(nameof(SelectedDeviceSignalLabel));
        OnPropertyChanged(nameof(SelectedSimulationStateText));
        OnPropertyChanged(nameof(SelectedSimulationSignalValueText));
        RaiseSequenceCardsChanged();
    }

    public string ModeText => IsModeTransitioning
        ? ModeTransitionStatusText
        : IsDesignMode
        ? OpenVisionLanguageService.T("Shell.Design")
        : OpenVisionLanguageService.T("Shell.Run");
    public string ModeTransitionStatusText => _isModeTransitioning
        ? GetModeTransitionStatusText()
        : string.Empty;
    public string StateText => IsModeTransitioning ? ModeTransitionStatusText
        : IsRunning ? OpenVisionLanguageService.T("Shell.Running")
        : IsDesignMode ? OpenVisionLanguageService.T("Shell.Editing")
        : IsAlarmStopped ? OpenVisionLanguageService.T("Shell.State.AlarmStopped")
        : PresentationSnapshot.SequenceDebug.PauseReason switch
        {
            SequenceDebugPauseReason.SequenceCompleted => OpenVisionLanguageService.T("Equipment.State.Completed"),
            SequenceDebugPauseReason.SequenceFaulted => OpenVisionLanguageService.T("Equipment.State.Error"),
            SequenceDebugPauseReason.SequenceAborted => OpenVisionLanguageService.T("Equipment.State.Aborted"),
            SequenceDebugPauseReason.None when PresentationSnapshot.AutomaticRun.IsActive
                && PresentationSnapshot.Cameras.Any(camera => camera.State == VirtualCameraState.AwaitingExternalResult)
                => OpenVisionLanguageService.T("Equipment.State.AwaitingExternalResult"),
            _ => OpenVisionLanguageService.T(RuntimeDebugger.IsPausedForContinuation ? "Shell.Paused" : "Equipment.State.Ready")
        };
    public string SimulationEngineStateText => IsModeTransitioning ? ModeTransitionStatusText
        : IsDesignMode ? OpenVisionLanguageService.T("Shell.Editing")
        : IsRunning ? OpenVisionLanguageService.T("Shell.Running")
        // 알람으로 멈춘 실행은 "일시정지"가 아니라 정지 상태다. [정지] 또는 새 실행으로 끝낸다.
        : IsAlarmStopped ? OpenVisionLanguageService.T("Shell.State.AlarmStopped")
        : _simulationSession.Engine.CurrentSnapshot.SequenceDebug.PauseReason == SequenceDebugPauseReason.SequenceAborted
            ? OpenVisionLanguageService.T("Equipment.State.Aborted")
        : OpenVisionLanguageService.T(RuntimeProjection.ControlOwner == SimulationControlOwner.Definition && RuntimeProjection.TickIndex == 0
            ? "Equipment.State.Ready" : "Shell.Paused");
    public string? ActiveSimulationRunId => ((ISimulationRunRecordSource)_simulationSession.Engine).ActiveRunId;
    public bool HasActiveSimulationRun => ActiveSimulationRunId is not null;
    internal ActiveRunCaptureSnapshot? ReadSimulationActiveCaptures() => ((ISimulationRunRecordSource)_simulationSession.Engine).ActiveCaptures;
    // 뷰 3 시안 위 띠 · 아래 띠 표시용 읽기 전용 투영. "이번 실행" = 활성 실행, 없으면 이 세션에서 지금 레시피로 한 마지막 기록. 폴더에서 읽어 온 예전 이력은 쓰지 않는다.
    // 실행 전(이번 실행 · 시간 · 실행 중 모두 없음)이면 시안의 "실행 전 / 초기 상태" 문구를 쓴다.
    public bool HasSimulationRunValues => HasActiveSimulationRun || RunHistory.HasSessionRun;
    // 시안 R292: 레시피를 고쳐 끝난 실행 상태를 지운 뒤 아직 새 실행이 없는 동안만 참.
    public bool IsRecipeEditedAfterRun => _recipeEditedAfterRun && IsBeforeAnySimulationRun;
    public string RunStateEditedTooltipText => OpenVisionLanguageService.T("Shell.StateIdleEditedTooltip");
    private bool IsBeforeAnySimulationRun => !HasSimulationRunValues && RuntimeProjection.SimulationTime <= TimeSpan.Zero && !IsRunning;
    public bool HasSimulationRunRecords => !RunHistory.IsEmpty;
    // 실행이 스스로 정상 완료된 뒤(활성 실행 없음 · 이 세션 기록 있음)의 시안 문구. 실행 전 · 실행 중 · 정지는 기존 동작을 유지한다.
    private bool IsSimulationTrailFinished => !HasActiveSimulationRun && !IsRunning && RunHistory.HasSessionRun && RunHistory.SessionRunOutcomeText == OpenVisionLanguageService.T("RunHistory.Completed");
    public string SimulationTrailStateText => IsSimulationTrailFinished ? OpenVisionLanguageService.T("SimView.TrailEnd") : IsBeforeAnySimulationRun ? OpenVisionLanguageService.T("SimView.NotRun") : SimulationEngineStateText;
    public string SimulationTrailDoneText => IsSimulationTrailFinished ? " · " + OpenVisionLanguageService.T("SimView.TrailDone") : "";
    // 사이클 수의 원천은 엔진 스냅샷(RuntimeProjection.AutomaticRun.CompletedCycleCount). 0이면 숫자를 만들지 않고 비운다.
    public string SimulationTrailCycleText => IsSimulationTrailFinished && RuntimeProjection.AutomaticRun.CompletedCycleCount > 0
        ? string.Format(CultureInfo.CurrentCulture, "  " + OpenVisionLanguageService.T("SimView.TrailCycles"), RuntimeProjection.AutomaticRun.CompletedCycleCount) : "";
    public string SimulationSummaryValidationStateText => VerificationCases is { HasRunCase: true } cases ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ValidationPassed"), cases.PassedCount, cases.TotalCount) : OpenVisionLanguageService.T("SimView.NotRun");
    public string SimulationSummaryValidationCountText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ValidationCount"), VerificationCases?.TotalCount ?? 0);
    public string SimulationTrailUnitText => Navigation.IsSimulationOverviewWorkspace
        && Layout.ActiveUnitId is null && Layout.ActiveStationId is null
        && Layout.UnitOverviewItems is [var onlyUnit]
            ? onlyUnit.UnitName
            : Layout.SceneTitleText;
    // 기록은 실행이 끝나 정리될 때 생기므로, 활성 실행 번호는 이 세션 실행 수 + 1이다.
    // 실행 번호는 결과 화면 · 제품 번호와 같은 보관 기록 순번(진행 중은 보관 기록 수 + 1, RunHistoryViewModel.ActiveRunNumber).
    public string SimulationStripRunText => HasActiveSimulationRun ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.RunNo"), RunHistory.ActiveRunNumber)
        : RunHistory.HasSessionRun ? RunHistory.SessionRunStripText : OpenVisionLanguageService.T("SimView.NoRun");

    /// <summary>
    /// 장면 제품 이름표의 실행 번호(R〈실행 번호〉-WP〈순번〉, 시각 QA S-03). 유닛 자리 카드와 같은 규칙(EquipmentUnitSlotItem.ProductRunNumber):
    /// 실행 중이면 진행 중 번호, 끝난 뒤에는 이번 세션 마지막 실행 번호, 모르면 null("WP001"만 보임). 실행 시작 · 끝과 세션 실행이 바뀔 때 RaiseSimulationBandChanged가 알린다.
    /// </summary>
    public int? SceneProductRunNumber => RunHistory is { } history
        ? EquipmentUnitSlotItem.ProductRunNumber(HasActiveSimulationRun, history.ActiveRunNumber, history.SessionRunNumberText) : null;
    public string SimulationStripSecondsText => string.Format(CultureInfo.CurrentCulture, "{0:F2} s", RuntimeProjection.SimulationTime.TotalSeconds);
    private string SimulationStripBaseStateText => IsBeforeAnySimulationRun ? OpenVisionLanguageService.T("SimView.InitialState")
        : HasActiveSimulationRun ? (!IsRunning && _runOutcomeText.Length > 0 ? _runOutcomeText : SimulationEngineStateText)
        : RunHistory.HasSessionRun ? RunHistory.SessionRunStateText : SimulationEngineStateText;
    // 아래 실행 줄: 검증 목표 미달이면 무엇이 미달인지(유닛 · 목표 · 이유, 결과 창 요약 시안 r496GoalWhy와 같은 문장)를 상태 글 뒤에 붙인다.
    // 두 실행 줄(SceneDocumentView · ExperimentWorkspaceView)의 도움말(ToolTip)도 이 값이라 전체 문구를 보인다. 말줄임은 뷰 배치가 맡는다.
    public string SimulationStripStateText => IsSimulationGoalWarning ? SimulationStripBaseStateText + SessionRunGoalWhyText() : SimulationStripBaseStateText;
    private string SessionRunGoalWhyText() => RunHistory.LatestSessionRunId is { } id && RunHistory.Runs.FirstOrDefault(run => run.Record.Id == id)?.Record is { } record
        ? ProcessGoalDisplay.Build(record, CurrentProject).WhyLine : string.Empty;
    // R5G1: 앱 막대 실행 상태 글자가 검증 목표 미달 문구일 때 경고 색을 켠다(SimulationStripStateText와 같은 조건).
    public bool IsSimulationGoalWarning => !IsBeforeAnySimulationRun && !HasActiveSimulationRun && RunHistory.HasSessionRun && RunHistory.SessionRunStateText != RunHistory.SessionRunOutcomeText;
    // 실행 요약 카드 "실행" 칸: 첫 실행 전에는 "실행 전", 이후에는 띠 상태 글을 쓴다. 칸이 좁아 미달 이유는 붙이지 않는다.
    public string SimulationSummaryStateText => IsBeforeAnySimulationRun ? OpenVisionLanguageService.T("SimView.NotRun") : SimulationStripBaseStateText;
    // 역할 실습 R1(웨이퍼, 2026-12-06) D7: 끝난 실행의 요약 칸이 엔진 시계(완료 뒤 감시 루프가 멈출 때까지 20~70 ms 더 감)를 읽어
    // 같은 실행이 요약 "6.35 s · #3", 상태 줄 "마지막 실행 #3 · 6.28 s"로 달랐다. 끝난 실행은 상태 줄과 같은 실행 기록의 걸린 시간을 쓴다.
    public string SimulationSummarySecondsText => !HasSimulationRunValues ? SimulationStripSecondsText
        : string.Format(CultureInfo.CurrentCulture, "{0} · {1}",
            !HasActiveSimulationRun && !IsRunning && RunHistory.HasSessionRun && RunHistory.Runs.FirstOrDefault() is { } lastRun
                ? string.Format(CultureInfo.CurrentCulture, "{0:F2} s", lastRun.Record.EndedSimulationSeconds - lastRun.Record.StartedSimulationSeconds)
                : SimulationStripSecondsText,
            HasActiveSimulationRun ? "#" + RunHistory.ActiveRunNumber.ToString(CultureInfo.CurrentCulture) : RunHistory.SessionRunNumberText);
    // 활성 실행은 EquipmentVerdictStatusText와 같은 원천(엔진 스냅샷의 나간 제품 판정), 끝난 실행은 기록의 제품 판정.
    public string SimulationSummaryProductText
    {
        get
        {
            if (!HasActiveSimulationRun) return RunHistory.HasSessionRun ? RunHistory.SessionRunProductText : OpenVisionLanguageService.T("SimView.NoRun");
            return LiveProductText(_simulationSession.Engine.CurrentSnapshot, includeProductLabel: true);
        }
    }
    // 시안 v21: 실행도 이번 세션 기록도 없으면 결과 칸은 "—"다(바로 앞 칸 "현재 실행 없음"을 되풀이하지 않는다).
    public string SimulationStripResultText => !HasActiveSimulationRun && !RunHistory.HasSessionRun ? "—" : SimulationSummaryProductText;
    // 시안 v22: 끝난 실행에 미검 · 과검이 있으면 결과 글자(요약 카드 · 실행 줄 · 실험 화면 줄)를 경고색으로 바꾸고 도움말로 결과 창을 가리킨다.
    public bool IsSimulationTruthWarning => !HasActiveSimulationRun && RunHistory.HasSessionRunTruthMismatch;
    public string SimulationTruthWarningTooltipText => OpenVisionLanguageService.T("SimView.TruthMismatchTip");
    // 촬영 수는 엔진(ActiveCaptures)에 있어도 검사 수의 실시간 원천이 없어, 활성 실행 중에는 "이번 실행"으로 둔다.
    public string SimulationSummaryCountsText => !HasActiveSimulationRun && RunHistory.HasSessionRun ? RunHistory.SessionRunCountsText : OpenVisionLanguageService.T("SimView.ThisRun");
    // 진행 카드(B9) 투영: 관찰 중인 유닛(없으면 전체)의 시퀀스 스텝을 번호 칩으로, 현재 스텝은 실행 관찰값에서 찾는다.
    // 지나간 스텝(✓ · "m개 지나감")은 엔진의 SequenceStepTransition 이벤트를 _passedSteps가 센다. 표현 한계: 틱이 줄어들면 새 실행으로 본다.
    public sealed record SimulationProgressChip(string NumberText, string Name, bool IsCurrent, bool IsPassed = false, string ToolTipText = "", string StopKind = "")
    {
        public string SequenceId { get; init; } = string.Empty;
        public string StepId { get; init; } = string.Empty;
    }
    // 현재 스텝에서 멈춘 이유: "alarm"(알람으로 멈춤) · "stop"(사용자 정지 등) · ""(실행 중 · 실행 전 · 정상 완료). StateText와 같은 원천을 쓴다.
    private string GetSimulationProgressStopKind()
    {
        if (IsRunning || IsDesignMode || IsBeforeAnySimulationRun) return "";
        var reason = PresentationSnapshot.SequenceDebug.PauseReason;
        if (reason == SequenceDebugPauseReason.SequenceFaulted) return "alarm";
        if (reason == SequenceDebugPauseReason.SequenceCompleted) return "";
        return reason == SequenceDebugPauseReason.SequenceAborted || RuntimeDebugger.IsPausedForContinuation
            || (HasActiveSimulationRun && reason == SequenceDebugPauseReason.None) ? "stop" : "";
    }
    // RaiseSimulationBandChanged가 알림을 보내는 동안에만 쓰는 진행 목록. 알림을 받는 바인딩은 읽기만 하므로 그 사이 입력이 바뀌지 않는다.
    private bool _simulationProgressMemoActive;
    private (List<SimulationProgressChip> Chips, int Total, int Passed, int Current, string StopKind, int Anchor, bool Completed)? _simulationProgressMemo;
    private (List<SimulationProgressChip> Chips, int Total, int Passed, int Current, string StopKind, int Anchor, bool Completed) BuildSimulationProgress()
    {
        if (!_simulationProgressMemoActive) return ComputeSimulationProgress();
        return _simulationProgressMemo ??= ComputeSimulationProgress();
    }
    private (List<SimulationProgressChip> Chips, int Total, int Passed, int Current, string StopKind, int Anchor, bool Completed) ComputeSimulationProgress()
    {
        string? unitId = Layout.ActiveUnitId;
        var entries = CurrentProject.Sequences.Where(sequence => unitId is null || sequence.UnitId == unitId)
            .SelectMany(sequence => sequence.Steps.Where(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)).Select(step => (SequenceId: sequence.Id, Step: step))).ToList();
        var observed = RuntimeDebugger.SequenceObservations.Where(row => row.StepId is not null).ToList();
        bool completed = IsSimulationTrailFinished || (!HasActiveSimulationRun
            && PresentationSnapshot.SequenceDebug.PauseReason == SequenceDebugPauseReason.SequenceCompleted);
        int current = completed ? -1
            : entries.FindIndex(entry => observed.Any(row => row.SequenceId == entry.SequenceId && row.StepId == entry.Step.Id));
        // 현재 스텝이 없으면(정상 완료 뒤) 마지막으로 지나간 스텝을 창의 기준으로 잡는다.
        int anchor = current;
        var passage = _passedSteps.Snapshot();
        var passedSteps = passage.ToHashSet();
        if (current < 0)
        {
            for (int index = passage.Count - 1; index >= 0 && anchor < 0; index--)
            {
                var passedStep = passage[index];
                anchor = entries.FindIndex(entry => entry.SequenceId == passedStep.SequenceId && entry.Step.Id == passedStep.StepId);
            }
        }
        var chips = new List<SimulationProgressChip>(entries.Count);
        int passed = 0;
        string stopKind = current >= 0 ? GetSimulationProgressStopKind() : "";
        for (int i = 0; i < entries.Count; i++)
        {
            string name = string.IsNullOrWhiteSpace(entries[i].Step.Name) ? entries[i].Step.Id : entries[i].Step.Name;
            bool isPassed = passedSteps.Contains((entries[i].SequenceId, entries[i].Step.Id));
            if (isPassed) passed++;
            string toolTip = isPassed || i == current || passedSteps.Count == 0 ? name : OpenVisionLanguageService.T("SimView.ProgressNotPassed");
            chips.Add(new SimulationProgressChip((i + 1).ToString("00", CultureInfo.InvariantCulture), name, i == current, isPassed, toolTip, i == current ? stopKind : "")
            {
                SequenceId = entries[i].SequenceId,
                StepId = entries[i].Step.Id
            });
        }
        return (chips, entries.Count, passed, current, stopKind, anchor, completed);
    }
    public string SimulationProgressTitleText
    {
        get
        {
            var title = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ProgressTitle"), SimulationTrailUnitText);
            if (IsBeforeAnySimulationRun) return title;

            var units = PresentationSnapshot.Sequences
                .Where(sequence => sequence.UnitId is not null)
                .GroupBy(sequence => sequence.UnitId)
                .ToArray();
            if (units.Length < 2) return title;

            int completed = units.Count(unit => unit.All(sequence => sequence.Status == SequenceExecutionStatus.Completed));
            return title + " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ProgressUnitCompletion"), units.Length, completed);
        }
    }
    public string SimulationProgressStatusText
    {
        get
        {
            var progress = BuildSimulationProgress();
            int total = progress.Total;
            if (progress.Current >= 0 && progress.StopKind == "alarm")
                return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ProgressAlarm"), progress.Current + 1, total);
            if (progress.Current >= 0 && progress.StopKind == "stop")
                return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ProgressStopped"), progress.Current + 1, total);
            string key = IsBeforeAnySimulationRun ? "SimView.ProgressWaiting" : "SimView.ProgressDone";
            if (!IsBeforeAnySimulationRun && (IsRunning || HasActiveSimulationRun))
                return progress.Current >= 0
                    ? string.Format(CultureInfo.CurrentCulture, "{0} / {1}", progress.Current + 1, total)
                    : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ProgressRunning"), SimulationEngineStateText, total);
            if (!IsBeforeAnySimulationRun && progress.Passed > 0)
                return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ProgressDonePassed"), total, progress.Passed);
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), total);
        }
    }
    // 진행 목록의 컨테이너는 유지하고 바뀐 행만 교체한다. 한 스텝의 진행으로 전체 단계의 바인딩을 다시 만들지 않는다.
    public IReadOnlyList<SimulationProgressChip> SimulationProgressChips
    {
        get
        {
            var chips = BuildSimulationProgress().Chips;
            if (chips.Count != _simulationProgressChips.Count
                || chips.Where((chip, index) => chip.SequenceId != _simulationProgressChips[index].SequenceId || chip.StepId != _simulationProgressChips[index].StepId).Any())
            {
                _simulationProgressChips.Clear();
                foreach (var chip in chips) _simulationProgressChips.Add(chip);
            }
            else
            {
                for (int index = 0; index < chips.Count; index++)
                    if (!Equals(chips[index], _simulationProgressChips[index])) _simulationProgressChips[index] = chips[index];
            }
            return _simulationProgressChips;
        }
    }
    private readonly ObservableCollection<SimulationProgressChip> _simulationProgressChips = [];
    // 사용자 결정 2026-12-05(D1 b): 진행 카드 현재 스텝 줄 아래 대기 한 줄. 현재 칩과 같은 시퀀스 · 스텝의 관찰 행이 만든 WaitText를 그대로 쓴다
    // (계산은 SimulationSequenceObservation 한 곳). 현재 스텝이 없거나 기다리는 스텝이 아니면 빈 글이라 줄이 접힌다.
    // 진행 카드의 줄마다 이 값을 바인딩하므로 읽을 때마다 진행 목록을 다시 만들지 않는다. RaiseSimulationBandChanged가 값을 비우고(null) 알리면 처음 읽을 때 한 번 계산한다.
    private string? _simulationProgressWaitText;
    public string SimulationProgressWaitText => _simulationProgressWaitText ??= ComputeSimulationProgressWaitText();
    private string ComputeSimulationProgressWaitText()
    {
        var current = BuildSimulationProgress().Chips.FirstOrDefault(chip => chip.IsCurrent);
        return current is null ? string.Empty
            : RuntimeDebugger.SequenceObservations.FirstOrDefault(row => row.SequenceId == current.SequenceId && row.StepId == current.StepId)?.WaitText ?? string.Empty;
    }
    // 사용자 결정 2026-12-05: 아래 단계 목록 칸은 스텝마다 상자를 그리지 않고 진행 막대 하나와 글 줄 하나다(SimulationStepStripView).
    // 진행 카드와 같은 원천(진행 목록 · 머리 상태 글)으로 만들고, RaiseSimulationBandChanged가 다른 진행 값과 함께 알린다.
    // 줄 값(SimulationStepProgressLine)은 알림을 내지 않는 레코드라 Tone · Text · Value 바인딩이 이 속성 알림마다 다시 연결된다.
    // 내용이 같으면 같은 객체를 돌려주고, RaiseSimulationBandChanged는 값이 바뀐 때만 이 이름을 알린다.
    public SimulationStepProgressLine SimulationStepProgress
    {
        get
        {
            var progress = BuildSimulationProgress();
            var line = SimulationStepProgressLine.Build(SimulationProgressStatusText, progress.Chips, progress.Current, progress.Passed,
                progress.StopKind, IsBeforeAnySimulationRun, progress.Completed);
            if (!line.Equals(_simulationStepProgress)) _simulationStepProgress = line;
            return _simulationStepProgress;
        }
    }
    private SimulationStepProgressLine? _simulationStepProgress;
    internal (IReadOnlyList<SimulationProgressChip> Chips, int Anchor) GetSimulationProgressTrack()
    {
        var progress = BuildSimulationProgress();
        return (SimulationProgressChips, progress.Anchor);
    }
    private void RaiseActiveSimulationRunChanged()
    {
        OnPropertyChanged(nameof(ActiveSimulationRunId));
        OnPropertyChanged(nameof(HasActiveSimulationRun));
        RaiseSimulationBandChanged();
    }

    private void RaiseSimulationBandChanged()
    {
        // 생성자 안에서 실행 기록 첫 읽기(RunHistory.LoadProject → Runs.Clear → OnRunCaptureCatalogChanged)가 여기로 온다. 알릴 값을 읽으면(재생 할당 정리 뒤)
        // 아직 만들지 않은 런타임 투영을 읽어 NullReferenceException이 났다(시작 로그 "Unobserved task exception", 2026-12-06). 그때는 묶인 화면도 없으므로 건너뛰고,
        // 알린 값 기록은 비워 둔 채(Unset) 두어 다음 호출이 모든 이름을 알리게 한다.
        if (_runtimeProjectionCoordinator is null) return;
        _simulationProgressWaitText = null;
        // 진행 칩 · 상태 글 · 대기 줄 · 아래 단계 줄이 모두 같은 진행 목록을 다시 만든다. 이 알림들을 보내는 동안에는 진행 목록을 한 번만 만들어 다시 쓴다.
        _simulationProgressMemo = null;
        _simulationProgressMemoActive = true;
        var raising = _raisingSimulationBandName;
        try
        {
            // 2026-12-06 재생 할당 측정: 실행 중 스냅샷마다 이 28개 이름을 모두 알려, 묶인 글 · 목록 바인딩이 같은 값을 매번 다시 읽고 옮겼다.
            // 마지막으로 알린 값과 같은 이름은 알리지 않는다. 목록 밖에서 같은 이름을 직접 알리면(언어 · 편집 경로) 그 이름 기록을 지워 다음에 반드시 알린다.
            for (int index = 0; index < SimulationBandProperties.Length; index++)
            {
                var (name, read) = SimulationBandProperties[index];
                var value = read(this);
                var notified = _notifiedSimulationBandValues[index];
                // 진행 칩 · 요약 개수 글은 코드 쪽 처리기(SimulationOverlayCardsView.UpdateProgress, SimulationRecentCaptureViewModel.Refresh)가
                // 알림마다 실행 세대 · 유닛 · 실행 여부 같은 다른 값도 함께 확인하므로 예전처럼 늘 알린다.
                bool always = name is nameof(SimulationProgressChips) or nameof(SimulationSummaryCountsText);
                if (!always && !ReferenceEquals(notified, SimulationBandValueUnset) && (ReferenceEquals(notified, value) || Equals(notified, value))) continue;
                _notifiedSimulationBandValues[index] = value;
                _raisingSimulationBandName = name;
                OnPropertyChanged(name);
            }
        }
        finally
        {
            _raisingSimulationBandName = raising;
            _simulationProgressMemoActive = false;
            _simulationProgressMemo = null;
        }
    }

    private void ForgetDirectlyNotifiedSimulationBandValue(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not { Length: > 0 } name)
        {
            Array.Fill(_notifiedSimulationBandValues, SimulationBandValueUnset);
            _notifiedRuntimeStatusValues.Clear();
            return;
        }
        if (!ReferenceEquals(name, _raisingRuntimeStatusName)) _notifiedRuntimeStatusValues.Remove(name);
        if (ReferenceEquals(name, _raisingSimulationBandName)) return;
        if (SimulationBandIndex.TryGetValue(name, out var index)) _notifiedSimulationBandValues[index] = SimulationBandValueUnset;
    }

    private static readonly (string Name, Func<MainViewModel, object?> Read)[] SimulationBandProperties =
    [
        (nameof(IsSimulationGoalWarning), vm => vm.IsSimulationGoalWarning), (nameof(IsSimulationTruthWarning), vm => vm.IsSimulationTruthWarning),
        (nameof(SimulationProgressTitleText), vm => vm.SimulationProgressTitleText), (nameof(SimulationProgressStatusText), vm => vm.SimulationProgressStatusText),
        (nameof(SimulationProgressChips), vm => vm.SimulationProgressChips), (nameof(SimulationProgressWaitText), vm => vm.SimulationProgressWaitText),
        (nameof(SimulationStepProgress), vm => vm.SimulationStepProgress), (nameof(HasSimulationRunRecords), vm => vm.HasSimulationRunRecords),
        (nameof(SimulationTrailStateText), vm => vm.SimulationTrailStateText), (nameof(SimulationTrailDoneText), vm => vm.SimulationTrailDoneText),
        (nameof(SimulationTrailCycleText), vm => vm.SimulationTrailCycleText), (nameof(SimulationSummaryValidationCountText), vm => vm.SimulationSummaryValidationCountText),
        (nameof(SimulationSummaryValidationStateText), vm => vm.SimulationSummaryValidationStateText), (nameof(SimulationTrailUnitText), vm => vm.SimulationTrailUnitText),
        (nameof(SimulationStripRunText), vm => vm.SimulationStripRunText), (nameof(SimulationStripSecondsText), vm => vm.SimulationStripSecondsText),
        (nameof(SimulationStripStateText), vm => vm.SimulationStripStateText), (nameof(SimulationSummaryStateText), vm => vm.SimulationSummaryStateText),
        (nameof(SimulationStripResultText), vm => vm.SimulationStripResultText), (nameof(HasSimulationRunValues), vm => vm.HasSimulationRunValues),
        (nameof(SimulationSummarySecondsText), vm => vm.SimulationSummarySecondsText), (nameof(SimulationSummaryProductText), vm => vm.SimulationSummaryProductText),
        (nameof(SimulationSummaryCountsText), vm => vm.SimulationSummaryCountsText), (nameof(ShellRunTimeStatusText), vm => vm.ShellRunTimeStatusText),
        (nameof(RunStateCaptionText), vm => vm.RunStateCaptionText), (nameof(RunForcedCaptionText), vm => vm.RunForcedCaptionText),
        (nameof(HasRunForcedCaption), vm => vm.HasRunForcedCaption), (nameof(SceneProductRunNumber), vm => vm.SceneProductRunNumber),
    ];
    private static readonly Dictionary<string, int> SimulationBandIndex = SimulationBandProperties
        .Select((property, index) => (property.Name, index)).ToDictionary(pair => pair.Name, pair => pair.index, StringComparer.Ordinal);
    private static readonly object SimulationBandValueUnset = new();
    private readonly object?[] _notifiedSimulationBandValues = Enumerable.Repeat(SimulationBandValueUnset, SimulationBandProperties.Length).ToArray();
    private string? _raisingSimulationBandName;
    // RunHistoryViewModel은 세션 실행이 바뀔 때 UI 스레드(dispatch)에서 알린다. NotifySessionRun이 5개를 한꺼번에 알리므로 하나만 받는다.
    private void OnRunHistorySessionRunChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_disposed && e.PropertyName is nameof(RunHistoryViewModel.Selected) or nameof(RunHistoryViewModel.SessionRunNumberText))
            DeviceStepMatrix.ApplyArchive(RunHistory.Selected?.Record ?? RunHistory.Runs.FirstOrDefault()?.Record);
        if (!_disposed && e.PropertyName == nameof(RunHistoryViewModel.SessionRunNumberText))
        {
            RaiseSimulationBandChanged();
            RefreshSimulationDeviceRows(CurrentProject);
            OnPropertyChanged(nameof(IsRecipeEditedAfterRun));
            OnPropertyChanged(nameof(ResultsButtonTooltipText));
            InspectionLink?.Refresh(Extensibility.StudioInspectionRefresh.RunHistory);
        }
    }
    // 실행 기록 ID(GUID) 대신 화면 공통 실행 번호 "실행 #N"(진행 중 = 보관 기록 수 + 1)을 쓴다. 기록 ID는 결과 화면 도움말에만 남는다.
    public string CurrentRunStatusText => ((ISimulationRunRecordSource)_simulationSession.Engine).ActiveRunId is not null
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Bottom.Run"), RunHistory.ActiveRunNumber, ResponseWaitCaption ?? SimulationEngineStateText)
        : SimulationEngineStateText;
    // R5H2: 외부 검사 응답을 기다리는 동안 앱 막대 · 작업 막대 상태 글자를 "응답 대기 n s / 제한 m s"로 바꾼다. 이미지 생성 대기에는 쓰지 않는다.
    private Extensibility.StudioResponseWait? _waitSnapshot;
    private bool _hasWaitSnapshot;
    // 틱마다 한 번 계산한 값을 알림 동안 재사용한다(바인딩이 세 속성에서 읽어도 계산은 1번).
    private Extensibility.StudioResponseWait? CurrentWait() => _hasWaitSnapshot ? _waitSnapshot : InspectionLink?.CurrentWait;
    private string? ResponseWaitCaption => CurrentWait() is { } wait ? wait.Caption : null;
    public string? ResponseWaitTooltipText => CurrentWait() is { } wait ? wait.Tooltip : null;
    private System.Windows.Threading.DispatcherTimer? _responseWaitTimer;

    // 대기 중에만 0.5 s 타이머를 돌리고, 대기가 끝나면 멈추면서 원래 글자로 되돌린다.
    private void UpdateResponseWaitTimer() => UpdateResponseWaitTimer(InspectionLink?.CurrentWait);

    private void UpdateResponseWaitTimer(Extensibility.StudioResponseWait? wait)
    {
        if (_disposed) return;
        if (wait is not null)
        {
            if (_responseWaitTimer is null)
            {
                _responseWaitTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _responseWaitTimer.Tick += (_, _) => { var tick = InspectionLink?.CurrentWait; RaiseResponseWaitTextChanged(tick); UpdateResponseWaitTimer(tick); };
            }
            if (!_responseWaitTimer.IsEnabled) _responseWaitTimer.Start();
        }
        else if (_responseWaitTimer is { IsEnabled: true })
        {
            _responseWaitTimer.Stop();
            RaiseResponseWaitTextChanged(null);
        }
    }

    private void RaiseResponseWaitTextChanged(Extensibility.StudioResponseWait? wait)
    {
        _waitSnapshot = wait; _hasWaitSnapshot = true;
        try
        {
            OnPropertyChanged(nameof(RunStateCaptionText));
            OnPropertyChanged(nameof(CurrentRunStatusText));
            OnPropertyChanged(nameof(ResponseWaitTooltipText));
        }
        finally { _hasWaitSnapshot = false; }
    }
    public bool HasBottomReadinessAlert => Readiness is { IsReadinessStale: true } or { ReadinessPassed: false };
    public int BottomAlarmCount => RuntimeDebugger.Alarms.Count + (HasBottomReadinessAlert ? 1 : 0);
    // 시안 T6: 실행 기록이 없고 실행 중이 아니면(편집 · 준비 포함) "대기". 그 밖의 상태는 기존 동작.
    public string RunStateCaptionText => ResponseWaitCaption ?? RunStateBaseText;
    private string RunStateBaseText => IsBeforeAnySimulationRun && !IsModeTransitioning && _runOutcomeText.Length == 0 && (IsDesignMode || SimulationEngineStateText == OpenVisionLanguageService.T("Equipment.State.Ready"))
        ? OpenVisionLanguageService.T(_recipeEditedAfterRun ? "Shell.StateIdleEdited" : "Shell.StateIdle")
        // 실행 뒤 장비 배치에서 편집으로 돌아왔어도 끝난 실행이 화면에 남은 동안은 그 결과("정상 완료" 등)를 그대로 보인다(시안: 실행 상태는 첫 편집 때 지워짐).
        : IsDesignMode && !IsModeTransitioning && !IsFinishedRunKeptForEditing
        ? OpenVisionLanguageService.T("R24.Editing")
        : !IsRunning && _runOutcomeText.Length > 0 ? _runOutcomeText : SimulationEngineStateText;
    // 시안 spec5:1417 · 1608: 강제값(DI Force)이 걸려 있으면 실행 상태 글자 뒤에 붙는 " · 강제 n". 건수는 라이브 I/O 표와 같은 값(실행 중 = 엔진 값, 대기 중 = 다음 실행에 적용할 보관값).
    private int ForcedSignalCount => DigitalIo.ForcedCount;
    public bool HasRunForcedCaption => ForcedSignalCount > 0;
    public string RunForcedCaptionText => ForcedSignalCount is > 0 and var n ? " " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RunForcedCaption"), n) : string.Empty;
    public string RunTargetSummaryText
    {
        get
        {
            var manual = (IsRunMode && !_runtimeDefinitionDirty && RuntimeProjection.ControlOwner == SimulationControlOwner.Manual)
                || !CurrentProject.Sequences.Any(sequence => sequence.Id == ActiveSequenceId);
            var scope = OpenVisionLanguageService.T(manual ? "R24.ManualRunScope" : "R24.WholeEquipment");
            var feed = !CurrentProject.MaterialFlow.Enabled ? OpenVisionLanguageService.T("R24.NoFeed")
                : CurrentProject.MaterialFlow.TotalFeedCount is { } count
                    ? RunStartFeedLines.FeedCount(count)
                    : OpenVisionLanguageService.T("R24.UnlimitedFeed");
            // Named R24 deviation conditions have no product configuration owner yet; fault-scenario IDs are a separate role.
            var condition = OpenVisionLanguageService.T("R24.ConditionNotSet");
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.RunSummary"), scope, feed, condition);
        }
    }
    public string RunTargetText
    {
        get
        {
            if (IsRunMode && !_runtimeDefinitionDirty && RuntimeProjection.ControlOwner == SimulationControlOwner.Manual)
                return OpenVisionLanguageService.T("Shell.ManualRunTarget");

            var sequence = CurrentProject.Sequences.FirstOrDefault(candidate => candidate.Id == ActiveSequenceId);
            if (sequence is null) return OpenVisionLanguageService.T("Shell.ManualRunTarget");
            // 실행 시작 창 대상 행에 그대로 보이므로 시퀀스 Id(내부 키)는 넣지 않는다(2026-12-03 내부 식별자 노출 금지).
            var target = sequence.Name;
            var automatic = CurrentProject.Simulation.AutomaticRun;
            var repeat = automatic?.Repeat == true
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RepeatRunTarget"), automatic.RepeatDelayMilliseconds)
                : OpenVisionLanguageService.T("Shell.SingleRunTarget");
            if (sequence.UnitId is not null)
            {
                var units = CurrentProject.Stations.SelectMany(station => station.Units)
                    .Where(unit => CurrentProject.Sequences.Any(candidate => candidate.UnitId == unit.Id)).ToArray();
                target = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.UnitSequencesRunTarget"), units.Length);
                var counts = units.Select(unit => unit.RepeatCount).Distinct().ToArray();
                var unitRepeat = counts.Length == 1
                    ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.UnitRepeatRunTarget"), counts[0])
                    : OpenVisionLanguageService.T("Shell.MixedUnitRepeatRunTarget");
                repeat = CurrentProject.MaterialFlow.Enabled && CurrentProject.MaterialFlow.TotalFeedCount is { } total
                    ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.TotalSupplyRunTarget"), total)
                    : unitRepeat + " · " + repeat;
            }
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RunTarget"), target, repeat);
        }
    }
    public string LeftPanelHeaderText => OpenVisionLanguageService.T("Shell.Project");
    public string RightPanelHeaderText => IsEquipmentSinglePartCheckOpen
        ? OpenVisionLanguageService.T("Equipment.SinglePartCheck")
        : IsRunMode
        ? OpenVisionLanguageService.T("Shell.Runtime")
        : OpenVisionLanguageService.T("Shell.Properties");
    public string ProjectStatusText => string.Format(
        System.Globalization.CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T(HasUnsavedChanges
            ? "Shell.ProjectStatusUnsaved"
            : "Shell.ProjectStatus"),
        ProjectDisplayName);
    public bool HasSavedProjectFile => !string.IsNullOrWhiteSpace(CurrentProjectPath);
    private bool _hasProjectSaveFailure;

    /// <summary>마지막 저장 시도가 실패했으면 True(제목 줄 저장 칩이 "저장 실패"를 bad 색으로 보인다). 저장에 성공하거나 다른 레시피 · 새 레시피 · 예제를 열면 False로 돌아간다.</summary>
    public bool HasProjectSaveFailure
    {
        get => _hasProjectSaveFailure;
        private set => SetProperty(ref _hasProjectSaveFailure, value);
    }

    public string ProjectSaveStateText => OpenVisionLanguageService.T(string.IsNullOrWhiteSpace(CurrentProjectPath)
        ? "Shell.SaveStateNotSaved"
        : HasUnsavedChanges ? "Shell.SaveStateAppliedUnsaved" : "Shell.SaveStateSaved");
    public string ProjectRevisionText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.ProjectRevision"), _projectLifecycle.DisplayRevision);
    public string SimulationSpeedText
    {
        get => $"×{_simulationSession.Engine.CurrentSnapshot.TimeScale:0.##}";
        set
        {
            if (string.IsNullOrEmpty(value) || value == SimulationSpeedText) return;
            string multiplier = value.TrimStart('×');
            if (SetSimulationSpeedCommand.CanExecute(multiplier)) SetSimulationSpeedCommand.Execute(multiplier);
            else _ = _mainWpfInteractionHost.DispatchAsync(() => OnPropertyChanged(nameof(SimulationSpeedText)));
        }
    }
    public string EquipmentVerdictStatusText => LiveProductText(_simulationSession.Engine.CurrentSnapshot, includeProductLabel: false);

    private static string LiveProductText(SimulationSnapshot snapshot, bool includeProductLabel)
    {
        var exits = snapshot.UnitMaterialExits;
        int ok = exits.Count(exit => exit.Verdict == "OK") + (snapshot.MaterialSupply?.FixedOkCycles ?? 0);
        int ng = exits.Count(exit => exit.Verdict == "NG") + (snapshot.MaterialSupply?.FixedNgCycles ?? 0);
        if (exits.Count > 0 && snapshot.Cameras.Count == 0 && ok == 0 && ng == 0 && exits.All(exit => string.IsNullOrEmpty(exit.Verdict)))
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.TransferOnly"), exits.Count);

        return includeProductLabel
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.ProductCount"), ok, ng)
            : string.Create(CultureInfo.InvariantCulture, $"OK {ok} · NG {ng}");
    }

    public bool IsEquipmentExternalInspectionWaiting
    {
        get
        {
            var snapshot = _simulationSession.Engine.CurrentSnapshot;
            // The active runtime owns the wait, even if a later setup draft changes its future mode.
            return snapshot.RunMode == SimulationRunMode.Paused && snapshot.AutomaticRun.IsActive
                && snapshot.Cameras.Any(camera => camera.State == VirtualCameraState.AwaitingExternalResult);
        }
    }
    public string EquipmentExternalInspectionWaitText => OpenVisionLanguageService.T("R24.Status.ExternalWait", "대기 중 — 시뮬레이션 정지", "Waiting — simulation stopped");
    // Configured consumer identity and past receipts do not establish a live Studio connection.
    public string EquipmentTwoDStatusText => OpenVisionLanguageService.T("R24.Status.TwoDUnverified", "2D Studio: 미확인", "2D Studio: Unverified");
    public string EquipmentThreeDStatusText => OpenVisionLanguageService.T("R24.Status.ThreeDUnverified", "3D Studio: 미확인", "3D Studio: Unverified");
    public string EquipmentAiStatusText => OpenVisionLanguageService.T("R24.Status.AiDisconnected", "AI 생성: 미연결", "AI generation: Not connected");
    public string EquipmentFooterStatusText => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.FooterStatus"), _projectLifecycle.DisplayRevision, Layout.SelectionCount);
    public string? SceneSelectionDetails => Layout.DescribeSceneSelection(SceneSnapshotSource.Latest?.Axes);
    public string EquipmentSelectionTip => SceneSelectionDetails is { } details
        ? EquipmentSelectionStatusText + Environment.NewLine + details
        : EquipmentSelectionStatusText;

    public string EquipmentSelectionStatusText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Status.Selection", "장면 선택: {0}", "Scene selection: {0}"), EquipmentSelectionNameText);
    /// <summary>상태 줄 "장면 선택: "(뒤 공백 포함) 앞부분. 앞부분 + 이름 = EquipmentSelectionStatusText.</summary>
    public string EquipmentSelectionLabelText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Status.Selection", "장면 선택: {0}", "Scene selection: {0}"), string.Empty);
    /// <summary>상태 줄 "장면 선택:" 뒤에 굵게 보이는 이름만(시안 A1 FT2).</summary>
    public string EquipmentSelectionNameText
    {
        get
        {
            string name = Layout.SelectedItem is { } item
                ? Layout.SelectionCount > 1
                    ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Status.SelectionMultiple", "{0}개 · {1}", "{0} items · {1}"), Layout.SelectionCount, Layout.PartLabel(item))
                    : item.Kind == LayoutItemKind.Workpiece ? OpenVisionLanguageService.T("R24.Status.ProductModel", "제품 모델", "Product model") : Layout.PartLabel(item)
                : ProjectTree.SelectedNode is { } node ? node.DisplayName
                : Layout.ActiveUnitId is not null || Layout.ActiveStationId is not null ? Layout.SceneTitleText
                : OpenVisionLanguageService.T("R24.Status.NoSelection", "없음", "None");
            return name;
        }
    }
    public string SelectionStatusText => Layout.SelectionCount > 1 && Layout.SelectedItem is not null
        ? string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Shell.SelectionMultiple"),
            Layout.SelectionCount,
            Layout.SelectedItem.Name)
        : Layout.SelectedItem is not null
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Shell.SelectionStatus"),
                Layout.SelectedItem.Name)
        : ProjectTree.SelectedNode is null
            ? Layout.ActiveUnitId is not null || Layout.ActiveStationId is not null
                ? Layout.EquipmentScopeContextText
                : OpenVisionLanguageService.T("Shell.SelectionNone")
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Shell.SelectionStatus"),
                ProjectTree.SelectedNode.DisplayName);
    public string SimulationStatusText => string.Format(
        System.Globalization.CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Shell.SimulationStatus"),
        RuntimeProjection.SimulationTime);
    public string SimulationSecondsStatusText => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("R24.Status.SimulationTime", "시뮬레이션 {0:F2} s", "Simulation {0:F2} s"), RuntimeProjection.SimulationTime.TotalSeconds);
    // 시안 상태 줄 F1: 시간이 흐르기 전에는 "실행 전 · 0.00 s", 이후에는 기존 시뮬레이션 시간 글을 그대로 쓴다.
    // 시안 F1: 끝난 실행이 있으면 "마지막 실행 #n · 걸린 시간"(번호는 세션 순번, 시간은 최신 기록의 시뮬레이션 시간 차).
    public string ShellRunTimeStatusText => !HasActiveSimulationRun && !IsRunning && RunHistory.HasSessionRun && RunHistory.Runs.FirstOrDefault() is { } lastRun
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.StatusLastRun"), RunHistory.SessionRunNumberText, lastRun.Record.EndedSimulationSeconds - lastRun.Record.StartedSimulationSeconds)
        : RuntimeProjection.SimulationTime > TimeSpan.Zero
        ? SimulationSecondsStatusText
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.StatusBeforeRun"), RuntimeProjection.SimulationTime.TotalSeconds);
    public string TickStatusText => string.Format(
        System.Globalization.CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Shell.TickStatus"),
        RuntimeProjection.TickIndex);
    public string FixedStepStatusText => OpenVisionLanguageService.T("Shell.FixedStep");
    public string RunStatusText => StateText;
    public string AxisCountText => CurrentProject.Axes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string LayoutComponentCountText => CurrentProject.Layouts
        .SelectMany(layout => layout.Components)
        .Count()
        .ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string CameraCountText => _camera.CameraCountText;
    public bool HasVirtualCamera => _camera.HasVirtualCamera;
    public IReadOnlyList<DeviceDefinition> VirtualCameras => _camera.VirtualCameras;
    public DeviceDefinition? SelectedVirtualCamera
    {
        get => _camera.SelectedVirtualCamera;
        set => _camera.SelectedCameraId = value?.Id;
    }
    public string? SelectedCameraId
    {
        get => _camera.SelectedCameraId;
        set => _camera.SelectedCameraId = value;
    }
    public IReadOnlyList<string> CurrentCameraRecipes => _camera.CurrentCameraRecipes;
    public string? SelectedCameraRecipe
    {
        get => _camera.SelectedCameraRecipe;
        set => _camera.SelectedCameraRecipe = value;
    }
    public bool HasEmbeddedSequence => CurrentProject.Sequences.Count > 0;
    public bool HasAutomaticRun => CurrentProject.Simulation.AutomaticRun is not null;
    public bool HasAuthoredLayout => CurrentProject.Layouts.Count > 0;
    public bool HasCycleStartInput => CurrentProject.Channels.Any(channel =>
        string.Equals(channel.Id, CycleStartInputId, StringComparison.Ordinal)
        && channel.Kind == global::OpenVisionLab.Machine.Core.Channels.ChannelKind.DigitalInput);
    public string ControlOwnerHelpText => HasAutomaticRun
        ? OpenVisionLanguageService.T("Shell.ControlOwnerAutomatic")
        : HasEmbeddedSequence
        ? OpenVisionLanguageService.T("Shell.ControlOwnerSequence")
        : OpenVisionLanguageService.T("Shell.ControlOwnerManual");
    public string ControlOwnerText => IsRunMode
        ? OpenVisionLanguageService.T(
            $"Shell.ControlOwnerLabel.{RuntimeProjection.ControlOwner}",
            RuntimeProjection.ControlOwner.ToString(),
            RuntimeProjection.ControlOwner.ToString())
        : OpenVisionLanguageService.T("Shell.Definition");
    public string SceneTitleText => string.IsNullOrWhiteSpace(ProjectDisplayName)
        ? "UNTITLED MACHINE"
        : ProjectDisplayName.ToUpperInvariant();
    public string SceneControlText => string.Format(
        System.Globalization.CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Shell.SceneControl"),
        ControlOwnerText);
    public bool CanStartManualEquipmentControl => _manualEquipment.CanStartManualEquipmentControl;
    internal DigitalSignalSnapshot? CurrentSelectedSensorSignal =>
        _manualEquipment.CurrentSelectedSensorSignal;
    public string CurrentCameraName => _camera.CurrentCameraName;
    public string CurrentCameraStateText => _camera.CurrentCameraStateText;
    public string CurrentCameraResultText => _camera.CurrentCameraResultText;
    public string CurrentCameraFrameText => _camera.CurrentCameraFrameText;
    public string CurrentCameraExposureTicksText => _camera.CurrentCameraExposureTicksText;
    public string CurrentCameraTransferTicksText => _camera.CurrentCameraTransferTicksText;
    public string CurrentCameraSourceText => _camera.CurrentCameraSourceText;
    public string CurrentCameraSourceModeText => _camera.CurrentCameraSourceModeText;
    public string? CurrentCameraImagePath => _camera.CurrentCameraImagePath;
    public bool HasCurrentCameraImage => _camera.HasCurrentCameraImage;
    public string CurrentCameraFrameHashText => _camera.CurrentCameraFrameHashText;
    public string CurrentCameraInspectionIdText => _camera.CurrentCameraInspectionIdText;
    public string CurrentCameraInspectionMessageText => _camera.CurrentCameraInspectionMessageText;
    public string CurrentCameraInspectionMetricsText => _camera.CurrentCameraInspectionMetricsText;
    public string CurrentVisionEvidenceHashText => _camera.CurrentVisionEvidenceHashText;
    public string VisionEvidenceStatusText => _camera.VisionEvidenceStatusText;
    public string VisionEvidenceComparisonText => _camera.VisionEvidenceComparisonText;
    public string CurrentCameraEvidenceDetailsText => _camera.CurrentCameraEvidenceDetailsText;
    internal DeterministicVisionExecutionEvidencePackage? LatestVisionEvidence =>
        _camera.LatestVisionEvidence;
    internal DeterministicVisionExecutionComparison? VisionEvidenceComparison =>
        _camera.VisionEvidenceComparison;
    public string CameraCommissioningHintText => _camera.CameraCommissioningHintText;
    public bool CanStartManualCameraControl => _camera.CanStartManualCameraControl;
    public bool CanTriggerCamera => _camera.CanTriggerCamera;
    public string CurrentSequenceName => ResolveSequenceName(RuntimeProjection.CurrentSequence?.SequenceId);
    public string CurrentSequenceStateText => RuntimeProjection.CurrentSequence is null
        ? OpenVisionLanguageService.T("Shell.NotConfigured")
        : LocalizeRuntimeState(RuntimeProjection.CurrentSequence.Status.ToString());
    public bool HasRecipeExecutionStatus => IsRunMode && !IsModeTransitioning
        && RuntimeProjection.ControlOwner != SimulationControlOwner.Manual && RuntimeProjection.RecipeStatus is not null;
    public string RecipeExecutionStatusText => !HasRecipeExecutionStatus ? string.Empty
        : RuntimeProjection.RecipeStatus == SequenceExecutionStatus.Completed && RuntimeProjection.AutomaticRun.IsWaitingForRepeat
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RecipeRepeatWaitingProgress"),
                RuntimeProjection.CompletedRecipeSequenceCount, RuntimeProjection.RecipeSequences.Count)
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RecipeExecutionProgress"),
                LocalizeRuntimeState(RuntimeProjection.RecipeStatus!.Value.ToString()),
                RuntimeProjection.CompletedRecipeSequenceCount, RuntimeProjection.RecipeSequences.Count);
    public string CurrentSequenceStepText => ResolveStepName(
        RuntimeProjection.CurrentSequence?.SequenceId,
        RuntimeProjection.CurrentSequence?.CurrentStepId);
    public string AutomaticRunStateText => !RuntimeProjection.AutomaticRun.IsConfigured
        ? OpenVisionLanguageService.T("Shell.AutomaticRunNotConfigured")
        : RuntimeProjection.AutomaticRun.IsWaitingForRepeat
            ? string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Shell.AutomaticRunWaiting"),
                RuntimeProjection.AutomaticRun.RemainingDelayTicks)
            : RuntimeProjection.AutomaticRun.IsActive
                ? OpenVisionLanguageService.T("Shell.AutomaticRunRunning")
                : OpenVisionLanguageService.T("Shell.AutomaticRunReady");
    public string CompletedCycleCountText => RuntimeProjection.AutomaticRun.CompletedCycleCount
        .ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string CycleStartSignalText => FormatSignal(RuntimeProjection.CycleStartInput);
    public string CycleActiveSignalText => FormatSignal(RuntimeProjection.CycleActiveOutput);
    public string CycleDoneSignalText => FormatSignal(RuntimeProjection.CycleDoneOutput);

    #endregion

    #region Commands

    public ICommand StartBlankLayoutCommand => Navigation.StartBlankLayoutCommand;

    public ICommand OpenBundledSampleCommand => Navigation.OpenBundledSampleCommand;

    public ICommand OpenLargeLayoutSampleCommand => Navigation.OpenLargeLayoutSampleCommand;

    private ICommand? _openFixedHeightInspectionTemplateCommand;

    public ICommand OpenFixedHeightInspectionTemplateCommand => _openFixedHeightInspectionTemplateCommand ??=
        CreateAsyncCommand(_ => OpenFixedHeightInspectionTemplateAsync(), _ => CanOpenFixedHeightInspectionTemplate());

    private bool CanOpenFixedHeightInspectionTemplate() =>
        !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsModeTransitioning && !IsValidationBusy
        && !IsEditLockedByRun && !IsBatchRunning && !IsConditionBatchRunning && !HasActiveSimulationRun
        && !Navigation.IsModalOverlayOpen;

    private async Task OpenFixedHeightInspectionTemplateAsync()
    {
        if (!CanOpenFixedHeightInspectionTemplate() || !TryResolvePendingPlacementDraft()) return;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Samples", "FixedHeightInspection54.ovmachine");
            var undo = await _projectLifecycle.OpenFixedHeightInspectionTemplateWithUndoAsync(
                path, CaptureReversibleProjectPresentation, CanOpenFixedHeightInspectionTemplate);
            if (undo is null) return;

            if (Layout.Items.FirstOrDefault(item => item.Component?.Kind == LayoutComponentKind.Camera) is { } camera)
            {
                if (camera.UnitId is { } unitId) Layout.ShowUnit(unitId);
                Layout.Select(camera.Id);
                SelectedCameraId = camera.BehaviorBindingId;
            }
            OnPropertyChanged(nameof(HasUnsavedChanges));
            RefreshProjectIdentity();
            ShowToast(OpenVisionLanguageService.Tr("템플릿을 열었습니다"), OpenVisionLanguageService.T("R24.Revert"),
                () => _ = RestoreRecipeBeforeTemplateAsync(undo, CanOpenFixedHeightInspectionTemplate));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or JsonException or InvalidDataException or ProjectDocumentLoadException)
        {
            HandleProjectOpenFailure(exception);
        }
    }

    private readonly string _largeInspectionSamplePath;
    private ProjectTemplateUndo? _largeInspectionUndo;
    private ICommand? _toggleLargeInspectionSampleCommand;

    public ICommand ToggleLargeInspectionSampleCommand => _toggleLargeInspectionSampleCommand ??=
        CreateAsyncCommand(_ => ToggleLargeInspectionSampleAsync(), _ => CanToggleLargeInspectionSample());

    private bool CanToggleLargeInspectionSample() =>
        !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsModeTransitioning && !IsValidationBusy
        && !IsEditLockedByRun && !IsBatchRunning && !IsConditionBatchRunning && !HasActiveSimulationRun
        && !Navigation.IsStartupChoiceVisible && !Navigation.IsModalOverlayOpen;

    private async Task ToggleLargeInspectionSampleAsync()
    {
        if (!CanToggleLargeInspectionSample() || !TryResolvePendingPlacementDraft()) return;
        try
        {
            if (_largeInspectionUndo is { } undo)
            {
                if (!await _projectLifecycle.RestoreTemplateAsync(undo, CanToggleLargeInspectionSample,
                        applying => _isApplyingHistoricalDraft = applying))
                {
                    ShowToast(OpenVisionLanguageService.T("Shell.LargeInspectionRestoreUnavailable"));
                    return;
                }
                ShowToast(OpenVisionLanguageService.T("Shell.LargeInspectionRestored"));
            }
            else
            {
                _largeInspectionUndo = await _projectLifecycle.OpenLargeInspectionSampleWithUndoAsync(
                    _largeInspectionSamplePath, CaptureReversibleProjectPresentation, CanToggleLargeInspectionSample);
                if (_largeInspectionUndo is null) return;
                Navigation.EnterEquipmentAuthoring();
                Layout.ShowUnit("U-01");
                var conveyor = Layout.Items.First(item => item.UnitId == "U-01" && item.Component?.Kind == LayoutComponentKind.Conveyor);
                Layout.Select(conveyor.Id);
                ShowToast(OpenVisionLanguageService.T("Shell.LargeInspectionOpened"));
            }
            OnPropertyChanged(nameof(HasUnsavedChanges));
            RefreshProjectIdentity();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or JsonException or InvalidDataException or ProjectDocumentLoadException)
        {
            HandleProjectOpenFailure(exception);
        }
    }

    public ICommand NewProjectCommand => _newProjectCommand ??= CreateRelayCommand(
        _ => OpenNewProjectNameDialog(),
        _ => !_isApplyingProject && !IsValidationBusy && !IsNewProjectNameDialogOpen);

    public ICommand StartWithBasicUnitCommand => _startWithBasicUnitCommand ??= CreateAsyncCommand(
        async _ => await StartWithBasicUnitAsync(),
        _ => IsStartupChoiceVisible && !_isApplyingProject && !IsValidationBusy);

    public ICommand OpenFirstUseRecipeCommand => _openFirstUseRecipeCommand ??= CreateAsyncCommand(_ => OpenFirstUseExperienceAsync());

    private async Task OpenFirstUseExperienceAsync()
    {
        bool? builtIn = InspectionTrials is { } trials ? _mainWpfInteractionHost.SelectFirstUseRecipe(trials) : true;
        if (builtIn is not { } useBuiltIn) return;

        if (await OpenFirstUseRecipeAsync(useBuiltIn) && !useBuiltIn)
            _mainWpfInteractionHost.OpenIntegrationWizard(InspectionLink);
    }

    public ICommand OpenStandard2DTemplateCommand => _openStandard2DTemplateCommand ??= CreateAsyncCommand(_ => OpenStandard2DTemplateFromMenuAsync());

    internal async Task<bool> OpenStandard2DTemplateFromMenuAsync()
    {
        if (!await OpenStandard2DTemplateAsync()) return false;
        ShowToast(OpenVisionLanguageService.Tr("템플릿을 열었습니다"));
        return true;
    }

    public ICommand OpenExampleTemplateCommand => _openExampleTemplateCommand ??= CreateAsyncCommand(_ => OpenExampleTemplateAsync());

    private async Task OpenExampleTemplateAsync()
    {
        if (IsExampleBusy || _mainWpfInteractionHost.SelectExampleTemplate() is not { } selection) return;
        if (selection.IsStandard2D)
            await OpenStandard2DTemplateWithUndoAsync();
        else if (selection.BundledFileName is { } fileName)
            await OpenBundledExampleAsync(fileName);
    }

    // spec5:394 장치 라이브러리 2D 템플릿. 첫 사용 레시피(OpenFirstUseRecipeAsync)와 달리 판정은 내장(local) · 블록 · 3 s이고, 열린 뒤 화면 이동 · 되돌리기 알림이 없다(spec5:398).
    // 이동 확인(저장하지 않은 변경)은 StartWithBasicUnitAsync → CreateNewProjectAsync가 한다. 카메라 소스 파일 F-01은 이 코드에 내장 예제 파일이 없어 합성 이미지로 둔다.
    public ICommand OpenDeviceTemplate2DCommand => _openDeviceTemplate2DCommand ??= CreateAsyncCommand(
        async _ => await OpenDeviceTemplate2DAsync(),
        _ => !_isApplyingProject && !IsValidationBusy);

    private async Task OpenDeviceTemplate2DAsync()
    {
        if (!await StartWithBasicUnitAsync(OpenVisionLanguageService.T("FirstUse.BuiltInRecipeName"))) return;
        CurrentProject.FirstUse = true;
        CurrentProject.MaterialFlow.TotalFeedCount = 1;
        CurrentProject.MaterialFlow.NgSampleRule = NgSampleRule.None;
        foreach (var camera in CurrentProject.Devices.Select(device => device.Camera).OfType<VirtualCameraDefinition>())
            camera.Inspection = new CameraInspectionDefinition { Provider = CameraInspectionProvider.BuiltIn, Mode = CameraInspectionResultMode.Block, TimeoutSeconds = 3 };
        foreach (var unit in CurrentProject.Stations.SelectMany(station => station.Units)) unit.Goal = new UnitProcessGoalDefinition { Kind = "sort" };
        MarkProjectChanged();
    }

    public ICommand ConfirmNewProjectNameCommand => _confirmNewProjectNameCommand ??= CreateAsyncCommand(
        async _ => await ConfirmNewProjectNameAsync(),
        _ => IsNewProjectNameDialogOpen && !IsNewProjectNameConfirming && !_isApplyingProject && !IsValidationBusy);

    public ICommand CancelNewProjectNameCommand => _cancelNewProjectNameCommand ??= CreateRelayCommand(
        _ => { if (!IsNewProjectNameConfirming) CloseNewProjectNameDialog(); },
        _ => IsNewProjectNameDialogOpen && !IsNewProjectNameConfirming);

    public ICommand OpenProjectCommand => _openProjectCommand ??= CreateAsyncCommand(async _ =>
    {
        if (!TryResolvePendingClickRecording()) return; // 파일을 고르게 하기 전에 미적용 클릭 기록부터 안내한다.
        if (_projectFileDialogHost.SelectProjectToOpen() is not { } path)
        {
            return;
        }

        await OpenProjectReplacingCurrentAsync(path);
    }, _ => !_isApplyingProject && !IsValidationBusy);

    public ICommand OpenRecoveryProjectCommand => _openRecoveryProjectCommand ??= CreateAsyncCommand(async _ =>
    {
        if (TryResolvePendingClickRecording() && SelectRecoveryProjectPath() is { } path) await OpenProjectReplacingCurrentAsync(path);
    }, _ => !_isApplyingProject && !IsValidationBusy);

    // 새 레시피·열기와 같은 저장 안 한 변경 확인(TryResolveUnsavedChangesAsync)을 거친 뒤 시작 화면을 다시 보인다.
    public ICommand ReturnToStartScreenCommand => _returnToStartScreenCommand ??= CreateAsyncCommand(async _ =>
    {
        if (await TryResolveUnsavedChangesAsync() && !_disposed)
        {
            // 시작 화면이 아닌 곳에서만 실행되므로 레시피가 열려 있던 상태다(시작 화면의 첫 사용 띠 둘째 문장 숨김 기준).
            Navigation.HasLeftStartScreen = true;
            Navigation.ShowStartupChoice();
        }
    }, _ => !IsStartupChoiceVisible && !_isApplyingProject && !IsValidationBusy);

    public ReadOnlyObservableCollection<RecentRecipeItemViewModel> RecentRecipes => _recentRecipesView ??= new(_recentRecipes);

    public int RecentRecipeCount => _recentRecipes.Count;

    public string RecentRecipeCountText => OpenVisionLanguageService.Tr($"{RecentRecipeCount}개");

    public string RecipeGalleryTitleText => RecipeGallery?.ExampleCount is > 0 and var count
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RecipeStart.ExamplesCount"), count)
        : OpenVisionLanguageService.T("RecipeStart.Examples");

    private void OnRecipeGalleryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IStudioRecipeGallery.ExampleCount)) OnPropertyChanged(nameof(RecipeGalleryTitleText));
    }

    public bool HasRecentRecipes => _recentRecipes.Count > 0;

    public ICommand OpenRecentRecipeCommand => _openRecentRecipeCommand ??= CreateAsyncCommand(async parameter =>
    {
        if (parameter is RecentRecipeItemViewModel { Path: var path } && ProjectDocumentFileStore.GetLastSavedTime(path) is not null)
        {
            if (await OpenProjectReplacingCurrentAsync(path)) WorkspaceMemory.OfferRecent(path);
        }
        else
        {
            RefreshRecentRecipes();
        }
    }, parameter => !_isApplyingProject && !IsValidationBusy && parameter is RecentRecipeItemViewModel { Exists: true });

    /// <summary>설정의 시작 화면이 "마지막 레시피 열기"일 때 앱을 연 직후 한 번 부른다. 열 파일이 없으면 시작 화면에 그대로 둔다.</summary>
    internal async Task OpenLastRecipeIfRequestedAsync()
    {
        if (Settings.StartScreen != "last" || !IsStartupChoiceVisible || _isApplyingProject) return;
        if (_recentRecipes.FirstOrDefault(item => item.Exists) is { } last) await OpenProjectReplacingCurrentAsync(last.Path);
    }

    public ICommand SaveProjectCommand => _saveProjectCommand ??= CreateAsyncCommand(async _ =>
    {
        await TrySaveCurrentProjectAsync();
    }, _ => !IsStartupChoiceVisible && !_isApplyingProject && !IsValidationBusy && !string.IsNullOrWhiteSpace(CurrentProject.Name));

    public ICommand SaveProjectAsCommand => _saveProjectAsCommand ??= CreateAsyncCommand(
        async _ => await TrySaveCurrentProjectAsync(saveAs: true),
        _ => !IsStartupChoiceVisible && !_isApplyingProject && !IsValidationBusy && !string.IsNullOrWhiteSpace(CurrentProject.Name));

    public ICommand ExportRecipeFileCommand => _exportRecipeFileCommand ??= CreateAsyncCommand(_ => ExportRecipeFileAsync());

    internal async Task ExportRecipeFileAsync()
    {
        if (!SaveProjectAsCommand.CanExecute(null) || !TryResolvePendingPlacementDraft() || !ResolveCameraDrafts()) return;
        if (await _projectLifecycle.TryExportRecipeFileAsync() && !_disposed)
            ShowToast(OpenVisionLanguageService.T(CurrentProject.Devices.Any(device => IndustrialSampleLibrary.ActiveSelection(device.Camera) is not null)
                ? "Camera.Industry.Export" : "Shell.ExportRecipeSaved"));
    }

    internal long RecipeRevisionNumber => _projectLifecycle.DisplayRevision;
    internal IReadOnlyList<ProjectEditRevision> RecipeEditRevisions => _projectLifecycle.EditRevisions;

    public ICommand OpenRecipeRevisionHistoryCommand => _openRecipeRevisionHistoryCommand ??= CreateAsyncCommand(_ => OpenRecipeReviewAsync(changeover: false));
    public ICommand OpenProductChangeoverCommand => _openProductChangeoverCommand ??= CreateAsyncCommand(_ => OpenRecipeReviewAsync(changeover: true));
    public bool CanReturnToTeachingReview => _teachingReviewSelection is { StepId: not null } selection
        && selection.SessionId == _projectLifecycle.SessionId && selection.SequenceId == SequenceEditor.SelectedSequence?.Id
        && selection.StepId == SequenceEditor.SelectedStep?.Id && !SequenceEditor.HasPendingStepDraft;

    private bool CanReviewAlignment() =>
        !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsValidationBusy && !IsModeTransitioning &&
        Navigation.IsEquipmentWorkspace && IsSceneEditable && !IsEditLockedByRun && !HasActiveSimulationRun &&
        !HasPendingPropertyInput && !SequenceEditor.HasPendingStepDraft && !Layout.IsHintDragging && !Layout.IsHintPicking &&
        !IsBulkMoveEditorOpen && !IsStationUnitEditorOpen && !Navigation.IsModalOverlayOpen && Layout.Definition is not null;

    private bool CanCheckConveyorTransfer() =>
        !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsValidationBusy && !IsModeTransitioning &&
        Navigation.IsEquipmentWorkspace && IsSceneEditable && !IsEditLockedByRun && !HasActiveSimulationRun &&
        !HasPendingPropertyInput && !SequenceEditor.HasPendingStepDraft && !Layout.IsHintDragging && !Layout.IsHintPicking &&
        Layout.Definition is not null && Layout.IsSingleConveyorSelected;

    private async Task OpenRecipeReviewAsync(bool changeover)
    {
        var project = CurrentProject;
        var session = _projectLifecycle.SessionId;
        long revision = _projectLifecycle.Revision;
        bool CanAct() => ReferenceEquals(project, CurrentProject) && session == _projectLifecycle.SessionId && revision == _projectLifecycle.Revision &&
            !_disposed && !_sessionCloseRequested && !_isApplyingProject && !IsValidationBusy && !IsModeTransitioning &&
            IsSceneEditable && !IsEditLockedByRun && !HasActiveSimulationRun && !HasPendingPropertyInput && !SequenceEditor.HasPendingStepDraft;
        bool CanEditTeaching() => CanAct() && !SequenceEditor.IsStepTestBusy && !_simulationSession.RunControl.IsBusy &&
            !_equipmentInspectorManualBusy && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen &&
            !Layout.IsHintDragging && !Layout.IsHintPicking && _layoutAuthoring.CanApplyDefinitionChange;
        bool CanNavigate(RevisionChange row)
        {
            if (!CanAct()) return false;
            if (row.SequenceId is { } sequenceId && row.StepId is { } stepId)
                return project.Sequences.Where(sequence => sequence.Id == sequenceId).SelectMany(sequence => sequence.Steps)
                    .Count(step => step.Id == stepId) == 1;
            return row.DeviceId is { } id && Layout.Items.Count(item => item.Id == id || item.BehaviorBindingId == id) == 1;
        }

        while (true)
        {
            var items = changeover
                ? RevisionHistoryDialogViewModel.ChangeoverItems(project, _projectLifecycle.ReadSavedRecipe(includeUnchanged: true))
                : RevisionHistoryDialogViewModel.BuildRevisionItems(project, RecipeRevisionNumber, RecipeEditRevisions);
            var snapshotAtOpen = _simulationSession.Engine.CurrentSnapshot;
            var model = new RevisionHistoryDialogViewModel(items)
            {
                IsChangeover = changeover,
                TeachingRows = changeover ? RevisionChange.TeachingPositions(project,
                    AreSimulationObservationsCurrent && snapshotAtOpen.ProjectId == project.Id ? snapshotAtOpen.Axes : []) : [],
                TeachingProject = project,
                CanEditTeaching = () => CanEditTeaching() && (changeover || Layout.SelectedComponentEditor?.Teaching?.IsBatchReview != true),
                IsReadOnly = !CanAct(),
                CanNavigate = CanNavigate
            };
            if (changeover && _teachingReviewSelection?.SessionId == session)
                model.RestoreSelection(_teachingReviewSelection);
            bool accepted = _mainWpfInteractionHost.SelectRecipeRevision(model);
            model.MoveReview?.CancelTrial();
            if (accepted && !changeover && model.AcceptedPosition is { } position)
            {
                if (!model.TryApplyPosition(change => _layoutAuthoring.TryCommitSequenceEdit(change,
                        OpenVisionLanguageService.T("Revision.RestorePosition"))))
                {
                    ShowToast(OpenVisionLanguageService.T("Revision.PositionStale"));
                    return;
                }
                MarkProjectChanged();
                RefreshDefinitionPresentation(Layout.SelectedItem?.Id);
                InvalidateCommands();
                ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.PositionRestored"),
                    position.Item, position.Before));
                return;
            }
            if (!CanAct()) return;
            if (changeover)
            {
                _teachingReviewSelection = accepted ? model.CaptureSelection(session) : null;
                OnPropertyChanged(nameof(CanReturnToTeachingReview));
            }
            if (!accepted) return;
            if (changeover && model.AcceptedMove is { } edit)
            {
                if (!CanEditTeaching() || !TryApplyTeachingReview(edit))
                {
                    ShowToast(OpenVisionLanguageService.T("Revision.TargetUnavailable"));
                    return;
                }
                revision = _projectLifecycle.Revision;
                continue;
            }
            if (model.Destination is { } row)
            {
                bool opened = CanNavigate(row) && (row.SequenceId is { } sequenceId && row.StepId is { } stepId
                    ? NavigateVerificationStep(sequenceId, stepId) && SequenceEditor.SelectedSequence?.Id == sequenceId && SequenceEditor.SelectedStep?.Id == stepId
                    : row.DeviceId is { } deviceId && NavigateVerificationDevice(deviceId));
                if (!opened) ShowToast(OpenVisionLanguageService.T("Revision.TargetUnavailable"));
            }
            else if (!changeover && model.AcceptedRevision is { Snapshot: { } snapshot } selection)
                await RestoreSavedRecipeRevisionAsync(snapshot, selection.IsSessionEdit);
            return;
        }
    }

    internal bool TryApplyTeachingReview(TeachingMoveReview edit)
    {
        if (IsEditLockedByRun || HasActiveSimulationRun || HasPendingPropertyInput || SequenceEditor.HasPendingStepDraft
            || !edit.TryApply(CurrentProject, _layoutAuthoring.TryCommitSequenceEdit)) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        InvalidateCommands();
        return true;
    }

    internal async Task<bool> RestoreSavedRecipeRevisionAsync(MachineProjectDocument revision, bool isSessionEdit = false)
    {
        bool CanRestore() => !_disposed && !_sessionCloseRequested && !_isApplyingProject
            && !IsModeTransitioning && !IsValidationBusy && !IsEditLockedByRun && !HasActiveSimulationRun
            && !SequenceEditor.HasPendingStepDraft;
        if (!CanRestore() || !TryResolvePendingPlacementDraft()) return false;

        var undo = await _projectLifecycle.RestoreSavedRevisionAsync(
            revision, CanRestore, applying => _isApplyingHistoricalDraft = applying, isSessionEdit);
        if (undo is null) return false;

        OnPropertyChanged(nameof(HasUnsavedChanges));
        RefreshProjectIdentity();
        ShowToast(OpenVisionLanguageService.T("Revision.Restored"), OpenVisionLanguageService.T("R24.Revert"),
            () => _ = UndoSavedRecipeRevisionAsync(undo, CanRestore));
        return true;
    }

    private async Task UndoSavedRecipeRevisionAsync(SavedRevisionUndo undo, Func<bool> canRestore)
    {
        try
        {
            if (HasPendingPropertyInput || !await _projectLifecycle.UndoSavedRevisionAsync(
                    undo, canRestore, applying => _isApplyingHistoricalDraft = applying))
            {
                ShowToast(OpenVisionLanguageService.T("Revision.UndoUnavailable"));
                return;
            }

            OnPropertyChanged(nameof(HasUnsavedChanges));
            RefreshProjectIdentity();
        }
        catch (Exception exception)
        {
            HandleCommandException(exception);
        }
    }

    public ICommand CheckSimulationReadinessCommand => _checkSimulationReadinessCommand ??= CreateRelayCommand(
        _ =>
        {
            if (Readiness is not { } readiness) return;
            readiness.ValidateSimulationReadinessCommand.Execute(null);
            SimulationReadinessResultPresenter(readiness.ReadinessStatusText, readiness.ReadinessDetailText, readiness.ReadinessPassed == true);
        },
        _ => !IsStartupChoiceVisible && !_isModeTransitioning && !Navigation.IsModalOverlayOpen
             && Readiness?.ValidateSimulationReadinessCommand.CanExecute(null) == true);

    public ICommand ShowEquipmentOutlineReadinessCommand => _showEquipmentOutlineReadinessCommand ??= new RelayCommand(_ =>
    {
        if (_disposed || _sessionCloseRequested || !EquipmentOutlineHasReadinessIssues) return;
        // 역할 실습 R1(2026-12-06): 예전에는 경고 글만 있는 메시지 창이라 무엇을 하면 되는지 알아도 그곳으로 갈 길이 없었다.
        // 2. 시퀀스 편집의 점검 배지와 같은 점검 카드 창을 열고, 카드마다 고칠 곳으로 가는 단추([장치별 스텝 표로] 등)를 보인다.
        ShowSequenceStepReadiness(equipmentCards: true);
    }, _ => !_disposed && !_sessionCloseRequested && EquipmentOutlineHasReadinessIssues);

    public ICommand SetSimulationSpeedCommand => _setSimulationSpeedCommand ??= CreateAsyncCommand(
        async parameter =>
        {
            if (double.TryParse(Convert.ToString(parameter, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var speed)
                && speed is 1 or 2 or 4 or 8) await _simulationSession.RunControl.SetTimeScaleAsync(speed);
        },
        _ => !IsStartupChoiceVisible && !_isModeTransitioning && _simulationSession.RunControl.CanSetTimeScale());

    public ICommand RunCommand => _runCommand ??= CreateAsyncCommand(
        async _ =>
        {
            if (MissingModuleRunCheck() is { } missingModule)
            {
                RunStartPrompt(BuildRunStartRequest(RunStartKind.OneCycle, [missingModule], []));
                return;
            }

            // 자동 실행 정의가 없고 엔진이 시작할 수 없으면 단추는 켜 둔 채 시작 전 확인 창이 이유를 보인다(시안 r43Start).
            if (!HasAutomaticRun && !_simulationSession.RunControl.CanRun())
            {
                RunStartPrompt(BuildRunStartRequest(RunStartKind.OneCycle, [NoAutomaticRunCheckItem()], []));
                return;
            }

            _sessionParticipants.InvalidatePendingCommands();
            _ngSampleAtRunStart = false;
            SetRunCondition(CurrentProject.MaterialFlow.CondId, null);
            await _simulationSession.RunControl.RunAsync();
        },
        _ => !_runQuantityPending && !IsStartupChoiceVisible && !_isModeTransitioning
            && (_simulationSession.RunControl.CanRun() || (!HasAutomaticRun && !IsRunning && !IsBatchRunning && !IsConditionBatchRunning)));

    // 실행 방식은 레시피 MaterialFlow.RunMode(선택 필드)에 저장한다. 기본값(1회 실행)은 null로 두어 쓰지 않으며, 선택만으로 실행하지 않는다.
    private RunExecutionMode _runMode = RunExecutionMode.One;
    private bool _runQuantityPending;
    private string _runOutcomeText = string.Empty;
    private ICommand? _runOneCycleCommand;
    private ICommand? _runOneCycleOptionCommand;
    private ICommand? _stepOnceCommand;
    private ICommand? _sequenceStepOnceCommand;
    private ICommand? _runAsConfiguredCommand;
    private ICommand? _runAllImageSetsCommand;
    private ICommand? _recordCycleTimingCommand;
    private ICommand? _setRunModeCommand;
    private static readonly TimeSpan CycleTimingTimeLimit = TimeSpan.FromSeconds(120);

    public RunExecutionMode RunMode
    {
        get => _runMode;
        set
        {
            if (value == _runMode) return;
            var stored = value switch { RunExecutionMode.Recipe => MaterialFlowRunMode.AsConfigured, RunExecutionMode.Continuous => MaterialFlowRunMode.Continuous, _ => (MaterialFlowRunMode?)null };
            // 되돌리기 기록은 [적용]과 같은 TryApplyDefinitionChange가 남긴다. 편집이 잠긴 때(실행 중 등)는 거절되므로 세션 값만 바꾸고 저장 표시는 하지 않는다.
            if (_layoutAuthoring.TryApplyDefinitionChange(() => CurrentProject.MaterialFlow.RunMode = stored)) MarkProjectChanged(requiresRuntimeRebuild: false);
            _runMode = value;
            OnPropertyChanged();
            RaiseRunModeChanged();
        }
    }

    // 저장 값 없음(null)은 기본(1회 실행)이다.
    private static RunExecutionMode ToRunExecutionMode(MaterialFlowRunMode? stored) => stored switch
    {
        MaterialFlowRunMode.AsConfigured => RunExecutionMode.Recipe,
        MaterialFlowRunMode.Continuous => RunExecutionMode.Continuous,
        _ => RunExecutionMode.One
    };

    /// <summary>실행 방식 칸에는 고른 방식(기본 1사이클)을 그대로 보인다. 자동 실행 정의가 없으면 실행 명령이 꺼지고 툴팁이 이유를 말한다.</summary>
    public RunExecutionMode EffectiveRunMode => _runMode;
    public bool IsRunModeOne => EffectiveRunMode == RunExecutionMode.One;
    public bool IsRunModeRecipe => EffectiveRunMode == RunExecutionMode.Recipe;
    public bool IsRunModeContinuous => EffectiveRunMode == RunExecutionMode.Continuous;
    public string RunModeUnavailableTooltip => HasAutomaticRun ? string.Empty : OpenVisionLanguageService.T("Shell.Run.NeedsAutomaticRun");
    // spec5 R5G2 · R5P4: 1사이클만 이미지 세트 장수를 글에 넣는다. 툴팁과 다른 실행 방식 글은 그대로.
    public string RunButtonText => EffectiveRunMode == RunExecutionMode.One
        ? RunStartFeedLines.OneCycleCaption(CurrentProject)
        : OpenVisionLanguageService.T(EffectiveRunMode == RunExecutionMode.Recipe ? "Shell.Run.AsConfigured" : "Shell.Run.Continuous");
    // spec5 R5P4: 1사이클이고 이미지 세트가 2장 이상이면 첫 1장만 쓰고 전부 쓰는 방법을 안내한다. 그 밖에는 기존 글.
    public string RunButtonTooltip => !HasAutomaticRun && EffectiveRunMode != RunExecutionMode.Continuous
        ? OpenVisionLanguageService.T("Shell.Run.NeedsAutomaticRun")
        : EffectiveRunMode == RunExecutionMode.One && MaterialFlowRuntimeProviders.FeedLaneCount(CurrentProject) > 1
        ? RunOneCycleOptionText
        : AcquisitionRuntime.IsAvailable && EffectiveRunMode == RunExecutionMode.One && RunStartFeedLines.ImageSetCount(CurrentProject) is >= 2 and var imageSetCount
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.OneCycleTooltipImageSet"), imageSetCount)
        : OpenVisionLanguageService.T(EffectiveRunMode switch
        {
            RunExecutionMode.One => "Shell.Run.OneCycleTooltip",
            RunExecutionMode.Recipe => "Shell.Run.AsConfiguredTooltip",
            _ => "Shell.Run.ContinuousTooltip"
        });
    // spec5 R5Z78: 1사이클이고 이미지 세트가 2장 이상이며 실행 중이 아닐 때만 앱 막대에 보이는 [세트 n장 모두 실행]. 실행 방식(RunMode)은 바꾸지 않는다.
    public bool IsRunAllImageSetsVisible => AcquisitionRuntime.IsAvailable && EffectiveRunMode == RunExecutionMode.One && !IsRunning && RunStartFeedLines.ImageSetCount(CurrentProject) >= 2;
    private int AllImageSetFeedCount => Math.Min(100, RunStartFeedLines.ImageSetCount(CurrentProject));
    public string RunAllImageSetsText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.AllImageSetsButton"), AllImageSetFeedCount);
    public string RunOneCycleOptionText
    {
        get
        {
            var lanes = MaterialFlowRuntimeProviders.FeedLaneCount(CurrentProject);
            return lanes > 1
                ? OpenVisionLanguageService.T("Shell.Run.OneCycleCaption") + " · " + RunStartFeedLines.LaneSummary(lanes, 1)
                : OpenVisionLanguageService.T(CurrentProject.MaterialFlow.Enabled ? "Shell.Run.OneCycle" : "Shell.Run.OneCycleNoFeed");
        }
    }
    public string RunContinuousOptionText => OpenVisionLanguageService.T("Shell.Run.ContinuousOptionConfirm");
    // spec5:1451 - 투입 장치가 없으면 투입 수량 n이 없어(모델이 거부) 개수 없는 "설정대로 실행", NG 샘플 규칙이 없으면 그 조각은 뺀다.
    public string RunAsConfiguredOptionText
    {
        get
        {
            var flow = CurrentProject.MaterialFlow;
            // 투입 장치가 없으면 같은 수량(TotalFeedCount, 비어 있으면 5)을 "반복 n회"로 쓴다.
            if (!flow.Enabled) return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.AsConfiguredRepeatOption"), flow.TotalFeedCount ?? 5);
            if (flow.TotalFeedCount is not { } count) return OpenVisionLanguageService.T("Shell.Run.AsConfigured");
            int lanes = MaterialFlowRuntimeProviders.FeedLaneCount(CurrentProject);
            var text = lanes > 1
                ? OpenVisionLanguageService.T("Shell.Run.AsConfigured") + " · " + RunStartFeedLines.LaneSummary(lanes, count)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.AsConfiguredOption"), count);
            var ng = (HasMaterialHandling ? flow.NgSampleRule : null) switch
            {
                NgSampleRule.Every3 => OpenVisionLanguageService.T("Shell.Run.Dialog.NgEvery3") + " " + OpenVisionLanguageService.T("Shell.Run.Dialog.NgSampleGloss"),
                NgSampleRule.Random20 => OpenVisionLanguageService.T("Shell.Run.Dialog.NgRandom20") + " " + OpenVisionLanguageService.T("Shell.Run.Dialog.NgSampleGloss"),
                _ => null
            };
            return ng is null ? text : text + " · " + ng;
        }
    }
    public string RunOutcomeText => _runOutcomeText;
    public string RecordCycleTimingTooltip => OpenVisionLanguageService.T(HasAutomaticRun ? "Shell.Run.RecordTimingTooltipFull" : "Shell.Run.NeedsAutomaticRun");
    public ICommand RunButtonCommand => EffectiveRunMode switch
    {
        RunExecutionMode.One => RunOneCycleCommand,
        RunExecutionMode.Recipe => RunAsConfiguredCommand,
        // 자동 실행 정의가 있으면 어느 화면에서나 [연속 실행]은 "멈출 때까지 반복"(사이클마다 새 제품 투입)이다(사용자 결정 2026-12-06).
        // 예전에는 시뮬레이션 화면 밖에서 RunCommand로 가서 레시피의 반복 값을 그대로 썼고, 반복이 꺼진 고정 지그 라인은 제품 1개만 넣고 시간만 흘렀다.
        // 자동 실행 정의 없이 유닛 시퀀스만 함께 돌리는 레시피는 반복할 사이클이 없어 RunCommand 그대로다.
        RunExecutionMode.Continuous when Navigation.IsSimulationOverviewWorkspace || HasAutomaticRun => RunContinuousSimulationCommand,
        _ => RunCommand
    };

    private ICommand? _runContinuousSimulationCommand;
    private ICommand RunContinuousSimulationCommand => _runContinuousSimulationCommand ??= CreateAsyncCommand(
        _ => RunByQuantityAsync(SimulationRunQuantity.UntilStopped, timeLimit: null, recordTiming: false),
        _ => CanPressRunButton());

    private ICommand? _runModeOptionCommand;
    public ICommand RunModeOptionCommand => Navigation.IsSimulationOverviewWorkspace
        ? _runModeOptionCommand ??= CreateAsyncCommand(
            parameter =>
            {
                var mode = (string)parameter! == nameof(RunExecutionMode.Continuous) ? RunExecutionMode.Continuous : RunExecutionMode.Recipe;
                return RunByQuantityAsync(mode == RunExecutionMode.Continuous ? SimulationRunQuantity.UntilStopped : SimulationRunQuantity.AsConfigured,
                    timeLimit: null, recordTiming: false, fromRunModeOption: true);
            },
            parameter => (parameter as string is nameof(RunExecutionMode.Recipe) or nameof(RunExecutionMode.Continuous))
                && !RuntimeProjection.AutomaticRun.IsActive && CanPressRunButton() && (HasAutomaticRun || parameter as string == nameof(RunExecutionMode.Continuous)))
        : SetRunModeCommand;

    public ICommand SetRunModeCommand => _setRunModeCommand ??= CreateAsyncCommand(
        parameter =>
        {
            if (parameter is RunExecutionMode mode) RunMode = mode;
            else if (Enum.TryParse<RunExecutionMode>(Convert.ToString(parameter, CultureInfo.InvariantCulture), out var parsed)) RunMode = parsed;
            return Task.CompletedTask;
        },
        parameter => HasAutomaticRun || (parameter is RunExecutionMode.Continuous || string.Equals(parameter as string, nameof(RunExecutionMode.Continuous), StringComparison.Ordinal)));

    public ICommand RunOneCycleOptionCommand => _runOneCycleOptionCommand ??= CreateAsyncCommand(
        _ => RunByQuantityAsync(SimulationRunQuantity.OneCycle, timeLimit: null, recordTiming: false, fromRunModeOption: true),
        _ => !_disposed && HasAutomaticRun && CanPressRunButton()
            && (!Navigation.IsSimulationOverviewWorkspace || !RuntimeProjection.AutomaticRun.IsActive));

    public ICommand RunOneCycleCommand => _runOneCycleCommand ??= CreateAsyncCommand(
        parameter => RunByQuantityAsync(SimulationRunQuantity.OneCycle, timeLimit: null, recordTiming: false,
            firstUseAttempt: parameter as FirstUseAttemptRecord),
        _ => CanPressRunButton() || TryGetLessonResetRecovery() is not null);

    // 일시정지 중에는 스텝 하나를 진행하고, 대기(실행 없음)에서는 1사이클 실행과 같은 시작 경로로 일시정지 상태에서 시작해 첫 스텝만 진행한다.
    public ICommand StepOnceCommand => _stepOnceCommand ??= CreateAsyncCommand(
        _ =>
        {
            if (RuntimeDebugger.SemanticStepCommand.CanExecute(null))
            {
                RuntimeDebugger.SemanticStepCommand.Execute(null);
                return Task.CompletedTask;
            }

            return RunByQuantityAsync(SimulationRunQuantity.OneCycle, timeLimit: null, recordTiming: false, startPausedForStep: true);
        },
        _ => RuntimeDebugger.SemanticStepCommand.CanExecute(null)
            || (HasAutomaticRun && !RuntimeProjection.AutomaticRun.IsActive && CanStartRunControl()));

    // spec5:1428 - 2단계 흐름도 도구줄의 [1스텝 진행]. 앱 막대와 같은 동작이며, 일시정지가 아닌 실행 중에는 토스트로 안내한다.
    public ICommand SequenceStepOnceCommand => _sequenceStepOnceCommand ??= CreateSequenceStepOnceCommand();

    private AsyncRelayCommand CreateSequenceStepOnceCommand()
    {
        var stepOnce = StepOnceCommand;
        var command = CreateAsyncCommand(
            _ =>
            {
                if (stepOnce.CanExecute(null)) stepOnce.Execute(null);
                else if (IsRunning) ShowToast(OpenVisionLanguageService.T("Shell.StepOnceWhileRunningToast"));
                return Task.CompletedTask;
            },
            _ => stepOnce.CanExecute(null) || IsRunning);
        stepOnce.CanExecuteChanged += (_, _) => command.RaiseCanExecuteChanged();
        return command;
    }

    public ICommand RunAsConfiguredCommand => _runAsConfiguredCommand ??= CreateAsyncCommand(
        _ => RunByQuantityAsync(SimulationRunQuantity.AsConfigured, timeLimit: null, recordTiming: false),
        _ => CanPressRunButton());

    private ICommand? _runWithoutExecutionConditionsCommand;
    public ICommand RunWithoutExecutionConditionsCommand => _runWithoutExecutionConditionsCommand ??= CreateAsyncCommand(
        _ => RunByQuantityAsync(SimulationRunQuantity.AsConfigured, timeLimit: null, recordTiming: false),
        _ => HasAutomaticRun && !RuntimeProjection.AutomaticRun.IsActive && CanPressRunButton());

    private ICommand? _runWithExecutionConditionsCommand;
    public ICommand RunWithExecutionConditionsCommand => _runWithExecutionConditionsCommand ??= CreateAsyncCommand(
        _ => RunByQuantityAsync(SimulationRunQuantity.AsConfigured, timeLimit: null, recordTiming: false, conditionSource: ExecutionConditionSource.Current),
        _ => HasAutomaticRun && !RuntimeProjection.AutomaticRun.IsActive && CanPressRunButton() && ExecutionConditions.HasValidDefinition && ExecutionConditions.Capture() is not null);

    private ICommand? _runWithLocalBaselineCommand;
    public ICommand RunWithLocalBaselineCommand => _runWithLocalBaselineCommand ??= CreateAsyncCommand(
        _ => RunByQuantityAsync(SimulationRunQuantity.AsConfigured, timeLimit: null, recordTiming: false, conditionSource: ExecutionConditionSource.LocalBaseline),
        _ => HasAutomaticRun && !RuntimeProjection.AutomaticRun.IsActive && CanPressRunButton() && ExecutionConditions.HasLocalResponder);

    private ICommand? _openExecutionConditionsHistoryCommand;
    public ICommand OpenExecutionConditionsHistoryCommand => _openExecutionConditionsHistoryCommand ??= CreateRelayCommand(_ =>
    {
        if (!CanOpenExecutionConditionsHistory()) return;
        Navigation.IsSceneFullscreen = false;
        Navigation.ShowSimulationConditionHistory();
        if (RunHistory.Selected is not null) return;
        RunHistory.SelectLatestSessionRun();
        if (RunHistory.Selected is null && RunHistory.Runs.Count > 0) RunHistory.Selected = RunHistory.Runs[0];
    }, _ => CanOpenExecutionConditionsHistory());

    private bool CanOpenExecutionConditionsHistory() => !_disposed && ModuleGate.IsLoaded("history") && Navigation.IsSimulationOverviewWorkspace && !Navigation.IsModalOverlayOpen;

    internal bool LocateRecordedExecutionCondition(MachineRunRecord record, object recorded)
    {
        if (!CanObserveSimulationScope() || record.RecipeId != CurrentProject.Id || !TryResolvePendingPlacementDraft()
            || ExecutionConditions.LocateRecordedTarget(recorded) is not { } target) return false;
        if (target.ComponentId is { } id && Layout.Items.FirstOrDefault(item => item.Id == id) is { } item)
        {
            if (item.UnitId is { } unit) Layout.ShowUnit(unit);
            Layout.Select(item.Id, singleDevice: true);
            return ReferenceEquals(Layout.SelectedItem, item);
        }
        if (target.UnitId is not { } unitId || !ObserveSimulationUnitCommand.CanExecute(unitId)) return false;
        ObserveSimulationUnitCommand.Execute(unitId);
        return Layout.ActiveUnitId == unitId && Layout.SelectedItem is null;
    }

    private ICommand? _openLegacyFaultEditorCommand;
    public ICommand OpenLegacyFaultEditorCommand => _openLegacyFaultEditorCommand ??= CreateRelayCommand(_ =>
    {
        Navigation.OpenSimulationConditions(ShellNavigationViewModel.SimulationAdvancedConditionsTab);
        if (Navigation.IsSimulationOverviewWorkspace) Navigation.SelectedExperimentTabIndex = 1;
    }, _ => Navigation.IsSimulationOverviewWorkspace && !Navigation.IsModalOverlayOpen);

    private IExecutionConditionsEditor? _executionConditions;
    private IRunTests? _runTests;
    private readonly IConditionsShellModule? _conditionsModule;
    public object? RunTests => _runTests ??= _conditionsModule?.CreateRunTests(this);

    public IExecutionConditionsEditor ExecutionConditions => _executionConditions ??= _conditionsModule?.CreateExecutionConditions(
        Layout, () => CurrentProject, () => _projectLifecycle.Revision, _runtimeDefinitionApplicationWorkflow.CompileConditionTargets,
        () => CanEditExecutionConditions, _runConfirmationPreferences, OnExecutionConditionsApplied) ?? new InactiveExecutionConditionsEditor();

    internal bool CanEditExecutionConditions => !_disposed && !_runQuantityPending && !IsEditLockedByRun && !HasActiveSimulationRun && !IsBatchRunning && !IsConditionBatchRunning;
    internal bool CanRunExecutionTest => HasAutomaticRun && !RuntimeProjection.AutomaticRun.IsActive && CanPressRunButton();
    internal void OnExecutionConditionsApplied() => RaiseCanExecuteChanged(_runWithExecutionConditionsCommand);

    // 이 실행에만 이미지 세트 수량을 적용한다. 레시피 설정값은 그대로 둔다.
    public ICommand RunAllImageSetsCommand => _runAllImageSetsCommand ??= CreateAsyncCommand(
        _ => RunByQuantityAsync(SimulationRunQuantity.AsConfigured, timeLimit: null, recordTiming: false, feedCountOverride: AllImageSetFeedCount, allImages: true),
        _ => AllImageSetFeedCount >= 2 && HasAutomaticRun && CanStartRunControl());

    public ICommand RecordCycleTimingCommand => _recordCycleTimingCommand ??= CreateAsyncCommand(
        _ => RunByQuantityAsync(SimulationRunQuantity.OneCycle, CycleTimingTimeLimit, recordTiming: true),
        _ => HasAutomaticRun && CanStartRunControl());

    // 시안 r43Start: 실행 중 · 일괄 계획 진행 중일 때만 끈다. 자동 실행 정의가 없으면 끄지 않고 누른 뒤 시작 전 확인 창이 이유를 보인다(RunByQuantityAsync).
    // 정의가 있으면 엔진 준비 여부(CanStartRunControl)도 따른다. 준비 전에 눌러 엔진이 거절하는 경로를 만들지 않는다.
    private bool CanPressRunButton() => !_runQuantityPending && (HasAutomaticRun
        ? CanStartRunControl()
        : !IsRunning && !IsBatchRunning && !IsConditionBatchRunning && !IsStartupChoiceVisible && !_isModeTransitioning);

    // 자동 실행 정의가 없을 때의 오류 줄. 동작 스텝이 있는 유닛 시퀀스가 있으면(예: dev.16 이전에 형태 카드로 만들어 저장한 레시피)
    // 그 사실과 [〈유닛〉 시퀀스를 자동 실행으로 정하기]를 보이고, 시퀀스가 없으면 기존 문구(시퀀스를 먼저 만들라는 안내)를 그대로 쓴다.
    private RunCheckItem NoAutomaticRunCheckItem()
    {
        var projectTarget = new RunCheckTarget(RunCheckTargetKind.Project, null, Field: "AutomaticRun");
        if (FindUnitAutomaticRunSequence(CurrentProject) is { UnitId: { } unitId } sequence)
        {
            var unitName = ScreenNames.TryTarget(CurrentProject, unitId) ?? OpenVisionLanguageService.T("ScreenName.UnnamedDevice");
            var stepCount = sequence.Steps.Count(step => step.Action is not (SequenceStepAction.None or SequenceStepAction.Complete));
            return new("NoAutomaticRunUnitSequence", ProjectDocumentDiagnosticSeverity.Error, [unitName, stepCount.ToString(CultureInfo.CurrentCulture)], projectTarget,
                [new RunCheckFix(RunCheckFixKind.SetValue, "UseUnitSequence", [unitName], projectTarget, sequence.Id)],
                $"Simulation.AutomaticRun is not set; unit sequence '{sequence.Id}' can be used.");
        }
        return new("NoAutomaticRun", ProjectDocumentDiagnosticSeverity.Error, [], projectTarget,
            [new RunCheckFix(RunCheckFixKind.GoToTarget, "GoToSequence", [], projectTarget)],
            OpenVisionLanguageService.T("Shell.Run.NeedsAutomaticRun"));
    }

    // 실행 전 점검 [〈유닛〉 시퀀스를 자동 실행으로 정하기]: 그 유닛 시퀀스를 자동 실행 정의로 넣는 정의 변경 한 건(Ctrl+Z로 되돌린다).
    // 누르는 사이 정의가 생겼거나 시퀀스가 바뀌어 같은 시퀀스를 고를 수 없으면 바꾸지 않는다.
    private bool TryUseUnitSequenceAsAutomaticRun(string? sequenceId)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var defined = false;
        if (!_layoutAuthoring.TryApplyDefinitionChange(() =>
            {
                if (sequenceId is null || CurrentProject.Simulation.AutomaticRun is not null || FindUnitAutomaticRunSequence(CurrentProject)?.Id != sequenceId) return;
                CurrentProject.Simulation.AutomaticRun = new AutomaticRunDefinition { SequenceId = sequenceId };
                defined = true;
            }) || !defined) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        return true;
    }

    private bool CanStartRunControl() => !IsStartupChoiceVisible && !_isModeTransitioning
        && _simulationSession.RunControl.CanStartQuantityRun(allowStoppedRestart: Navigation.IsSimulationOverviewWorkspace);

    private SimulationResetRecoveryRequest? TryGetLessonResetRecovery() => TryGetLessonResetRecovery(Lessons?.Restart);

    private SimulationResetRecoveryRequest? TryGetLessonResetRecovery(OpenVisionLab.MachineStudio.Extensibility.StudioLessonRestart? restart)
    {
        if (restart is null || !_simulationSession.RunControl.CanStartNewCycleAfterReset(restart.SequenceId)) return null;

        var document = CurrentProject;
        var path = CurrentProjectPath;
        var identity = new SimulationRuntimeIdentity(document.Id, restart.RuntimeGeneration);
        return IsCurrent() ? new(identity, restart.SequenceId, IsCurrent) : null;

        bool IsCurrent()
        {
            if (_disposed || _isModeTransitioning || IsStartupChoiceVisible || _isApplyingProject
                || !ReferenceEquals(document, CurrentProject) || !string.Equals(path, CurrentProjectPath, StringComparison.OrdinalIgnoreCase)
                || !restart.IsCurrent()
                || FaultManager.HasActiveConditions || FaultManager.IsOperationPending || HasActiveSimulationRun
                || document.Simulation.AutomaticRun?.SequenceId != restart.SequenceId)
                return false;
            var current = _simulationSession.Engine.CurrentSnapshot;
            return current.ProjectId == identity.ProjectId && current.RuntimeGeneration == restart.RuntimeGeneration
                && current.RunMode == SimulationRunMode.Paused && current.ControlOwner == SimulationControlOwner.Definition
                && !current.AutomaticRun.IsActive && current.ResetRetrySequenceId == restart.SequenceId && _conditionsModule?.HasFaults(current) != true
                && current.Sequences.Any(sequence => sequence.SequenceId == restart.SequenceId && sequence.Status == SequenceExecutionStatus.Ready);
        }
    }

    internal readonly StudioUiPreferenceStore _runConfirmationPreferences = StudioUiPreferenceStore.CreateDefault();
    private RelayCommand? _toggleRunConfirmationPreferenceCommand;
    private bool _confirmBeforeRun;

    public ICommand ToggleRunConfirmationPreferenceCommand => _toggleRunConfirmationPreferenceCommand ??= CreateRelayCommand(
        _ => SetRunConfirmationPreference(!ConfirmBeforeRun), _ => !_disposed);

    public bool ConfirmBeforeRun
    {
        get => _confirmBeforeRun;
        set => SetProperty(ref _confirmBeforeRun, value);
    }

    private void SetRunConfirmationPreference(bool value)
    {
        ConfirmBeforeRun = value;
        _runConfirmationPreferences.Update(current => current with { ConfirmBeforeRun = value });
    }

    internal async Task RunByQuantityAsync(SimulationRunQuantity quantity, TimeSpan? timeLimit, bool recordTiming, bool startPausedForStep = false,
        FirstUseAttemptRecord? firstUseAttempt = null, bool fromRunModeOption = false, int? feedCountOverride = null, IRunInputOverride? replay = null,
        ExecutionConditionSource conditionSource = ExecutionConditionSource.None, object? recordedExecutionConditions = null, bool allImages = false,
        Action<string>? onStarted = null)
    {
        if (_runQuantityPending) return;
        _runQuantityPending = true;
        RaiseCanExecuteChanged(_runWithExecutionConditionsCommand);
        RaiseCanExecuteChanged(_runWithoutExecutionConditionsCommand);
        RaiseCanExecuteChanged(_runWithLocalBaselineCommand);
        RaiseCanExecuteChanged(_returnToEditingForRoiCommand);
        try
        {
            await RunByQuantityCoreAsync(quantity, timeLimit, recordTiming, startPausedForStep, firstUseAttempt, fromRunModeOption, feedCountOverride,
                replay, conditionSource, recordedExecutionConditions, allImages, onStarted);
        }
        finally
        {
            _runQuantityPending = false;
            RaiseCanExecuteChanged(_runWithExecutionConditionsCommand);
            RaiseCanExecuteChanged(_runWithoutExecutionConditionsCommand);
            RaiseCanExecuteChanged(_runWithLocalBaselineCommand);
            RaiseCanExecuteChanged(_returnToEditingForRoiCommand);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task RunByQuantityCoreAsync(SimulationRunQuantity quantity, TimeSpan? timeLimit, bool recordTiming, bool startPausedForStep,
        FirstUseAttemptRecord? firstUseAttempt, bool fromRunModeOption, int? feedCountOverride, IRunInputOverride? replay,
        ExecutionConditionSource conditionSource, object? recordedExecutionConditions, bool allImages, Action<string>? onStarted)
    {
        if (IsDesignMode && !IsEditLockedByRun && replay is null && conditionSource != ExecutionConditionSource.Record
            && firstUseAttempt is null && !IsLessonVisible && !SequenceEditor.ResolvePendingStepDraft()) return;

        var lessonRun = Lessons?.BeginRun(quantity == SimulationRunQuantity.OneCycle && !recordTiming && !startPausedForStep);
        var requestedDocument = CurrentProject;
        var executionConditions = replay is not null ? replay.ExecutionOptions : conditionSource switch
        {
            ExecutionConditionSource.Current => ExecutionConditions.Capture(),
            ExecutionConditionSource.Record => recordedExecutionConditions,
            ExecutionConditionSource.LocalBaseline => ExecutionConditions.CaptureLocalBaseline(),
            _ => null
        };
        if (ExecutionConditions.HasMissingTestTarget(executionConditions, requestedDocument))
        {
            ShowToast(OpenVisionLanguageService.T("Sim.RunEvidence.TargetMissing"));
            return;
        }
        bool useLocalResponder = ExecutionConditions.RequestsLocalResponder(executionConditions);
        bool CheckLocalResponder()
        {
            if (!useLocalResponder || ExecutionConditions.CanUseLocalResponder(executionConditions!)) return true;
            StatusMessage = OpenVisionLanguageService.T("Sim.Conditions.LocalResponderUnavailable");
            ShowToast(StatusMessage);
            return false;
        }
        if (!CheckLocalResponder()) return;
        var allowStoppedRestart = Navigation.IsSimulationOverviewWorkspace;
        var restartingStoppedRun = allowStoppedRestart && _simulationSession.RunControl.CanRestartStoppedRun();
        var requestedPath = CurrentProjectPath;
        bool IsCurrentRunRequest() => !_disposed && !_isApplyingProject && ReferenceEquals(requestedDocument, CurrentProject)
            && string.Equals(requestedPath, CurrentProjectPath, StringComparison.OrdinalIgnoreCase)
            && HasAutomaticRun && CanStartRunControl();
        bool IsCurrentStepRequest() => !IsEditLockedByRun && IsCurrentRunRequest();
        bool CanEditStepSettings() => IsCurrentStepRequest() && IsSceneEditable && !IsLessonVisible;
        var lessonRestart = Lessons?.Restart;
        var resetRecovery = quantity == SimulationRunQuantity.OneCycle && !recordTiming && !startPausedForStep && firstUseAttempt is null
            ? TryGetLessonResetRecovery(lessonRestart) : null;
        var trialRun = firstUseAttempt is null ? null
            : InspectionTrials?.BeginRun(firstUseAttempt, quantity == SimulationRunQuantity.OneCycle && !recordTiming && !startPausedForStep);
        if (firstUseAttempt is not null && trialRun is null) return;
        bool isLessonTrial = trialRun?.LessonCameraId is not null;
        var taskTimerRun = resetRecovery is null && quantity == SimulationRunQuantity.OneCycle && !recordTiming
            && !startPausedForStep && firstUseAttempt is null ? _runTools?.BeginTimedRun(requestedDocument) : null;
        var kind = quantity switch
        {
            SimulationRunQuantity.UntilStopped => RunStartKind.Continuous,
            _ when recordTiming => RunStartKind.RecordTiming,
            SimulationRunQuantity.OneCycle => RunStartKind.OneCycle,
            _ => RunStartKind.AsConfigured
        };
        var ngSample = false;
        string? ngCameraId = null;
        var usedAlternateStart = false;
        var reconfirmAfterSettings = false;
        // 차단 창(오류)에서 고쳐 이어 가기(FixedThenRun)를 고르면 점검부터 다시 한다. 반복은 사용자의 단추 누름에서만 일어난다(R5H3).
        while (true)
        {
        var (checkItems, imageSetItems) = await FindRunStartCheckItemsAsync(strict: resetRecovery is not null);
        if (startPausedForStep && !IsCurrentStepRequest()) return;
        if (fromRunModeOption && (kind != RunStartKind.Continuous || HasAutomaticRun) && !IsCurrentRunRequest()) return;
        if (resetRecovery is not null && !resetRecovery.IsCurrent()) return;
        if (useLocalResponder) checkItems = checkItems.Where(item => item.Code != "Camera.ExternalPerRequest").ToArray();
        if (isLessonTrial)
        {
            if (!trialRun!.IsCurrent()) return;
            var cameras = requestedDocument.Layouts.SelectMany(layout => layout.Components)
                .Where(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == trialRun.LessonCameraId)
                .Select(part => part.Id).ToHashSet(StringComparer.Ordinal);
            checkItems = checkItems.Where(item => item.Code != "Camera.ExternalPerRequest"
                || item.Target.Kind != OpenVisionLab.Machine.Simulation.Readiness.RunCheckTargetKind.Component
                || !cameras.Contains(item.Target.Id ?? string.Empty)).ToArray();
        }
        // 자동 실행 정의가 없으면 엔진이 시작할 수 없다. 단추는 켜 두고 오류 항목 하나로 이유를 보인다(창에서 시작은 막힌다).
        if (!HasAutomaticRun) checkItems = [NoAutomaticRunCheckItem(), .. checkItems];
        var blocked = checkItems.Any(item => item.Severity == ProjectDocumentDiagnosticSeverity.Error);
        // 메뉴에서 확인을 꺼 두어도 확인할 항목이나 켜 둔 이상 조건이 있으면 창을 띄운다(ConfirmBeforeRun 값은 바꾸지 않는다).
        if (fromRunModeOption || (startPausedForStep && Navigation.IsSimulationOverviewWorkspace) || kind == RunStartKind.Continuous || restartingStoppedRun || reconfirmAfterSettings || resetRecovery is not null || ConfirmBeforeRun || checkItems.Count > 0 || FaultManager.HasActiveConditions
            || replay is not null || executionConditions is not null)
        {
            var start = BuildRunStartRequest(kind, checkItems, imageSetItems, feedCountOverride, executionConditions, allImages);
            // 재실행할 때는 확인 창에 원 실행과 입력 방식을 밝힌다.
            if (replay is not null)
            {
                var method = replay.MethodText ?? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Replay.Method"), replay.RunLabel);
                start = start with { MethodText = start.MethodText + " · " + method };
                if (replay.LocksFeedCount)
                    start = start with { AlternateText = null, EachNote = null, AllowNgSample = false };
            }
            if (replay?.LocksFeedCount != true && startPausedForStep && !blocked && CanEditStepSettings() && MaterialFlowSettings.CanOpenRunSettingsFromConfirmation)
                start = start with { AllowSettingsChange = true };
            if (resetRecovery is not null)
                start = start with
                {
                    Kind = RunStartKind.NewCycleAfterReset,
                    PrimaryText = lessonRestart!.StartText,
                    AlternateText = null,
                    MethodText = lessonRestart.MethodText
                };
            if (isLessonTrial)
                start = start with
                {
                    MethodText = start.MethodText + " · " + OpenVisionLanguageService.T("Vision.ChipConnBuiltIn"),
                    AlternateText = null
                };
            var choice = RunStartPrompt(start);
            if (replay?.LocksFeedCount == true && (choice.Kind == RunStartChoiceKind.Alternate || choice.NgSample)) return;
            if (startPausedForStep && !IsCurrentStepRequest()) return;
            if (fromRunModeOption && (kind != RunStartKind.Continuous || HasAutomaticRun) && !IsCurrentRunRequest()) return;
            if (choice.Kind == RunStartChoiceKind.ChangeSettings)
            {
                if (!start.AllowSettingsChange
                    || MaterialFlowSettings.OpenRunSettingsFromConfirmation(CanEditStepSettings) is null
                    || !CanEditStepSettings()) return;
                reconfirmAfterSettings = true;
                continue;
            }
            if (isLessonTrial && (choice.Kind == RunStartChoiceKind.Alternate || !trialRun!.IsCurrent())) return;
            if (resetRecovery is not null && (choice.Kind != RunStartChoiceKind.AsRequested || !resetRecovery.IsCurrent())) return;
            if (choice.Kind == RunStartChoiceKind.Cancel) return;
            // 고친 단추가 실행을 이미 시작했으면 이어 가지 않는다.
            if (choice.Kind == RunStartChoiceKind.FixedThenRun) { if (IsRunning) return; continue; }
            // 점검 오류가 하나라도 있으면 시작하지 않는다(spec5 1462).
            if (blocked) return;
            if (fromRunModeOption && choice.Kind == RunStartChoiceKind.AsRequested)
                RunMode = kind switch
                {
                    RunStartKind.Continuous => RunExecutionMode.Continuous,
                    RunStartKind.AsConfigured => RunExecutionMode.Recipe,
                    _ => RunExecutionMode.One
                };
            // 보조 단추(다른 방식)로 시작하면 NG 선택은 무시한다.
            ngSample = HasMaterialHandling && choice.Kind == RunStartChoiceKind.AsRequested && choice.NgSample;
            ngCameraId = ngSample ? choice.NgCameraId : null;
            if (resetRecovery is null && choice.SkipConfirmNextTime) SetRunConfirmationPreference(false);
            if (choice.Kind == RunStartChoiceKind.Alternate)
            {
                usedAlternateStart = true;
                trialRun = null;
                quantity = kind == RunStartKind.OneCycle ? SimulationRunQuantity.AsConfigured : SimulationRunQuantity.OneCycle;
                feedCountOverride = null;
                timeLimit = null;
                recordTiming = false;
                startPausedForStep = false;
            }
        }
        break;
        }

        if (isLessonTrial && !trialRun!.IsCurrent()) return;
        if (!CheckLocalResponder()) return;
        var authoredStart = !useLocalResponder && !isLessonTrial && !RuntimeProjection.AutomaticRun.IsActive
            && !(IsRunMode && RuntimeProjection.ControlOwner == SimulationControlOwner.Manual) ? ReadAuthoredAutomaticStart() : null;
        if (authoredStart is not null && !IsCurrentRunRequest()) return;
        if (authoredStart?.Rejection is { } rejection)
        {
            if (ExecutionConditions.RecipeRequiresLocalResponder())
                rejection = OpenVisionLanguageService.T("Sim.Conditions.LocalResponderRequired");
            StatusMessage = rejection;
            if (ExecutionConditions.RequiresLocalResponder) ShowToast(rejection);
            _runtimeObservabilityJournal.Log("Vision", rejection);
            return;
        }

        _sessionParticipants.InvalidatePendingCommands();
        lessonRun?.Confirmed(quantity == SimulationRunQuantity.OneCycle && !recordTiming && !startPausedForStep, !usedAlternateStart);
        SetRunOutcome(string.Empty);
        TimingChart?.Apply(null); // 새 실행을 시작하면 이전 실행의 타이밍 차트를 비운다.
        _ngSampleAtRunStart = ngSample;
        SetRunCondition(CurrentProject.MaterialFlow.CondId, null);
        // 실행 확인 창을 닫은 뒤 켜져 있는 이상 조건(편집 중에 켜 둔 보류 조건 + 엔진에 걸린 조건). 시작 전 초기화가 엔진 고장을 지우므로 여기서 잡아 두고
        // 시작 명령 직전에 다시 건다(0틱부터 적용). 예전에는 실행이 시작된 뒤에 보내 몇 틱 늦게 걸렸다.
        var runConditions = FaultManager.CaptureObservationStimuli();
        var request = new SimulationRunRequest(quantity, timeLimit,
            (finish, hasTrace) =>
            {
                if (recordTiming && !IsCurrentTimingDocument(requestedDocument)) return;

                var key = finish switch
                {
                    SimulationRunFinish.TimedOut => "Shell.Run.TimedOut",
                    SimulationRunFinish.Completed when recordTiming && hasTrace => "Shell.Run.TimingRecorded",
                    SimulationRunFinish.Completed => "Shell.Run.Completed",
                    _ => null
                };
                if (key is not null) SetRunOutcome(OpenVisionLanguageService.T(key), setStatus: true);
                if (hasTrace || key == "Shell.Run.TimingRecorded")
                    PublishCompletedRunTiming(requestedDocument, key == "Shell.Run.TimingRecorded", hasTrace);
                if (!_disposed && taskTimerRun is not null)
                    _runTools!.MarkTimedRunCompleted(taskTimerRun, CurrentProject,
                        ((ISimulationRunRecordSource)_simulationSession.Engine).LastTerminalRun, finish == SimulationRunFinish.Completed);
                if (!_disposed)
                    lessonRun?.Finished(finish == SimulationRunFinish.Completed &&
                        !_simulationSession.Engine.CurrentSnapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Faulted));
            }, ngSample, ngCameraId, startPausedForStep,
            // 한 걸음씩 시작 경로도 훅을 호출하므로 비전 조건은 항상 보내고, 세션 강제값은 기존대로 자동 시작에서만 보낸다.
            BeforeAutomaticStart: startPausedForStep
                ? async token => { await SendVisionConditionsAsync(token); await FaultManager.ApplyRunConditionsAsync(runConditions, _simulationSession.Engine.CurrentSnapshot, token); }
                : async token => { await SendVisionConditionsAndForcesAsync(token); await FaultManager.ApplyRunConditionsAsync(runConditions, _simulationSession.Engine.CurrentSnapshot, token); },
            FeedCount: feedCountOverride,
            Started: () =>
            {
                var id = ((ISimulationRunRecordSource)_simulationSession.Engine).ActiveRunId;
                if (taskTimerRun is not null && quantity == SimulationRunQuantity.OneCycle && !recordTiming && !startPausedForStep)
                    _runTools!.MarkTimedRunStarted(taskTimerRun, CurrentProject, id, _simulationSession.Engine.CurrentSnapshot.RuntimeGeneration);
                if (trialRun is not null && id is not null && ReferenceEquals(requestedDocument, CurrentProject)
                    && string.Equals(requestedPath, CurrentProjectPath, StringComparison.OrdinalIgnoreCase))
                    trialRun.Started(id);
                if (id is not null && !usedAlternateStart && ReferenceEquals(requestedDocument, CurrentProject))
                    onStarted?.Invoke(id);
                lessonRun?.Started(id);
            },
            CaptureCondition: RunConditionValues(),
            ExecutionOptions: executionConditions,
            UseLocalExternalResponder: useLocalResponder,
            PrepareExternalInspection: isLessonTrial ? trialRun!.PrepareAsync : null,
            ResetRecovery: resetRecovery,
            AuthoredAutomaticStart: authoredStart,
            AllowStoppedRestart: restartingStoppedRun,
            PrepareRuntimeDefinition: replay is null ? null : () => ApplyReplayRuntimeDefinitionAsync(replay, requestedDocument));
        try
        {
            await _simulationSession.RunControl.RunAsync(request);
        }
        finally
        {
            trialRun?.Finished();
        }
    }

    internal async Task SendVisionConditionsAndForcesAsync(CancellationToken cancellationToken)
    {
        await SendVisionConditionsAsync(cancellationToken);
        await ApplySessionForcesBeforeRunAsync(cancellationToken);
    }


    // 마지막으로 엔진에 보낸 비전 응답 조건이 기본값이 아니었는지. 기본값으로 되돌린 뒤 한 번은 보내 엔진의 이전 값을 지우는 데 쓴다.
    private bool _visionConditionsSentNonDefault;

    // 자동 실행을 시작할 때의 비전 응답 조건 값. 알람 띠가 "시작 때 이상 조건이 켜져 있었는지"를 보이는 데 쓴다.
    internal VisionConditionsSnapshot? _visionConditionsAtRunStart;

    // R6B0: 이번 실행을 실행 확인 창의 "NG 샘플로 투입"으로 시작했는지. 실행 기록과 결과 창 첫머리 한 줄에만 쓰며 레시피 · 확인 창 상태에는 남기지 않는다.
    private bool _ngSampleAtRunStart;

    // 실행 시작 때의 촬영 조건 · 일괄 ID. 실행 기록에만 쓴다.
    private string? _condIdAtRunStart, _condNameAtRunStart, _batchIdAtRunStart;

    // 기준 조건 단독이면 CondId · CondName은 null로 둔다(기록 바이트가 옛 형식과 같게). 아니면 id에 맞는 조건, 없으면 첫 조건.
    internal void SetRunCondition(string? condId, string? batchId)
    {
        var conditions = CurrentProject.Conditions;
        _batchIdAtRunStart = batchId;
        if (conditions is null || CaptureConditionDefinition.IsBaselineOnly(conditions)) { _condIdAtRunStart = _condNameAtRunStart = null; return; }
        var condition = conditions.FirstOrDefault(c => c.Id == condId) ?? conditions[0];
        _condIdAtRunStart = condition.Id;
        _condNameAtRunStart = condition.Name;
    }

    // SetRunCondition이 정한 조건의 값. 기준 조건 단독이면 _condIdAtRunStart가 null이라 null(엔진에 편차 없음).
    internal CaptureConditionValues? RunConditionValues() =>
        _condIdAtRunStart is null ? null : CurrentProject.Conditions?.FirstOrDefault(c => c.Id == _condIdAtRunStart)?.V;

    private MachineRunRecord WithRunCondition(MachineRunRecord record) =>
        (_condIdAtRunStart, _condNameAtRunStart, _batchIdAtRunStart) is (null, null, null)
            ? record
            : record with { CondId = _condIdAtRunStart, CondName = _condNameAtRunStart, BatchId = _batchIdAtRunStart };

    // 비전 응답 조건을 실행 시작 직전에 내장 카메라에 보낸다. 기본값은 이전에 비기본값을 보낸 적이 없으면 보내지 않는다. 거부돼도 실행 시작은 막지 않는다.
    private async Task SendVisionConditionsAsync(CancellationToken cancellationToken)
    {
        _visionConditionsAtRunStart = FaultManager?.VisionConditions?.Snapshot();
        FaultManager?.VisionConditions?.SetRunInRecipe(true);
        InspectionLink?.Refresh(Extensibility.StudioInspectionRefresh.Status);
        if (FaultManager?.VisionConditions is not { } visionConditions) return;
        var conditions = visionConditions.ToCameraConditions();
        if (conditions.IsDefault && !_visionConditionsSentNonDefault) return;

        var result = await _simulationSession.Engine.EnqueueCommandAsync(new SetVisionResponseConditionsCommand(conditions), cancellationToken);
        if (!result.IsAccepted)
        {
            _runtimeObservabilityJournal.Log("Project", $"Vision response conditions rejected · {result.ErrorCode}: {result.Detail}");
            return;
        }

        _visionConditionsSentNonDefault = !conditions.IsDefault;
    }

    // 대기 중 걸어 둔 세션 강제값을 자동 실행을 시작하기 직전에 엔진에 보내고 건수를 알린다.
    private async Task ApplySessionForcesBeforeRunAsync(CancellationToken cancellationToken)
    {
        var count = await DigitalIo.ApplySessionForcesAsync(cancellationToken);
        if (count > 0)
        {
            ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunCheck.Context.Forced"), count));
        }
    }

    // 검사 연동이 외부 결과 대기도 3D 높이 맵도 아니면 내장 판정이다(실행 전 점검 안내 · 이미지 고르기 창 안내가 같은 조건을 쓴다).
    private bool IsFirstUseBuiltInExample => CurrentProject.BuiltInFirstUseExample
        && CurrentProject.Devices.Where(device => device.Camera is not null).Select(device => device.Camera!.Inspection?.Provider)
            .SequenceEqual([CameraInspectionProvider.BuiltIn]);

    private bool IsBuiltInJudgment => IsFirstUseBuiltInExample
        || InspectionLink is not { WaitsForResult: true } and not { UsesHeightMap: true };

    private RunCheckItem? MissingModuleRunCheck()
    {
        var project = CurrentProject;
        if (SequenceStepHandlers.RequiresWaitExtension(project)) return Required("SafetyModuleRequired");
        if (!AcquisitionRuntime.ExternalInspectionAvailable && AcquisitionRuntime.RequiresExternalInspection(project))
            return Required("ExternalInspectionModuleRequired");
        if (AcquisitionRuntime.RequiresModule(project)) return Required("AcquisitionModuleRequired");
        if (DeviceRuntimes.RequiresTransferModule(project)) return Required("SemiconductorModuleRequired");

        static RunCheckItem Required(string code) => new(code, ProjectDocumentDiagnosticSeverity.Error, [],
            new RunCheckTarget(RunCheckTargetKind.Project, null), [], OpenVisionLanguageService.T("RunCheck." + code));
        if (MaterialFlowRuntimeProviders.GetRequirement(project, project.Simulation.ActiveLayoutId) is not { } requirement) return null;
        var sequence = project.Sequences.FirstOrDefault(item => item.Steps.Any(step => step.Id == requirement.TargetId));
        var target = sequence is not null
            ? new RunCheckTarget(RunCheckTargetKind.Step, requirement.TargetId, sequence.Id)
            : project.Layouts.SelectMany(layout => layout.Components).Any(component => component.Id == requirement.TargetId)
                ? new RunCheckTarget(RunCheckTargetKind.Component, requirement.TargetId)
                : new RunCheckTarget(RunCheckTargetKind.Project, null);
        string caption = sequence is not null
            ? ScreenNames.Step(project, sequence.Id, requirement.TargetId)
            : ScreenNames.TryTarget(project, requirement.TargetId) ?? OpenVisionLanguageService.T("MaterialFlow.SettingsTitle");
        IReadOnlyList<RunCheckFix> fixes = (target.Kind is RunCheckTargetKind.Step or RunCheckTargetKind.Component)
            ? [new RunCheckFix(RunCheckFixKind.GoToTarget, "GoToTarget", [], target)]
            : [];
        string feature = OpenVisionLanguageService.T($"RunCheck.MaterialHandlingFeature.{requirement.Feature}");
        return new("MaterialHandlingRequired", ProjectDocumentDiagnosticSeverity.Error, [feature, caption], target, fixes, requirement.Detail);
    }

    // 기존 실행 전 점검(RecipeConnectionSimulationWorkflow.FindReadinessDialogItems)과 같은 기준: 점검 보강이 던져도 실행 시작은 막지 않고 같은 로그만 남긴다.
    private async Task<(IReadOnlyList<OpenVisionLab.Machine.Simulation.Readiness.RunCheckItem> Items, IReadOnlyList<OpenVisionLab.Machine.Simulation.Readiness.RunCheckItem> ImageSetItems)> FindRunStartCheckItemsAsync(bool strict = false)
    {
        var missingModule = MissingModuleRunCheck();
        try
        {
            // 런타임 정의를 아직 적용하지 않았으면(레시피를 고친 뒤 첫 실행) 적용 때와 같은 입력으로 미리 컴파일해, 거부될 이유를 점검 항목으로 올린다.
            // 예전에는 점검 창을 지난 뒤에야 거부되어 알림 한 줄로만 보였다(역할 실습 2회차 후속). 이미 적용된 정의는 컴파일이 통과한 것이라 다시 하지 않는다.
            var compilation = RequiresRuntimeApplication ? _runtimeDefinitionApplicationWorkflow.Compile(CurrentProject) : null;
            var items = compilation is { IsSuccess: false }
                ? RuntimeDefinitionRejectionText.WithReasons(CurrentProject,
                    OpenVisionLab.Machine.Simulation.Readiness.RunCheckItemBuilder.Build(CurrentProject, compilation, CameraInspectionSlotOf), compilation.Errors)
                : OpenVisionLab.Machine.Simulation.Readiness.RunCheckItemBuilder.Build(CurrentProject, CameraInspectionSlotOf);
            if (missingModule is not null) items = [missingModule, .. items];
            var imageSetItems = await FindImageInputItemsAsync();
            var captureItems = await FindCaptureFitItemsAsync(strict);
            // 확장 칸에 지금 없는 모듈의 값은 안내 없이 저장할 때 그대로 둔다(사용자 결정 2026-12-09: 공개판에서 보이지 않는 보존).
            return (captureItems.Count == 0 && imageSetItems.Count == 0 ? items : [.. items, .. captureItems, .. imageSetItems], imageSetItems);
        }
        catch (Exception exception) when (!strict && exception is not (OutOfMemoryException or OperationCanceledException))
        {
            _runtimeObservabilityJournal.Log("Project", $"Run check items skipped · {exception.GetType().Name}: {exception.Message}");
            return (missingModule is null ? [] : [missingModule], []);
        }
    }

    private CancellationTokenSource? _runStartCaptureCheckCancellation;

    // 촬영 때 제품 자리 점검(spec5 R5K1 · R5Q7 · R5ZC0). 시퀀스마다 격리 드라이런을 돌리므로 프로젝트 복사본으로 백그라운드에서 한 번에 하나씩 돌리고, 실패해도 실행 시작은 막지 않는다.
    // 새 점검이 시작되면 앞 점검은 취소한다(시작 지연은 드라이런 길이만큼이며, 이 값은 따로 재지 않았다).
    private async Task<IReadOnlyList<OpenVisionLab.Machine.Simulation.Readiness.RunCheckItem>> FindCaptureFitItemsAsync(bool strict)
    {
        _runStartCaptureCheckCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _runStartCaptureCheckCancellation = cancellation;
        try
        {
            var copy = _lastGoodRecipeStore.Load(_lastGoodRecipeStore.Serialize(CurrentProject));
            // 실행(BuildRuntimeConfiguration)과 같이 등록 높이 자산을 저장 폴더에서 읽어, 높이 기준 카메라가 있는 시퀀스도 점검한다.
            var heightReader = new RegisteredHeightAssetReader(CurrentProjectPath);
            // 촬영 자리 점검은 분석 모듈이 맡는다. 모듈이 없으면(공개판) 이 점검 항목이 없다.
            if (OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<OpenVisionLab.Machine.Simulation.Readiness.ICaptureFitCheck>() is not { } captureFit) return [];
            return await Task.Run(() => captureFit.CheckAsync(
                copy, cancellation.Token, heightReader.Read, heightReader.ReadGeneratedRaster), cancellation.Token);
        }
        catch (Exception exception) when (!strict && exception is not OutOfMemoryException)
        {
            _runtimeObservabilityJournal.Log("Project", $"Run capture-fit check skipped · {exception.GetType().Name}: {exception.Message}");
            return [];
        }
        finally
        {
            if (ReferenceEquals(_runStartCaptureCheckCancellation, cancellation)) _runStartCaptureCheckCancellation = null;
        }
    }

    // 고치기는 레이아웃 편집 이력 한 건으로 묶어 Ctrl+Z 한 번에 되돌린다. 다시 점검은 창이 떠 있는 동안 이미지 세트 항목(비동기 계산)을 처음 결과로 유지한다.
    private RunStartRequest BuildRunStartRequest(RunStartKind kind, IReadOnlyList<OpenVisionLab.Machine.Simulation.Readiness.RunCheckItem> checkItems,
        IReadOnlyList<OpenVisionLab.Machine.Simulation.Readiness.RunCheckItem> imageSetItems, int? feedCountOverride = null,
        object? executionConditions = null, bool allImages = false)
    {
        var manual = (IsRunMode && !_runtimeDefinitionDirty && RuntimeProjection.ControlOwner == SimulationControlOwner.Manual)
            || !CurrentProject.Sequences.Any(sequence => sequence.Id == ActiveSequenceId);
        var materialFlow = CurrentProject.MaterialFlow;
        var runUnits = CurrentProject.Stations.SelectMany(station => station.Units).ToArray();
        var allStationaryJigs = !manual && materialFlow.Enabled && runUnits.Length > 0 && runUnits.All(unit =>
            OpenVisionLab.Machine.Sequence.Authoring.UnitSequenceGenerator.FindGeneratedFixedJigRobot(CurrentProject, unit.Id) is not null);
        int? ConfiguredCount(MaterialFlowDefinition flow) => allStationaryJigs
            ? Math.Min(flow.TotalFeedCount ?? runUnits.Length, runUnits.Length) : flow.TotalFeedCount;
        // 투입 장치가 없으면 큰 단추 글자는 "사이클 1회"(spec5 R5ZT0).
        int lanes = manual ? 1 : MaterialFlowRuntimeProviders.FeedLaneCount(CurrentProject);
        string Total(string key, int each) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), (long)lanes * each);
        var oneCycleText = lanes > 1 ? Total("Shell.Run.LaneButton", 1)
            : OpenVisionLanguageService.T(materialFlow.Enabled ? "Shell.Run.Dialog.OneCycleButton" : "Shell.Run.OneCycleNoFeed");
        // 투입 개수가 정해지지 않은 설정은 RunAsConfiguredOptionText와 같이 개수 없는 "설정대로 실행"으로 쓴다.
        var countKey = allImages ? "Shell.Run.AllImageSetsButton"
            : materialFlow.Enabled ? "Shell.Run.Dialog.FeedOverride" : "Shell.Run.Dialog.RepeatOverride";
        var asConfiguredText = feedCountOverride is { } count
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(countKey), count)
            : RunStartFeedLines.AsConfiguredCaption(materialFlow, ConfiguredCount(materialFlow));
        // 시안 r5r10Top · R5ZT0: 보조 실행 [설정대로 실행 (n)]은 1사이클 창에서 설정 수량이 2 이상일 때만 둔다(개수를 정하지 않았으면 둔다).
        // 설정대로 창에는 보조 실행이 없다. 1개만 보려면 실행 단추 메뉴의 1사이클 실행을 쓴다.
        int? asConfiguredCount = feedCountOverride
            ?? (materialFlow.Enabled ? ConfiguredCount(materialFlow) : materialFlow.TotalFeedCount ?? RunStartFeedLines.DefaultRepeatCount);
        if (lanes > 1 && !allImages && asConfiguredCount is int perLane)
            asConfiguredText = Total(feedCountOverride.HasValue ? "Shell.Run.Dialog.FeedOverride" : "Shell.Run.Dialog.AsConfigured", perLane);
        var oneCycleAlternate = asConfiguredCount is <= 1 ? null : asConfiguredText;
        var (primary, alternate, method) = kind switch
        {
            RunStartKind.OneCycle => (oneCycleText, oneCycleAlternate, "Shell.Run.Dialog.MethodOneCycle"),
            RunStartKind.AsConfigured => (asConfiguredText, (string?)null, "Shell.Run.Dialog.MethodAsConfigured"),
            RunStartKind.Continuous => (OpenVisionLanguageService.T("Shell.Run.Continuous"), (string?)null, "Shell.Run.ContinuousOptionConfirm"),
            _ => (OpenVisionLanguageService.T("Shell.Run.Dialog.TimingButton"), (string?)null, "Shell.Run.Dialog.MethodTiming")
        };
        var scopeText = OpenVisionLanguageService.T(manual ? "R24.ManualRunScope" : "R24.WholeEquipment");
        var methodText = feedCountOverride.HasValue ? asConfiguredText : OpenVisionLanguageService.T(method);
        if (lanes > 1 && kind is RunStartKind.OneCycle or RunStartKind.RecordTiming)
        {
            if (kind == RunStartKind.RecordTiming) primary = Total("Shell.Run.LaneTiming", 1);
            methodText = RunStartFeedLines.LaneSummary(lanes, 1);
        }
        // 점검 오류가 있으면 차단 창(시작 단추 없음), 없으면 확인 창.
        // shortcut: 촬영 제품 자리 경고는 고친 뒤 드라이런을 다시 돌리지 않고(UI 멈춤) 적용한 고칠 길의 항목만 뺀다. 그 값이 다른 촬영 경고에 영향을 주면 다음 실행 전 점검에서 잡힌다.
        var captureItems = checkItems.Where(item => OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<OpenVisionLab.Machine.Simulation.Readiness.ICaptureFitCheck>()?.IsCaptureFitWarning(item) == true).ToArray();
        var fixedCaptureKeys = new HashSet<string>();
        // shortcut: 생성 세트로 바꾼 AI 생성 엔진 경고도 같은 방식으로 그 항목만 뺀다(점검을 다시 돌리지 않는다).
        var fixedImageSetKeys = new HashSet<string>();
        var checkDocument = CurrentProject;
        var checkList = new RunCheckListViewModel(checkItems.Any(item => item.Severity == ProjectDocumentDiagnosticSeverity.Error) ? RunCheckListMode.Blocking : RunCheckListMode.Confirm, checkItems,
            fix =>
            {
                if (fix.Code is "MountScanCamera" or "MountScanJig" or "RemoveUnusedExit" or "OpenScanCameraMountSettings" or "OpenScanJigMountSettings"
                    && !ReferenceEquals(checkDocument, CurrentProject)) return false;
                bool applied = TryApplyRunCheckFix(fix);
                if (applied && fix.Kind != OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.GoToTarget)
                    foreach (var item in captureItems.Where(item => item.Fixes.Any(candidate => candidate.Kind == fix.Kind && candidate.Code == fix.Code && candidate.Target == fix.Target && candidate.Value == fix.Value)))
                        fixedCaptureKeys.Add(item.Key);
                if (applied && fix.Code == "UseGeneratedSet")
                    foreach (var item in imageSetItems.Where(item => item.Fixes.Any(candidate => candidate.Code == fix.Code && candidate.Target == fix.Target)))
                        fixedImageSetKeys.Add(item.Key);
                return applied;
            },
            () =>
            {
                var rebuilt = OpenVisionLab.Machine.Simulation.Readiness.RunCheckItemBuilder.Build(CurrentProject, CameraInspectionSlotOf);
                if (MissingModuleRunCheck() is { } missingModule) rebuilt = [missingModule, .. rebuilt];
                var stillOpen = captureItems.Where(item => !fixedCaptureKeys.Contains(item.Key));
                return [.. rebuilt, .. stillOpen, .. imageSetItems.Where(item => !fixedImageSetKeys.Contains(item.Key))];
            },
            fixBlock: () => IsRunning ? RunCheckFixBlock.Running : IsSceneEditable ? RunCheckFixBlock.None : RunCheckFixBlock.EditLocked,
            componentName: id => RunCheckListViewModel.ArgumentName(CurrentProject, id),
            canNavigate: CanNavigateSequenceReadinessTarget);
        // R499 ①: 이상 조건 응답 지연이 응답 제한 이상이면 경고 줄과 단추 둘. 실행은 막지 않는다.
        var defaultDelayText = VisionResponseConditionsViewModel.DefaultDelaySeconds.ToString("0.#", CultureInfo.CurrentCulture);
        RunStartDelayLimitNote? delayLimitNote = null;
        if (RunStartConditionLines.DelayLimit(CurrentProject, FaultManager.VisionConditions.DelaySeconds, VisionResponseConditionsViewModel.DefaultDelaySeconds) is { } delayLimit)
        {
            string? limitText = null, resetText = null;
            Func<bool>? setLimit = null;
            Action? resetDelay = null;
            if (delayLimit.LimitFix is { } limitFix)
            {
                limitText = RunCheckListViewModel.BuildFixCaption(limitFix);
                setLimit = () => TryApplyRunCheckFix(limitFix);
            }
            if (delayLimit.CanResetDelay)
            {
                resetText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R499.ResetDelay"), defaultDelayText);
                resetDelay = () => FaultManager.VisionConditions.DelayText = VisionResponseConditionsViewModel.DefaultDelaySeconds.ToString("0.#", CultureInfo.InvariantCulture);
            }
            delayLimitNote = new RunStartDelayLimitNote(RunStartConditionLines.DelayLimitText(delayLimit), limitText, setLimit, resetText, resetDelay);
        }
        var detailsDocument = CurrentProject;
        IReadOnlyList<string> ConditionLines() =>
            [.. FaultManager.DescribeRunConditions(), .. ExecutionConditions.Describe(detailsDocument, executionConditions)];
        IReadOnlyList<RunStartDetailRow>? BuildDetails()
        {
            if (!ReferenceEquals(detailsDocument, CurrentProject)) return [];
            var flow = detailsDocument.MaterialFlow;
            var configuredCount = feedCountOverride ?? ConfiguredCount(flow);
            var configuredFeedText = !flow.Enabled ? OpenVisionLanguageService.T("R24.NoFeed")
                : configuredCount is { } feedCount ? RunStartFeedLines.FeedCount(feedCount)
                : OpenVisionLanguageService.T("R24.UnlimitedFeed");
            var singleCycle = kind is RunStartKind.OneCycle or RunStartKind.RecordTiming;
            var feedText = !manual && singleCycle && flow.Enabled
                ? RunStartFeedLines.FeedCount(1)
                : configuredFeedText;
            var ngText = (HasMaterialHandling ? flow.NgSampleRule : null) switch
            {
                NgSampleRule.Every3 => OpenVisionLanguageService.T("Shell.Run.Dialog.NgEvery3") + " " + OpenVisionLanguageService.T("Shell.Run.Dialog.NgSampleGloss"),
                NgSampleRule.Random20 => OpenVisionLanguageService.T("Shell.Run.Dialog.NgRandom20") + " " + OpenVisionLanguageService.T("Shell.Run.Dialog.NgSampleGloss"),
                _ => OpenVisionLanguageService.T("RunCheck.Context.NgSampleNone")
            };
            var feedNote = kind == RunStartKind.OneCycle && flow.Enabled && configuredCount is { } total
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.FeedNote"), total)
                : RunStartFeedLines.RepeatNote(flow, kind);
            if (lanes > 1 && configuredCount is int each)
            {
                feedText = RunStartFeedLines.LaneSummary(lanes, singleCycle ? 1 : each);
                feedNote = singleCycle && each > 1 ? asConfiguredText : null;
            }
            var detailTarget = lanes > 1 && singleCycle ? $"{scopeText} · {oneCycleText}"
                : !manual && singleCycle
                ? $"{scopeText} · {OpenVisionLanguageService.T(flow.Enabled ? "Shell.Run.Dialog.MethodOneCycle" : "Shell.Run.OneCycleNoFeed")}"
                : feedCountOverride.HasValue ? $"{scopeText} · {methodText}" : RunTargetText;
            if (!manual && kind == RunStartKind.OneCycle && flow.Enabled && configuredCount is null)
                feedNote = $"{RunStartFeedLines.AsConfiguredCaption(flow)} · {configuredFeedText}";
            return
            [
                .. RunStartDetails.RecipeChanges(manual ? null : _projectLifecycle.ReadSavedRecipe(), detailsDocument),
                new(OpenVisionLanguageService.T("Shell.Run.Dialog.DetailTarget"), detailTarget),
                new(OpenVisionLanguageService.T("Shell.Run.Dialog.DetailFeed"), feedText + " · " + ngText, feedNote),
                .. RunStartDetails.Build(detailsDocument, manual ? null : ActiveSequenceId,
                    ProjectRevisionText, ProjectSaveStateText, ConditionLines(),
                    !IsBuiltInJudgment || InspectionTrials is { IsRunActive: true })
            ];
        }

        return new RunStartRequest(kind, primary, alternate, scopeText,
            methodText, checkItems.Count > 0 ? checkList.HeadlineText : null,
            BuildDetails()!,
            CurrentProject.Devices.Where(device => device.Kind == DeviceKind.Camera).Select(device => new RunStartCameraOption(device.Id, ScreenNames.Device(CurrentProject, device.Id))).ToArray(),
            checkItems.Count > 0 ? checkList : null,
            ConditionLines(), FaultManager.RunDelayWarning(), executionConditions is null ? FaultManager.ClearRunConditions : null,
            RunStartFeedLines.ImageSetNote(CurrentProject, kind), _conditionsModule is null ? null : () => Navigation.OpenSimulationConditions(),
            EachNote: HasMaterialHandling && !feedCountOverride.HasValue
                ? RunStartEachNoteBuilder.BuildForRunStart(materialFlow, RunStartEachNoteBuilder.CameraIds(CurrentProject).Count, kind, SetEachFeedCount)
                : null,
            ExternalTrigger: RunStartFeedLines.HasExternalTriggerStep(CurrentProject) ? new RunStartExternalTrigger(CurrentProject.Simulation.AutoTrigger != false, SetAutoTrigger) : null,
            DelayLimit: delayLimitNote,
            NgSampleSynthNote: HasMaterialHandling ? RunStartFeedLines.NgSampleSynthNote(CurrentProject) : null,
            RefreshDetails: BuildDetails, AllowNgSample: HasMaterialHandling);
    }

    // R5ZW3 [투입 n개로]: 레시피 투입 수량만 정의 변경 한 건(Ctrl+Z 한 번)으로 바꾼다. 편집이 잠겨 있으면 바꾸지 않고 false.
    private bool SetEachFeedCount(int count)
    {
        var applied = false;
        if (!_layoutAuthoring.TryApplyDefinitionChange(() => { CurrentProject.MaterialFlow.TotalFeedCount = count; applied = true; }) || !applied) return false;
        MarkProjectChanged();
        return true;
    }

    // R5ZT7 [이미지 소스를 생성 세트로]: 이 레시피의 마지막 생성 세트(앱 데이터에 확정 상태가 없다)를 카메라 소스로 바꾼다. ApplySetToCamera와 같은 변경이고 정의 변경 한 건이다.
    // 쓸 세트가 없으면 그 카메라를 고른 뒤 세트 만들기 창만 연다(생성은 비동기로 시작되어 아직 고친 것이 아니므로 false).
    internal bool TryUseGeneratedSet(OpenVisionLab.Machine.Simulation.Readiness.RunCheckTarget target)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var deviceId = target.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckTargetKind.Component
            ? CurrentProject.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.Id == target.Id)?.BehaviorBindingId
            : target.Id;
        if (CurrentProject.Devices.FirstOrDefault(device => device.Id == deviceId && device.Kind == DeviceKind.Camera)?.Camera is not { } camera) return false;
        if (CurrentProject.ImageSets?.LastOrDefault(set => set is not null && set.Origin == ImageSetOrigin.Generated) is not { } generated)
        {
            Camera.SelectCameraCommand.Execute(deviceId);
            if (Camera.SelectedCameraId == deviceId && Camera.ImageSets is { } sets && sets.OpenCreateDialogCommand.CanExecute(null)) sets.OpenCreateDialogCommand.Execute(null);
            return false;
        }
        var applied = false;
        if (!_layoutAuthoring.TryApplyDefinitionChange(() =>
        {
            camera.ImageSetId = generated.Id;
            camera.NumericalInput = null;
            camera.SingleImageSource = null;
            camera.Generator = null;
            applied = true;
        }) || !applied) return false;
        Camera.ImageSourceEditor.RefreshSourceKind();
        Camera.ImageSets?.RefreshSourceState();
        return true;
    }

    // 실행 전 점검 창과 알람 띠의 고칠 단추가 같이 쓰는 적용 길. SetValue는 정의 변경 한 건, 그 밖은 TryApplyRobotRunCheckFix가 편집 한 건으로 묶는다.
    internal bool TryApplyRunCheckFix(OpenVisionLab.Machine.Simulation.Readiness.RunCheckFix fix)
    {
        if (fix.Kind == RunCheckFixKind.RemoveComponent && fix.Code == "RemoveUnusedExit")
            return !IsEditLockedByRun && fix.Target is { Kind: RunCheckTargetKind.Component, Id: { } exitId }
                && _layoutAuthoring.TryRemoveUnusedExit(exitId);
        if (fix.Code is "MountScanCamera" or "MountScanJig")
            return !IsEditLockedByRun && fix.Target is { Kind: RunCheckTargetKind.Component, Id: { } cameraId }
                && fix.Value is { } stageId && _layoutAuthoring.TryRepairScanCarrier(cameraId, stageId, fix.Code == "MountScanJig");
        if (fix.Code == "UseGeneratedSet") return TryUseGeneratedSet(fix.Target);
        if (fix.Code == "UseUnitSequence") return TryUseUnitSequenceAsAutomaticRun(fix.Value);
        if (fix.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.RestoreLastGood) return TryRestoreLastGoodRecipe();
        if (fix.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.SendInput) return fix.Value is { Length: > 0 } id && DigitalIo.ForceInputOn(id);
        // R5Z2: 카메라 속성의 장착 칸에서 "고정"을 고르는 것과 같은 길(ReleaseMount)로 장착을 푼다. SetValue처럼 정의 변경 한 건이라 Ctrl+Z 한 번에 되돌린다. 지그는 건드리지 않는다.
        if (fix.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.ReleaseCameraMount)
        {
            var cameraDevice = fix.Value is { Length: > 0 } cameraId ? CurrentProject.Devices.FirstOrDefault(device => device.Id == cameraId && device.Camera is not null) : null;
            // 그사이 프로젝트가 바뀌어 이미 축에 장착돼 있지 않으면 적용하지 않는다(ReleaseMount는 호출 때 기하를 바꾸므로 미리 본다).
            if (cameraDevice?.Camera is not { } mountedCamera || string.IsNullOrEmpty(mountedCamera.Geometry is { } geometry ? geometry.AxisId : mountedCamera.NumericalInput?.AxisId)) return false;
            var released = false;
            return _layoutAuthoring.TryApplyDefinitionChange(() => released = CameraCommissioningViewModel.ReleaseMount(CurrentProject, cameraDevice)) && released;
        }
        var applied = false;
        if (fix.Kind != OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.SetValue) return TryApplyRobotRunCheckFix(fix);
        // 값 자동 고치기는 확장 모듈이 맡는다. 모듈이 없으면(공개판) 점검 목록 · 알람 띠가 이 단추를 만들지 않으므로 여기 오지 않는다.
        if (!OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixApplier.IsAvailable) return false;
        // 스텝 값(촬영 레시피 · 제한 시간 등)이나 촬영 묶음 위치만 고치는 단추는 그 스텝만 바꾸고 시퀀스 자동 생성을 돌리지 않는다(I 3장 2번:
        // [촬영 레시피를 …(으)로 후 실행]이 다시 만들기를 일으켜 손으로 만든 재검사 경로를 지웠다). 편집 1건이라 Ctrl+Z 한 번에 돌아간다.
        if (fix.Target.Kind == RunCheckTargetKind.Step || fix.Target is { Kind: RunCheckTargetKind.Unit, Field: "MoveCaptureBeforeExit" })
        {
            if (!_layoutAuthoring.TryCommitSequenceEdit(() => applied = OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixApplier.TryApply(CurrentProject, fix)) || !applied) return false;
            MarkProjectChanged();
            RefreshDefinitionPresentation(null);
            return true;
        }
        // 역할 실습 R2(2026-12-06) 결함 1: 아래 확정은 자동 생성이 켜진 유닛을 저절로 다시 만든다. 저절로 다시 만들기는 사용자 스텝을 지키지만, 생성기가 더 만들지 않는
        // 생성 스텝은 지운다([로봇 B 검사 셀에서 받기]가 고정 지그 로봇 셀의 로봇 스텝 15개를 묻지 않고 지웠다). 복사본으로 미리 계산해 지워질 스텝이 있으면 먼저 묻는다.
        // 취소하면 아무것도 바꾸지 않는다.
        return _layoutAuthoring.TryApplyDefinitionChange(() => applied = OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixApplier.TryApply(CurrentProject, fix), includeStations: false, confirm: () =>
        {
            var preview = UnitSequenceGenerationWorkflow.PreviewAfterChange(CurrentProject, trial => OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixApplier.TryApply(trial, fix));
            if (preview is null)
            {
                ShowToast(OpenVisionLanguageService.T("Seq.GenPreviewFailed"));
                return false;
            }
            return preview.RemovedStepNames.Count == 0
                || RunCheckFixRegenerationPrompt(RunCheckListViewModel.BuildFixCaption(fix, id => RunCheckListViewModel.ArgumentName(CurrentProject, id)), preview);
        }) && applied;
    }

    // 역할 실습 R2(SPI, 2026-12-06): [유닛 설정] [적용]도 확정 때 자동 생성이 켜진 유닛을 저절로 다시 만든다. 고정 지그를 "고정 바닥"으로 바꾸자
    // 축에 실린 3D 센서의 이동 · 촬영 스텝이 묻지 않고 지워져 3스텝이 되었다. 값 고치기 단추와 같은 미리 계산 · 확인을 거친다.
    // 받을 앞 유닛을 바꾸는 적용은 자동 생성을 돌리지 않으므로(TryApplyUnitSettings) 묻지 않는다.
    internal bool TryApplyUnitSettingsAsked(string unitId, string name, bool enabled, double? x, double? y, string? axisId, string? receiveFromEdit)
    {
        return _layoutAuthoring.TryApplyUnitSettings(unitId, name, enabled, x, y, axisId, receiveFromEdit, confirmRegeneration: () =>
        {
            var preview = UnitSequenceGenerationWorkflow.PreviewAfterChange(CurrentProject, trial =>
            {
                UnitSequenceGenerationWorkflow.WriteUnitSettings(trial, unitId, name, enabled, x, y, axisId);
                return true;
            });
            if (preview is null)
            {
                ShowToast(OpenVisionLanguageService.T("Seq.GenPreviewFailed"));
                return false;
            }
            return preview.RemovedStepNames.Count == 0 || RunCheckFixRegenerationPrompt(OpenVisionLanguageService.T("R5Q1b.EditName"), preview);
        });
    }

    /// <summary>값 고치기 단추 · 유닛 설정 적용이 저절로 다시 만들기로 기존 스텝을 지우게 될 때 묻는 창(시험은 바꿔 끼운다). 인자는 단추 글과 미리 계산, true면 적용한다.</summary>
    internal Func<string, UnitSequenceGenerationPreview, bool> RunCheckFixRegenerationPrompt { get; set; }

    /// <summary>위 확인 창 본문: 단추 글 · 다시 만드는 유닛 · 지워질 스텝 수와 앞 5개 이름. 취소하면 그대로라는 말과 실행 취소 안내를 붙인다.</summary>
    internal static string FormatRunCheckFixRegeneration(string fixCaption, UnitSequenceGenerationPreview preview)
    {
        const int shownLimit = 5;
        var removed = preview.RemovedStepNames;
        var shown = string.Join(", ", removed.Take(shownLimit));
        if (removed.Count > shownLimit) shown += " " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5A0.More"), removed.Count - shownLimit);
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunCheck.FixRegenerateConfirm"), fixCaption, preview.UnitNames, removed.Count, shown);
    }

    // 로봇 스텝 넣기(RegenerateSequence)는 유닛 시퀀스 재생성 한 건, 카메라 넣기(AddCamera)는 카메라 추가 + 재생성을 TryRunAsOneEdit로 묶어 실행 취소 한 건이다.
    // 이동만 하는 준비 점검 단추: 장비 배치(라인 형태 카드는 장치가 없으면 저절로 뜸) · 하단 패널 장치별 스텝 표 탭(증거 탭 2번) · 스텝 · 구성요소 선택.
    private bool CanNavigateSequenceReadinessTarget(RunCheckTarget target) => target.Kind switch
    {
        RunCheckTargetKind.Project when target.Field == "AutomaticRun" => Navigation.OpenSequenceEditorCommand.CanExecute(null),
        RunCheckTargetKind.Step when target.Id is not null && target.SequenceId is not null =>
            CurrentProject.Sequences.Any(sequence => sequence.Id == target.SequenceId && sequence.Steps.Any(step => step.Id == target.Id)),
        RunCheckTargetKind.Component when target.Id is not null => HasUniqueCheckComponent(CurrentProject, target.Id),
        _ => false
    };

    // 1. 장비 배치 머리의 ⚠ 점검 카드(역할 실습 R1 2026-12-06): 스텝 · 구성요소에 더해 유닛을 가리키는 이동 단추([장치별 스텝 표로] · 시퀀스 · 라인 형태)도 보인다.
    // 이 단추들은 TryNavigateRunCheckTarget이 단추 종류(Code)로 이동한다.
    internal static Func<RunCheckTarget, bool> CanNavigateReadinessFixTarget(MachineProjectDocument project) => target => target.Kind switch
    {
        RunCheckTargetKind.Step when target.Id is not null && target.SequenceId is not null =>
            project.Sequences.Any(sequence => sequence.Id == target.SequenceId && sequence.Steps.Any(step => step.Id == target.Id)),
        RunCheckTargetKind.Component when target.Id is not null => HasUniqueCheckComponent(project, target.Id),
        RunCheckTargetKind.Unit when target.Id is not null =>
            project.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == target.Id) || project.Sequences.Any(sequence => sequence.Id == target.Id),
        _ => false
    };

    private static bool HasUniqueCheckComponent(MachineProjectDocument project, string id) =>
        !string.IsNullOrWhiteSpace(id) && MachineLayoutViewModel.ResolveDefinition(project)?.Components
            .Count(part => part.Id == id || part.BehaviorBindingId == id) == 1;

    private void ShowSequenceStepReadiness() => ShowSequenceStepReadiness(equipmentCards: false);

    private void ShowSequenceStepReadiness(bool equipmentCards)
    {
        if (_disposed || _isApplyingProject) return;
        var project = CurrentProject;
        Func<RunCheckTarget, bool> canNavigate = equipmentCards ? CanNavigateReadinessFixTarget(project) : CanNavigateSequenceReadinessTarget;
        IReadOnlyList<RunCheckItem> Recheck()
        {
            var compilation = new MachineProjectRuntimeCompiler(SimulationFixedStep).Compile(project);
            var items = RuntimeDefinitionRejectionText.WithReasons(project, RunCheckItemBuilder.Build(project, compilation, CameraInspectionSlotOf), compilation.Errors).ToList();
            foreach (var step in SequenceEditor.Steps.Where(item => item.IsUnreachable))
            {
                var target = new RunCheckTarget(RunCheckTargetKind.Step, step.Id, step.SequenceId);
                items.Add(new RunCheckItem("Sequence.Unreachable", ProjectDocumentDiagnosticSeverity.Warning, [step.DisplayName],
                    target, [new RunCheckFix(RunCheckFixKind.GoToTarget, "GoToStep", [], target)], step.UnreachableWarningText));
            }
            return items;
        }
        var list = new RunCheckListViewModel(RunCheckListMode.CheckOnly, Recheck(),
            fix => ReferenceEquals(CurrentProject, project) && (fix.Kind == RunCheckFixKind.RemoveComponent ? TryApplyRunCheckFix(fix)
                : canNavigate(fix.Target) && TryNavigateRunCheckTarget(fix)),
            Recheck, fixBlock: () => IsSceneEditable ? RunCheckFixBlock.None : RunCheckFixBlock.EditLocked,
            componentName: id => RunCheckListViewModel.ArgumentName(project, id),
            canNavigate: canNavigate);
        RunStartPrompt(new RunStartRequest(RunStartKind.OneCycle, string.Empty, null, string.Empty, string.Empty, null, [], CheckList: list));
    }

    internal bool TryNavigateRunCheckTarget(OpenVisionLab.Machine.Simulation.Readiness.RunCheckFix fix)
    {
        if (_disposed) return false;
        switch (fix.Code)
        {
            case "GoToLineShape":
                Navigation.IsEquipmentWorkspace = true;
                return Navigation.IsEquipmentWorkspace;
            case "GoToStepTable":
                OpenStepTableTab();
                return true;
            case "GoToSequence":
                if (fix.Target.Kind == RunCheckTargetKind.Unit && !CanNavigateReadinessFixTarget(CurrentProject)(fix.Target)) return false;
                if (!Navigation.OpenSequenceEditorCommand.CanExecute(null)) return false;
                Navigation.OpenSequenceEditorCommand.Execute(null);
                return true;
            case "OpenScanCameraMountSettings":
            case "OpenScanJigMountSettings":
                return TryOpenScanMountSettings(fix.Target.Id, fix.Code == "OpenScanJigMountSettings");
            case "OpenExitRoute":
            case "OpenExitZone":
                if (fix.Target is not { Id: { } exitId, Field: { } field } || !NavigateVerificationDevice(exitId, locate: true)) return false;
                if (Layout.SelectedComponentEditor?.SettingsFields.Any(candidate => candidate.Id == field) != true) return false;
                EquipmentFieldRevealRequested?.Invoke(this, new EquipmentFieldRevealEventArgs(exitId, field));
                return true;
        }
        var target = fix.Target;
        return target.Kind switch
        {
            OpenVisionLab.Machine.Simulation.Readiness.RunCheckTargetKind.Step when target.Id is not null && target.SequenceId is not null => NavigateVerificationStep(target.SequenceId, target.Id),
            OpenVisionLab.Machine.Simulation.Readiness.RunCheckTargetKind.Component when target.Id is not null => NavigateVerificationDevice(target.Id, locate: true),
            _ => false
        };
    }

    private bool TryOpenScanMountSettings(string? componentId, bool jig)
    {
        if (!IsSceneEditable || IsEditLockedByRun || IsStationUnitEditorOpen || IsBulkMoveEditorOpen
            || HasPendingPropertyInput || SequenceEditor.HasPendingStepDraft || componentId is null) return false;
        var cameraPart = Layout.Definition?.Components.FirstOrDefault(part => part.Id == componentId && part.Kind == LayoutComponentKind.Camera);
        if (cameraPart is null || !RunCheckItemBuilder.IsScanMountSettingsTarget(CurrentProject, cameraPart)) return false;
        var unitId = cameraPart.UnitId;
        if (jig && (unitId is null || FindStationAndUnit(unitId) is null)) return false;
        if (IsEquipmentSlotsPanelOpen) return jig && UnitSettings.SelectedUnitId == unitId;
        if (!NavigateVerificationDevice(componentId)) return false;

        if (jig)
        {
            OpenUnitSettings(unitId);
            return IsEquipmentSlotsPanelOpen && UnitSettings.SelectedUnitId == unitId;
        }

        if (!OpenEquipmentDriveTabCommand.CanExecute(null)) return false;
        OpenEquipmentDriveTabCommand.Execute(null);
        return IsEquipmentDriveTabOpen && Navigation.IsInspectorOpen && Layout.SelectedItem?.Id == componentId;
    }

    private bool TryApplyRobotRunCheckFix(OpenVisionLab.Machine.Simulation.Readiness.RunCheckFix fix)
    {
        if (fix.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.GoToTarget) return TryNavigateRunCheckTarget(fix);
        // 두 고침의 대상은 유닛이 아니라 스텝이라 아래 unitId 검사 앞에서 가로챈다.
        if (fix.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.RegenerateSequence)
        {
            if (fix.Code == "RemoveStep") return TryRemoveSequenceStep(fix.Target);
            if (fix.Code == "AddEjectTransport") return TryInsertEjectTransport(fix);
        }
        var unitId = fix.Target.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckTargetKind.Unit ? fix.Target.Id : null;
        if (unitId is null) return false;
        if (fix.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.RegenerateSequence)
        {
            if (fix.Code == "UseForNg") return fix.Arguments.Count > 0 && TryUsePusherForNg(fix.Arguments[0]);
            if (fix.Code == "PlaceOnTable") return fix.Arguments.Count > 0 && TryPlaceRobotOnTable(unitId, fix.Arguments[0]);
            if (fix.Code == "MoveCameraToSlot") return TryMoveCameraToInspectionSlot(unitId, fix.Value);
            if (fix.Code == "MountCameraOnEndAxis") return !IsEditLockedByRun && fix.Value is { } endAxisId
                && fix.Arguments.Count > 1 && _layoutAuthoring.TryMountCameraOnEndAxis(unitId, endAxisId, fix.Arguments[1]);
            return fix.Code == "AddBranch" ? TryAddJudgmentBranch(unitId) : _layoutAuthoring.TryGenerateUnitSequence(unitId);
        }
        // 준비 점검 Unit.NoNgPath(시안 R350 ④): 결과 창 [NG 배출 위치 넣기] · 판정 분기 실패 알림과 같은 라이브러리 추가 길이라, 자동 생성이 켜진 유닛은 판정 분기(OK/NG)로 다시 만든다.
        if (fix.Kind == OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.AddComponent && fix.Code is "AddNgExit" or "AddNgPusher")
        {
            if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
            return fix.Code == "AddNgExit" ? _layoutAuthoring.TryAddNgExit(unitId) : _layoutAuthoring.TryAddPusher(unitId);
        }
        if (fix.Kind != OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.AddComponent || fix.Code is not ("AddCamera" or "AddProposedComponent" or "AddExitPosition" or "AddOkExitPosition" or "AddPusher" or "AddFeedPosition" or "AddFeedPositionAlarm") || fix.Component is not { } proposal) return false;
        var isCamera = fix.Code == "AddCamera";
        // 배출 위치 넣기 · 투입 위치 넣기 · 제안 부품 넣기는 그 유닛의 시퀀스 자동 생성이 켜져 있을 때만 다시 만든다(카메라 넣기는 항상 다시 만든다).
        var regenerate = isCamera || CurrentProject.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.SequenceGeneration?.Enabled == true;
        var added = false;
        var edited = _layoutAuthoring.TryRunAsOneEdit(() =>
        {
            _layoutAuthoring.TryApplyDefinitionChange(() =>
            {
                var deviceCountBeforeAdd = CurrentProject.Devices.Count;
                var result = isCamera
                    ? new LayoutComponentAuthoringService().TryAdd(CurrentProject, LayoutComponentKind.Camera, null, proposal.Transform.X, proposal.Transform.Y, unitId, NumericalCameraInputKind.Image2D, "camera2d")
                    : new LayoutComponentAuthoringService().TryAdd(CurrentProject, proposal.Kind, null, proposal.Transform.X, proposal.Transform.Y, unitId, presetId: proposal.Preset);
                added = result.IsSuccess;
                if (!added) return;
                new LayoutComponentPlacementService().Place(CurrentProject, result.Layout!, result.Component!, proposal.Transform.X, proposal.Transform.Y, snapToGrid: false);
                // 고칠 단추로 넣은 부품도 장치 추가 창과 같은 카드 이름(화면 언어)을 쓴다. 생성기 영어 기본 이름이 목록 · 생성 스텝 이름에 남지 않게 한다.
                if (isCamera)
                {
                    LayoutAuthoringMutationWorkflow.ApplyCardDefaultName(CurrentProject, result.Layout!, result.Component!, "camera2d", NumericalCameraInputKind.Image2D, deviceCountBeforeAdd);
                    return;
                }
                result.Component!.MaterialConveyorId = proposal.MaterialConveyorId;
                result.Component.MaterialRoute = proposal.MaterialRoute;
                LayoutAuthoringMutationWorkflow.ApplyCardDefaultName(CurrentProject, result.Layout!, result.Component, proposal.Preset, null, deviceCountBeforeAdd);
                // 제안 키를 기록해 두면 사용자가 이 부품을 지운 뒤 재생성이 같은 제안을 다시 내지 않는다.
                if (fix.Code == "AddProposedComponent" && fix.Value is { Length: > 0 } key && regenerate
                    && CurrentProject.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.SequenceGeneration is { } generation)
                {
                    if (generation.CreatedComponents.FirstOrDefault(item => item.Key == key) is { } existing) existing.ComponentId = result.Component.Id;
                    else generation.CreatedComponents.Add(new UnitSequenceCreatedComponentDefinition { Key = key, ComponentId = result.Component.Id });
                }
            });
            if (added && regenerate) _layoutAuthoring.TryGenerateUnitSequence(unitId);
        });
        if (!edited || !added) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        // 준비 점검 창의 [투입 위치 넣기]는 적용 뒤 토스트가 없으므로 시퀀스를 다시 만들지 않았을 때만 안내한다(알람 띠는 자체 토스트에 같은 문장을 덧붙인다). 시안에 자동 생성 꺼짐 동작이 없어 넣는 문구.
        if (fix.Code == "AddFeedPosition" && !regenerate) ShowToast(OpenVisionLanguageService.T("RunCheck.FixDoneFeedNoAutoGen"));
        return true;
    }

    // R5ZB0: [로봇이 테이블 투입 칸에 놓기로]. 로봇 놓는 자리를 그 유닛의 테이블로 바꾸고 시퀀스를 다시 만든다. 전체가 편집 1건(Ctrl+Z 한 번).
    internal bool TryPlaceRobotOnTable(string unitId, string robotPartId)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var parts = CurrentProject.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == unitId).ToList();
        var tables = parts.Where(part => part.Kind == LayoutComponentKind.RotaryStage
            && CurrentProject.Devices.Any(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == part.Id)).ToList();
        var robotPart = parts.FirstOrDefault(part => part.Id == robotPartId && part.Kind == LayoutComponentKind.Robot);
        var robot = CurrentProject.Devices.FirstOrDefault(device => device.Id == robotPart?.BehaviorBindingId)?.Robot;
        if (tables.Count != 1 || robot is null || robot.PlaceTable == tables[0].Id) return false;

        var tableId = tables[0].Id;
        var changed = false;
        var edited = _layoutAuthoring.TryRunAsOneEdit(() =>
        {
            changed = _layoutAuthoring.TryApplyDefinitionChange(() => robot.PlaceTable = tableId);
            if (changed) _layoutAuthoring.TryGenerateUnitSequence(unitId);
        });
        if (!edited || !changed) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        return true;
    }

    // 알람 띠 [이 스텝 빼기]: 기존 편집기 삭제(앞뒤 연결 정리 포함)로 스텝 하나만 지운다. 전체가 편집 1건(Ctrl+Z 한 번)이고 성공 토스트는 알람 띠가 낸다. 자동 시퀀스 생성을 돌리지 않는 시퀀스 편집 커밋이라 편집이 덮어써지지 않는다.
    internal bool TryRemoveSequenceStep(OpenVisionLab.Machine.Simulation.Readiness.RunCheckTarget target)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var sequence = CurrentProject.Sequences.FirstOrDefault(item => item is not null && item.Id == target.SequenceId);
        var step = sequence?.Steps.FirstOrDefault(item => item.Id == target.Id);
        if (sequence is null || step is null || step.Action is SequenceStepAction.Complete or SequenceStepAction.None) return false;
        // 사용자 결정 2026-12-05: 마지막 제품 투입 스텝이면 편집기 삭제와 같은 확인 창을 거친다. 취소하면 아무것도 바꾸지 않는다.
        if (FeedStepRule.RemovesLastFeed(sequence, [step.Id]) && SequenceEditor.ConfirmStepDelete is { } confirm)
        {
            string[] errorReferrers = sequence.Steps
                .Where(item => item.Id != step.Id && (item.ErrorStepId == step.Id || item.FailureStepId == step.Id))
                .Select(item => item.Name).ToArray();
            string stepName = string.IsNullOrWhiteSpace(step.Name) ? OpenVisionLanguageService.T($"Sequence.Action.{step.Action}") : step.Name;
            int nextLinks = OpenVisionLab.Machine.Sequence.Authoring.SequenceDefinitionEditor.CollectDeleteReferences(sequence, step.Id).NextLinks;
            if (!confirm(new StepDeletePrompt(stepName, nextLinks, errorReferrers, StopsFeed: true))) return false;
        }

        var accepted = false;
        if (!_layoutAuthoring.TryCommitSequenceEdit(() => accepted = new OpenVisionLab.Machine.Sequence.Authoring.SequenceDefinitionEditor().Delete(sequence, step.Id).IsAccepted) || !accepted) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        return true;
    }

    // 알람 띠 [배출 전 이송 t s 더하기](앞에 이송이 없을 때): 배출 스텝 바로 앞에 컨베이어 가동 → 대기 t초 → 정지 3스텝을 끼운다. 스텝 모양은 UnitSequenceGenerator.AddConveyorSignal · RunConveyor와 같다.
    // 끼우기는 기존 SequenceDefinitionEditor의 연결 유지 삽입을 쓰고, 전체가 편집 1건(Ctrl+Z 한 번)이다. Arguments = [t 표기, 컨베이어 가동 명령 채널 id, 컨베이어 이름], Value = t(InvariantCulture). 자동 시퀀스 생성을 돌리지 않는 시퀀스 편집 커밋이라 편집이 덮어써지지 않는다.
    // shortcut: 목록 순서로만 이어진 암묵 연결(NextStepId 비어 있음)의 다른 앞 스텝은 새 첫 스텝으로 돌리지 못한다 — 생성기가 연결을 항상 명시하므로 그런 시퀀스가 생기면 그때 처리.
    internal bool TryInsertEjectTransport(OpenVisionLab.Machine.Simulation.Readiness.RunCheckFix fix)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var sequence = CurrentProject.Sequences.FirstOrDefault(item => item is not null && item.Id == fix.Target.SequenceId);
        var eject = sequence?.Steps.FirstOrDefault(item => item.Id == fix.Target.Id && item.Action == SequenceStepAction.EjectUnitWorkpiece);
        if (sequence is null || eject is null || fix.Arguments.Count < 3 || string.IsNullOrEmpty(fix.Arguments[1])
            || !double.TryParse(fix.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !(seconds > 0)) return false;

        // 배출 스텝으로 이어지는 앞 스텝(판정 분기면 OK · NG 어느 갈래인지)을 연결에서 찾는다. 없고 배출이 맨 앞이면 맨 앞 삽입을 쓴다.
        var steps = sequence.Steps;
        SequenceStepDefinition? anchor = null;
        var path = OpenVisionLab.Machine.Sequence.Authoring.SequenceInsertBranchPath.None;
        for (var i = 0; i < steps.Count && anchor is null; i++)
        {
            var candidate = steps[i];
            if (ReferenceEquals(candidate, eject) || candidate.Action is SequenceStepAction.Complete or SequenceStepAction.None) continue;
            var listNext = i + 1 < steps.Count ? steps[i + 1].Id : null;
            var isBranch = candidate.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange;
            if ((candidate.NextStepId ?? listNext) == eject.Id) (anchor, path) = (candidate, isBranch ? OpenVisionLab.Machine.Sequence.Authoring.SequenceInsertBranchPath.Ok : path);
            else if (isBranch && (candidate.FailureStepId ?? listNext) == eject.Id) (anchor, path) = (candidate, OpenVisionLab.Machine.Sequence.Authoring.SequenceInsertBranchPath.Ng);
        }

        if (anchor is null && steps[0] != eject) return false;

        string Unique(string stem) { var id = stem; for (var n = 2; steps.Any(step => step.Id == id); n++) id = $"{stem}-{n}"; return id; }
        SequenceStepDefinition New(string role, string suffix, SequenceStepAction action, string target, string value) => new()
        {
            Id = Unique($"{eject.Id}.{suffix}"),
            Name = UnitSequenceGenerationWorkflow.StepName(role, fix.Arguments[2]),
            Action = action,
            TargetId = target,
            Parameter = value
        };
        var run = New("conveyor-run", "conveyor-run", SequenceStepAction.SetSignal, fix.Arguments[1], "true");
        var wait = New("transport", "transport", SequenceStepAction.Delay, "", fix.Value!);
        var stop = New("conveyor-stop", "conveyor-stop", SequenceStepAction.SetSignal, fix.Arguments[1], "false");

        var editor = new OpenVisionLab.Machine.Sequence.Authoring.SequenceDefinitionEditor();
        var inserted = false;
        if (!_layoutAuthoring.TryCommitSequenceEdit(() =>
        {
            // 첫 삽입이 받아들여지면 같은 정의에 대한 뒤 두 삽입은 id가 겹치지 않아 거절되지 않는다.
            inserted = (anchor is null ? editor.InsertAtFront(sequence, run) : editor.InsertAfterKeepingLinks(sequence, anchor.Id, run, path)).IsAccepted
                && editor.InsertAfterKeepingLinks(sequence, run.Id, wait).IsAccepted
                && editor.InsertAfterKeepingLinks(sequence, wait.Id, stop).IsAccepted;
            if (!inserted) return;
            // 배출로 합류하는 다른 갈래(OK · NG가 같은 배출로 가는 경우 등)도 새 첫 스텝으로 돌린다. 오류 연결(ErrorStepId)은 그대로 둔다.
            foreach (var other in steps.Where(item => item != run && item != wait && item != stop))
            {
                if (other.NextStepId == eject.Id) other.NextStepId = run.Id;
                if (other.FailureStepId == eject.Id) other.FailureStepId = run.Id;
            }
        }) || !inserted) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        return true;
    }

    private RelayCommand? _showEquipmentOutlineReadinessCommand;
    private (int Errors, int Warnings) _equipmentOutlineReadiness;
    public bool EquipmentOutlineHasReadinessIssues => _equipmentOutlineReadiness != (0, 0);
    public bool EquipmentOutlineHasReadinessErrors => _equipmentOutlineReadiness.Errors > 0;
    public string EquipmentOutlineReadinessText => "⚠ " + (EquipmentOutlineHasReadinessErrors
        ? _equipmentOutlineReadiness.Errors : _equipmentOutlineReadiness.Warnings).ToString(CultureInfo.CurrentCulture);
    public string EquipmentOutlineReadinessToolTip => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Seq.IssueBadgeTip"), _equipmentOutlineReadiness.Errors, _equipmentOutlineReadiness.Warnings);

    private IReadOnlyList<OpenVisionLab.Machine.Simulation.Readiness.RunCheckItem> EquipmentOutlineReadinessIssues() =>
        OpenVisionLab.Machine.Simulation.Readiness.RunCheckItemBuilder.Build(CurrentProject, CameraInspectionSlotOf);

    // R5ZN1: 준비 점검 빌더에 넘기는 칸 값(칸 규칙은 IndexTableCameraSlots · LibraryAutoPlacement 한 곳).
    // 단계 머리 줄 "⚠ N": 실행 전 점검 항목(Build) 중 오류 수. 계산이 던지면 시퀀스 검증 오류 수로 돌아간다.
    // shortcut: 촬영 적합 · 이미지 세트 점검(비동기)은 세지 않아 시작 전 점검 창보다 적을 수 있다, 점검 창 결과를 받아 쓰려면 FindRunStartCheckItemsAsync 결과를 캐시한다.
    // 호출 시점: SequenceEditor.Validate 끝(단계 불러오기 · 정의 변경 · 단위 변경 때)이며 실행 틱 · PropertyChanged마다는 아니다. 같은 지점에서 SequenceCompiler도 이미 한 번 돈다.
    private int? StartCheckErrorCount()
    {
        try
        {
            var issues = EquipmentOutlineReadinessIssues();
            // A blank design is expected until the first device is placed. Run admission still checks it.
            if (issues is [{ Code: "Project.NothingToRun" }] && CurrentProject.Sequences.Count == 0 &&
                CurrentProject.Devices.Count == 0 && CurrentProject.Axes.Count == 0 &&
                CurrentProject.Layouts.All(layout => layout.Components.Count == 0))
            {
                UpdateEquipmentOutlineReadiness(0, 0);
                return 0;
            }
            UpdateEquipmentOutlineReadiness(issues.Count(item => item.Severity == ProjectDocumentDiagnosticSeverity.Error),
                issues.Count(item => item.Severity == ProjectDocumentDiagnosticSeverity.Warning));
            return _equipmentOutlineReadiness.Errors;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            UpdateEquipmentOutlineReadiness(0, 0);
            return null;
        }
    }

    private void UpdateEquipmentOutlineReadiness(int errors, int warnings)
    {
        if (_equipmentOutlineReadiness == (errors, warnings)) return;
        _equipmentOutlineReadiness = (errors, warnings);
        OnPropertyChanged(nameof(EquipmentOutlineHasReadinessIssues));
        OnPropertyChanged(nameof(EquipmentOutlineHasReadinessErrors));
        OnPropertyChanged(nameof(EquipmentOutlineReadinessText));
        OnPropertyChanged(nameof(EquipmentOutlineReadinessToolTip));
        _showEquipmentOutlineReadinessCommand?.RaiseCanExecuteChanged();
    }

    private (int ExitSlot, int? TargetSlot)? CameraInspectionSlotOf(LayoutComponentDefinition camera) => LibraryAutoPlacement.DescribeInspectionMove(CurrentProject, camera);

    // R5ZN1: [CAM-01을(를) 칸 k로]. R5ZM2 · R5ZN0와 같은 LibraryAutoPlacement.MoveCameraToInspectionSlot으로 옮기고(투입 칸 다음 첫 빈 칸, 시야 중심 Y도 맞춤) 시퀀스를 다시 만든다. 전체가 편집 1건(Ctrl+Z 한 번).
    internal bool TryMoveCameraToInspectionSlot(string unitId, string? cameraPartId)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var layout = CurrentProject.Layouts.FirstOrDefault(item => item.Components.Any(part => part.Id == cameraPartId && part.Kind == LayoutComponentKind.Camera && part.UnitId == unitId));
        var camera = layout?.Components.First(part => part.Id == cameraPartId);
        if (layout is null || camera is null) return false;

        var moved = false;
        var changed = false;
        var edited = _layoutAuthoring.TryRunAsOneEdit(() =>
        {
            changed = _layoutAuthoring.TryApplyDefinitionChange(() => moved = LibraryAutoPlacement.MoveCameraToInspectionSlot(layout, CurrentProject, camera) is not null);
            if (changed && moved) _layoutAuthoring.TryGenerateUnitSequence(unitId);
        });
        if (!edited || !changed || !moved) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        return true;
    }

    private ICommand? _moveCameraAwayFromArmCommand;
    // 3D 장면 [카메라를 X/Y 〈값〉 mm로 옮기기]. 요청 형식이 아니면 실행하지 않는다.
    public ICommand MoveCameraAwayFromArmCommand => _moveCameraAwayFromArmCommand ??= CreateRelayCommand(
        parameter => { if (parameter is View.Scene.Scene3DArmFixRequest request) TryMoveCameraAwayFromArm(request); },
        parameter => parameter is View.Scene.Scene3DArmFixRequest);

    // 3D 로봇 팔 경로 겹침 고치기: 카메라 배치 부품의 X 또는 Y를 옮긴다. Y면 시야 중심 Y도 같은 양만큼 따라 옮긴다(시안 r237CamFollowZ). X는 시야 중심이 카메라 X를 따르므로 건드리지 않는다.
    // 부품 위치 · 장치 장착 위치는 배치 편집과 같은 LayoutComponentPlacementService.Place로 맞춘다(스냅 없음). 전체가 편집 1건(Ctrl+Z 한 번).
    internal bool TryMoveCameraAwayFromArm(View.Scene.Scene3DArmFixRequest request)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var layout = CurrentProject.Layouts.FirstOrDefault(item => item.Components.Any(part => part.Id == request.CameraId && part.Kind == LayoutComponentKind.Camera));
        var part = layout?.Components.First(item => item.Id == request.CameraId);
        var camera = CurrentProject.Devices.FirstOrDefault(device => device.Id == part?.BehaviorBindingId)?.Camera;
        if (layout is null || part is null || camera?.Geometry is null) return false;

        var axis = request.IsX ? "X" : "Y";
        var delta = request.Value - request.From;
        var editName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZF1.EditName"), request.CameraName, axis);
        bool changed;
        using (Layout.EditHistory.BeginEdit(editName))
        {
            changed = _layoutAuthoring.TryApplyDefinitionChange(() =>
            {
                new LayoutComponentPlacementService().Place(CurrentProject, layout, part,
                    request.IsX ? request.Value : part.Transform.X, request.IsX ? part.Transform.Y : request.Value, snapToGrid: false);
                if (!request.IsX) camera.Geometry = camera.Geometry with { CenterY = camera.Geometry.CenterY + delta };
            });
        }
        if (!changed) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZF1.Toast"), request.CameraName, axis,
            request.From.ToString("0.##", CultureInfo.InvariantCulture), request.Value.ToString("0.##", CultureInfo.InvariantCulture)));
        return true;
    }

    // R5E4 알람 띠 쪽: 그 카메라의 판정 방식만 내장으로 바꾼다. 레시피 변경 1건(실행 취소 한 번). 모드(Block/Record)는 유지하고 타임아웃은 비운다.
    internal bool TryUseBuiltInInspection(string cameraId)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var camera = CurrentProject.Devices.FirstOrDefault(device => device.Id == cameraId)?.Camera;
        if (camera?.Inspection is not { Provider: CameraInspectionProvider.External2D or CameraInspectionProvider.External3D } saved) { ShowToast(OpenVisionLanguageService.T("Alarm.BandSwitchBuiltInFailed")); return false; }
        var mode = saved.Mode;
        var changed = _layoutAuthoring.TryApplyDefinitionChange(() =>
            camera.Inspection = mode == CameraInspectionResultMode.Block ? null : new CameraInspectionDefinition { Provider = CameraInspectionProvider.BuiltIn, Mode = mode });
        if (!changed) { ShowToast(OpenVisionLanguageService.T("Alarm.BandSwitchBuiltInFailed")); return false; }
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        ShowToast(OpenVisionLanguageService.T("Alarm.BandSwitchBuiltInToast"));
        return true;
    }

    // 시안 27 연동 탭 [응답 제한 (s)]: 선택한 카메라의 Inspection.TimeoutSeconds(1~120, 비면 15)를 보고 고친다. 외부 2D/3D 판정 카메라만 편집한다.
    // 쓰기는 첫 연동 체험의 응답 제한 변경과 같은 레시피 변경 경로(실행 취소 한 번 · 변경 표시)이고, 저장 형식 · 의미는 그대로다.
    private CameraInspectionDefinition? SelectedExternalInspection =>
        Camera.SelectedCameraId is { } cameraId
            ? CurrentProject.Devices.FirstOrDefault(device => device.Id == cameraId)?.Camera?.Inspection is { Provider: CameraInspectionProvider.External2D or CameraInspectionProvider.External3D } inspection ? inspection : null
            : null;
    public bool CanEditSelectedResponseLimit => !IsEditLockedByRun && SelectedExternalInspection is not null;
    public string SelectedResponseLimitText
    {
        get => SelectedExternalInspection?.EffectiveTimeoutSeconds.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (!TrySetSelectedResponseLimit(value) && SelectedExternalInspection is not null && !IsEditLockedByRun)
                ShowToast(OpenVisionLanguageService.T("Camera.Capture.Error.InspectionTimeout"));
            // 범위 밖 · 숫자 아님은 입력칸을 저장값으로 되돌린다. 바인딩 갱신 도중의 알림은 입력칸에 반영되지 않을 수 있어 한 번 더 늦춰 알린다.
            NotifySelectedResponseLimit();
            _uiDispatcher.BeginInvoke(NotifySelectedResponseLimit);
        }
    }

    private void NotifySelectedResponseLimit()
    {
        if (_disposed) return;
        OnPropertyChanged(nameof(SelectedResponseLimitText));
        OnPropertyChanged(nameof(CanEditSelectedResponseLimit));
    }

    internal bool TrySetSelectedResponseLimit(string? text)
    {
        if (SelectedExternalInspection is not { } inspection) return false;
        if (!int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 120) return false;
        if (inspection.EffectiveTimeoutSeconds == seconds) return true;
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        if (!_layoutAuthoring.TryApplyDefinitionChange(() => inspection.TimeoutSeconds = seconds)) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        return true;
    }

    // Enter로 입력 확정: 입력칸의 Text 바인딩(LostFocus)을 즉시 원본에 쓴다. 포커스는 옮기지 않는다.
    private ICommand? _commitTextBindingCommand;
    public ICommand CommitTextBindingCommand => _commitTextBindingCommand ??= new RelayCommand(parameter => (parameter as System.Windows.Controls.TextBox)?.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource());


    // spec5 R5H2: 응답을 기다리다 끝난 실행의 기록에 InspectionWaits를 붙인다. 요청 · 조건 · 알람은 UI 스레드에서 읽고, 실패하면 원래 기록을 그대로 저장한다.
    private System.Threading.Channels.ChannelReader<MachineRunRecord> AttachInspectionWaits(System.Threading.Channels.ChannelReader<MachineRunRecord> source)
    {
        var attached = System.Threading.Channels.Channel.CreateUnbounded<MachineRunRecord>();
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var record in source.ReadAllAsync().ConfigureAwait(false))
                {
                    var result = record;
                    // 시안 v21 지나간 경로: 화면 갱신 사이에 끝난 짧은 스텝은 실행 기록(엔진 워커가 모든 틱에서 남긴 스텝 목록)으로 채운다.
                    try { await _mainWpfInteractionHost.DispatchOnUiThreadAsync(() => { result = WithRunCondition(WithNgSampleFlag(WithInspectionWaits(record))); SequenceEditor.CompleteVisitedTrace(record.Id, (record.Steps ?? []).Select(step => (step.SequenceId, step.StepId))); return Task.CompletedTask; }).ConfigureAwait(false); }
                    catch (Exception) { result = record; }
                    await attached.Writer.WriteAsync(result).ConfigureAwait(false);
                }
            }
            finally { attached.Writer.Complete(); }
        });
        return attached.Reader;
    }

    // R6B0: 실행 확인 창의 "NG 샘플로 투입"으로 시작한 실행이면 기록에 표시한다(결과 창 첫머리 안내용).
    private MachineRunRecord WithNgSampleFlag(MachineRunRecord record) => _ngSampleAtRunStart ? record with { NgSampleInjected = true } : record;

    /// <summary>회전 테이블 NG 배출 칸 고르기 창(S1). null이면 창이 없는 환경(자동 시험 · 헤드리스)이라 R225d 첫 고르기를 건너뛴다. 기본값을 "닫기"로 두면 시험이 NG 배출 위치를 자동으로 만든다.</summary>
    internal Func<TableNgSlotInfo, bool, TableNgSlotChoice>? TableNgSlotPrompt { get; set; }

    // 다시 고르기 편집 안에서는 R225d 첫 고르기 창이 또 뜨지 않게 한다.
    private bool _suppressTableNgFirstPick;
    private MachineProjectDocument? _newProjectPendingFirstGeneration;

    // 이 세션에서 만든 새 레시피에 자동 실행 정의가 없으면, 라이브러리 · 라인 형태 · [시퀀스 자동 생성]으로 유닛 시퀀스가 생기는 생성 편집 안에서
    // 그 시퀀스를 자동 실행으로 정한다(시안은 유닛 스텝이 생기면 바로 1사이클 실행이 된다, readiness H:5964~5969).
    // 첫 생성에 동작 스텝이 없으면(컨베이어만 놓은 때 등) 다음 생성에서 다시 본다. 정의가 생긴 뒤에는 아무것도 하지 않는다.
    // 같은 편집 기록 안이라 Ctrl+Z가 정의까지 되돌린다(CommitCore · LayoutEditHistory.CollapseLast).
    private UnitSequenceGenerationOutcome CompleteFreshAutomaticRun(UnitSequenceGenerationOutcome outcome)
    {
        var project = CurrentProject;
        if (!ReferenceEquals(project, _newProjectPendingFirstGeneration) || project.Simulation.AutomaticRun is not null
            || FindUnitAutomaticRunSequence(project, outcome.RejectedUnits) is not { UnitId: { } unitId } sequence)
            return outcome;

        project.Simulation.AutomaticRun = new AutomaticRunDefinition { SequenceId = sequence.Id };
        return outcome.ChangedUnitIds.Contains(unitId) ? outcome : outcome with { ChangedUnitIds = [.. outcome.ChangedUnitIds, unitId] };
    }

    /// <summary>
    /// 자동 실행으로 정할 유닛 시퀀스: 유닛 순서로 첫 유닛 중 동작 스텝이 있는 시퀀스. 유닛 시퀀스 하나를 정하면 엔진이 실행 때 모든 유닛 시퀀스를 함께 시작한다(SimulationSequenceRuntime.BeginUnitRun).
    /// 그 정의를 넣은 복사본의 컴파일이 자동 실행 오류를 내면 null(다른 컴파일 오류는 실행 전 점검이 따로 보인다).
    /// </summary>
    private SequenceDefinition? FindUnitAutomaticRunSequence(MachineProjectDocument project, IReadOnlyDictionary<string, string>? rejectedUnits = null)
    {
        var sequence = project.Stations.SelectMany(station => station.Units)
            .Where(unit => rejectedUnits?.ContainsKey(unit.Id) != true)
            .Select(unit => project.Sequences.FirstOrDefault(item => item.UnitId == unit.Id && !string.IsNullOrWhiteSpace(item.Id)
                && item.Steps.Any(step => step.Action is not (SequenceStepAction.None or SequenceStepAction.Complete))))
            .FirstOrDefault(item => item is not null);
        if (sequence is null) return null;
        var store = new ProjectDocumentStore();
        var candidate = store.Load(store.Serialize(project));
        candidate.Simulation.AutomaticRun = new AutomaticRunDefinition { SequenceId = sequence.Id };
        return new MachineProjectRuntimeCompiler(SimulationFixedStep).Compile(candidate).Errors
            .Any(error => error.Code.ToString().StartsWith("Automatic", StringComparison.Ordinal)) ? null : sequence;
    }

    // R225d: 다시 만들기 직전에 NG 배출 칸을 아직 안 골랐으면 먼저 묻는다. CommitCore 안(변경 전 상태를 담은 뒤 ~ 편집 기록 직전)에서 불리므로 같은 편집 한 건으로 실행 취소된다.
    // 명시 유닛이면 그 유닛만, null이면 자동 생성이 켜진 모든 유닛에 건다. Resolve가 프로젝트를 바꿨으면 Apply가 변경 없음으로 끝나도 CommitCore가 화면을 다시 읽도록 그 유닛을 바뀐 유닛에 넣는다.
    private UnitSequenceGenerationOutcome GenerateUnitSequencesWithTableNgPick(string? unitId, string? automaticUnitId = null)
    {
        var project = CurrentProject;
        // unitId가 null(자동 생성 대상 전체)이면 자동 생성이 켜진 유닛 중 아직 안 고른 유닛을 프로젝트 순서대로 한 번씩만 묻는다.
        var pickedUnitIds = new List<string>();
        if (TableNgSlotPrompt is { } prompt && !_suppressTableNgFirstPick)
        {
            var targets = unitId is not null
                ? new List<string> { unitId }
                : project.Stations.SelectMany(station => station.Units)
                    .Where(unit => unit.SequenceGeneration?.Enabled == true && (automaticUnitId is null || unit.Id == automaticUnitId))
                    .Select(unit => unit.Id).ToList();
            foreach (var target in targets)
                if (TableNgSlots.NeedsFirstPick(project, target)
                    && OpenVisionLab.Machine.Sequence.Authoring.UnitSequenceGenerator.Regenerate(project, target).Merge.UnresolvedManualTransitions.Count == 0
                    && TableNgSlots.Resolve(project, target, isRepick: false, info => prompt(info, false)) is { ProjectMutated: true })
                    pickedUnitIds.Add(target);
        }
        var outcome = UnitSequenceGenerationWorkflow.Apply(project, unitId,
            id => SequenceEditor.HasPendingStepDraft && SequenceEditor.SelectedSequence?.UnitId == id, automaticUnitId);
        var missing = pickedUnitIds.Where(id => !outcome.ChangedUnitIds.Contains(id) && outcome.RejectedUnits?.ContainsKey(id) != true).ToList();
        return missing.Count > 0 ? outcome with { ChangedUnitIds = [.. outcome.ChangedUnitIds, .. missing] } : outcome;
    }

    /// <summary>NG 배출 칸 다시 고르기가 막혀 있으면 이유 문구, 켜져 있으면 null.</summary>
    internal string? TableNgRepickDisabledReason(string unitId) =>
        IsEditLockedByRun ? OpenVisionLanguageService.T("Shell.EditLockedToast") : TableNgSlots.DisabledReason(CurrentProject, unitId);

    /// <summary>NG 배출 칸 다시 고르기. 창에서 칸을 바꿨을 때만 편집 1건이 남고(자동 생성이 켜진 유닛은 같은 편집에서 시퀀스도 다시 만든다), 그때 true. 창을 닫았거나 같은 칸이면 false.</summary>
    internal bool TryRepickTableNg(string unitId)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        if (TableNgSlots.DisabledReason(CurrentProject, unitId) is { } reason) { ShowToast(reason); return false; }
        if (TableNgSlotPrompt is not { } prompt) return false;
        TableNgSlotOutcome? outcome = null;
        bool applied;
        var priorSuppress = _suppressTableNgFirstPick;
        _suppressTableNgFirstPick = true;
        try { applied = _layoutAuthoring.TryApplyDefinitionChange(() => outcome = TableNgSlots.Resolve(CurrentProject, unitId, isRepick: true, info => prompt(info, true))); }
        finally { _suppressTableNgFirstPick = priorSuppress; }
        if (!applied || outcome is not { ProjectMutated: true }) return false;
        // 자동 생성이 꺼진 유닛은 CommitCore가 화면을 다시 읽지 않으므로 다른 편집 경로처럼 여기서 다시 읽는다.
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        return true;
    }

    internal void ShowTowerRedWithoutBranch(string unitId)
    {
        var project = CurrentProject;
        var revision = _projectLifecycle.Revision;
        ShowToast(OpenVisionLanguageService.T("Seq.Insert.Tower.NoBranch"), OpenVisionLanguageService.T("Seq.Insert.Tower.AddBranch"), () =>
        {
            if (!ReferenceEquals(CurrentProject, project) || _projectLifecycle.Revision != revision)
            {
                ShowToast(OpenVisionLanguageService.T("Seq.Insert.Tower.Stale"));
                return;
            }
            TryAddJudgmentBranch(unitId);
        });
    }

    // R450: 판정 분기 넣기. 다시 만든 뒤 판정 분기 스텝이 실제로 생겼을 때만 성공 알림을 낸다.
    internal bool TryAddJudgmentBranch(string unitId)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        int? ngSlotBefore = CurrentProject.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.TableNgSlot;
        // R5D2: 분기를 만들지 못하면 레시피 · 되돌리기 기록 · Rev를 누르기 전 그대로 둔다. 시도 동안 MarkProjectChanged(Rev 증가 포함)를 미뤄 두었다가 성공 때만 한 번 낸다.
        // 되돌리기 기록은 호출 전 목록으로 되돌리므로 TryRunAsOneEdit 안(TryUsePusherForNg)에서 불려도 묶음 기록 수가 어긋나지 않는다.
        var rollbackPoint = _layoutAuthoring.CaptureRollbackPoint();
        bool generated;
        _projectChangeHeld = true;
        try
        {
            generated = _layoutAuthoring.TryGenerateUnitSequence(unitId)
                && CurrentProject.Sequences.Any(sequence => sequence.UnitId == unitId && sequence.Steps.Any(step => step is { Action: SequenceStepAction.BranchInspection }));
        }
        finally { _projectChangeHeld = false; }
        var changePending = _projectChangeHeldPending;
        _projectChangeHeldPending = false;
        // 첫 고르기 창에서 [NG 경로 없이]를 골랐으면 실패 알림 대신 그 결과를 알린다(창이 닫힌 뒤에만 알림). 이 선택은 사용자가 정한 변경이라 되돌리지 않는다.
        if (ngSlotBefore != -1 && CurrentProject.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.TableNgSlot == -1)
        {
            if (changePending) MarkProjectChanged();
            ShowToast(OpenVisionLanguageService.T("S1K.Ng.NoPathToast"));
            return false;
        }

        if (!generated)
        {
            // 되돌리는 동안 레이아웃 정의 변경 알림이 MarkProjectChanged를 부르면 Rev가 오르므로 되돌림에도 같은 미룸을 걸고 쌓인 알림은 버린다.
            _projectChangeHeld = true;
            try { _layoutAuthoring.Rollback(rollbackPoint); }
            finally { _projectChangeHeld = false; _projectChangeHeldPending = false; }
            ShowAddBranchFailedToast(unitId);
            return false;
        }

        if (changePending) MarkProjectChanged();
        ShowToast(OpenVisionLanguageService.T("RunCheck.AddBranch.Done"));
        return true;
    }

    // R5D2: 결과 창 [NG 배출 위치 넣기](addNgExit)와 같은 길(TryAddNgExit)과 라이브러리 푸셔 단추와 같은 길(TryAddPusher)을 단추로 단다. 10초 유지(그 밖의 단추 토스트와 같다).
    private void ShowAddBranchFailedToast(string unitId)
    {
        var parts = CurrentProject.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == unitId).ToList();
        var hasRobot = parts.Any(part => part.Kind == LayoutComponentKind.Robot);
        void Add(Func<string, bool> add) { if (IsEditLockedByRun) ShowEditLockedHint(); else add(unitId); }
        var addExitText = OpenVisionLanguageService.T("R5J1.Fix.ExitPosition");
        var addPusherText = OpenVisionLanguageService.T("RunCheck.Fix.AddPusher");
        if (hasRobot)
        {
            ShowToast(OpenVisionLanguageService.T("RunCheck.AddBranch.NoPathRobot"), addExitText, () => Add(_layoutAuthoring.TryAddNgExit), null, addPusherText, () => Add(_layoutAuthoring.TryAddPusher));
            return;
        }
        // 역할 2회차: 실제로 모자란 것만 말한다. 고정 지그 유닛은 이송 장치(컨베이어 · 회전 테이블이 붙은 인덱스 테이블)가 없으면 배출 위치를 넣을 수 없어
        // (LayoutAuthoringMutationWorkflow의 FixedJigExitRequiresCarrier) [배출 위치 넣기] · [푸셔 넣기] 단추가 실패하거나 소용없으므로 단추 없이 다음 할 일만 붙인다.
        // 자동 생성은 경로가 NG인 배출 위치를 판정 분기의 NG 배출로 쓴다(UnitSequenceGenerator). OK 배출만 있으면 배출 위치가 없는 것으로 본다.
        var hasExit = parts.Any(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG");
        var hasPusher = parts.Any(part => part.Kind == LayoutComponentKind.PneumaticCylinder && part.Preset == "pusher");
        var fixedJig = CurrentProject.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId) is { FixedJigEnabled: true };
        var hasCarrier = parts.Any(part => part.Kind == LayoutComponentKind.Conveyor || part.Kind == LayoutComponentKind.RotaryStage
            && CurrentProject.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id));
        if (!hasExit && fixedJig && !hasCarrier)
            ShowToast(OpenVisionLanguageService.T("RunCheck.AddBranch.NeedCarrier"));
        else if (!hasExit && hasPusher)
            ShowToast(OpenVisionLanguageService.T("RunCheck.AddBranch.NoExit"), addExitText, () => Add(_layoutAuthoring.TryAddNgExit));
        else if (hasExit && !hasPusher)
            ShowToast(OpenVisionLanguageService.T("RunCheck.AddBranch.NoPusher"), addPusherText, () => Add(_layoutAuthoring.TryAddPusher));
        else if (hasExit)
            ShowToast(OpenVisionLanguageService.T("RunCheck.AddBranch.Failed"));
        else
            ShowToast(OpenVisionLanguageService.T("RunCheck.AddBranch.NoPath"), addExitText, () => Add(_layoutAuthoring.TryAddNgExit), null, addPusherText, () => Add(_layoutAuthoring.TryAddPusher));
    }

    // R5Z40 · R5ZB1: 푸셔(장착 없는 실린더)의 전진 · 전진 대기 · 후진 · 후진 대기를 그 유닛 마지막 판정 분기의 NG 경로(NG 배출 스텝 앞)에 넣는다.
    // 분기가 없으면 먼저 R450을 돌린다. 전체가 편집 1건(Ctrl+Z 한 번). 선형 편집기는 분기 시퀀스를 거절하므로 시퀀스 정의를 직접 바꾼다.
    internal bool TryUsePusherForNg(string pusherId)
    {
        if (IsEditLockedByRun) { ShowEditLockedHint(); return false; }
        var pusher = CurrentProject.Layouts.SelectMany(layout => layout.Components)
            .FirstOrDefault(part => part.Id == pusherId && part.Kind == LayoutComponentKind.PneumaticCylinder && part.MountedOnComponentId is null);
        var cylinder = CurrentProject.Devices.FirstOrDefault(device => device.Id == pusher?.BehaviorBindingId)?.Cylinder;
        if (pusher is null || string.IsNullOrEmpty(pusher.UnitId) || cylinder is null) return false;
        var unitId = pusher.UnitId;
        SequenceDefinition? FindSequence() => CurrentProject.Sequences.FirstOrDefault(sequence => sequence.UnitId == unitId);
        SequenceStepDefinition? FindBranch() => FindSequence()?.Steps.LastOrDefault(step => step is { Action: SequenceStepAction.BranchInspection });
        bool OnNgPath() => FindSequence() is { } sequence && FindBranch() is { } branch
            && NgPathOf(sequence, branch).Any(step => step.TargetId == cylinder.ExtendCommandChannelId && !string.Equals(step.Parameter, "false", StringComparison.OrdinalIgnoreCase));
        if (OnNgPath()) { ShowToast(OpenVisionLanguageService.T("Equipment.UseForNg.Already")); return false; }

        var inserted = false;
        var already = false;
        string? alignNotice = null;
        var originalPusherPosition = (pusher.Transform.X, pusher.Transform.Y);
        var autoGenerationEnabled = CurrentProject.Stations.SelectMany(station => station.Units)
            .Any(unit => unit.Id == unitId && unit.SequenceGeneration?.Enabled == true);
        var previousToastAction = ToastActionCommand;
        var edited = _layoutAuthoring.TryRunAsOneEdit(() =>
        {
            if (FindBranch() is null && !TryAddJudgmentBranch(unitId)) return;
            // 분기를 만들면서 생성기가 이미 푸셔를 NG 경로에 넣었을 수 있다.
            if (OnNgPath()) { already = true; return; }
            _layoutAuthoring.TryApplyDefinitionChange(() =>
            {
                inserted = InsertPusherStepsInNgPath(FindSequence()!, FindBranch()!, pusher, cylinder, out var ejection);
                // R5ZU8 (3): 푸셔와 NG 배출 위치를 같은 X, 벨트 건너편에 맞춘다. 컨베이어 라인(회전 테이블 · 로봇 없는 유닛)이 아니면 아무것도 안 한다.
                if (inserted && CurrentProject.Layouts.FirstOrDefault(layout => layout.Components.Contains(pusher)) is { } pusherLayout)
                {
                    alignNotice = LibraryAutoPlacement.AlignPusherWithNgExit(pusherLayout, CurrentProject, pusher)?.ToastNotice();
                    if (!autoGenerationEnabled)
                        alignNotice ??= LibraryAutoPlacement.AlignTablePusherWithNgExit(pusherLayout, CurrentProject, pusher, ejection);
                }
            }, includeStations: false, noticeAfterCommit: () => alignNotice);
        });
        if (already) ShowPusherNotice("Equipment.UseForNg.Already");
        if (!edited || !inserted) return false;
        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        // 맞춤이 있으면 시안처럼 맞춤 한 문장만, 없으면 기존 완료 문구만 보인다.
        ShowPusherNotice("Equipment.UseForNg.Done");
        return true;

        void ShowPusherNotice(string key)
        {
            if (ToastActionCommand is not null && !ReferenceEquals(ToastActionCommand, previousToastAction)) return;

            var currentPusher = CurrentProject.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.Id == pusherId);
            var placementNotice = currentPusher is not null && originalPusherPosition != (currentPusher.Transform.X, currentPusher.Transform.Y)
                ? _layoutAuthoring.FindPlacementNotice(pusherId) : null;
            var message = alignNotice ?? OpenVisionLanguageService.T(key);
            ShowToast(placementNotice is null ? message : message + Environment.NewLine + placementNotice);
        }
    }

    // 분기의 FailureStepId에서 NextStepId를 따라 종료 스텝 앞까지가 NG 경로다.
    private static List<SequenceStepDefinition> NgPathOf(SequenceDefinition sequence, SequenceStepDefinition branch)
    {
        var path = new List<SequenceStepDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var id = branch.FailureStepId;
        while (id is not null && sequence.Steps.FirstOrDefault(step => step.Id == id) is { } step && step.Action != SequenceStepAction.Complete && seen.Add(id))
        {
            path.Add(step);
            id = step.NextStepId;
        }

        return path;
    }

    private static bool InsertPusherStepsInNgPath(SequenceDefinition sequence, SequenceStepDefinition branch,
        LayoutComponentDefinition pusher, PneumaticCylinderDefinition cylinder, out SequenceStepDefinition? ejection)
    {
        var pusherId = pusher.Id;
        var path = NgPathOf(sequence, branch);
        var ejectIndex = path.FindIndex(step => step.Action == SequenceStepAction.EjectUnitWorkpiece);
        ejection = ejectIndex >= 0 ? path[ejectIndex] : null;
        var after = ejectIndex == 0 ? branch : ejectIndex > 0 ? path[ejectIndex - 1] : path.LastOrDefault() ?? branch;
        var nextId = ejection?.Id ?? (ReferenceEquals(after, branch) ? branch.FailureStepId : after.NextStepId);
        var index = ejection is not null ? sequence.Steps.IndexOf(ejection) : sequence.Steps.IndexOf(after) + 1;
        if (index <= 0) return false;

        string Unique(string stem) { var id = stem; for (var n = 2; sequence.Steps.Any(step => step.Id == id); n++) id = $"{stem}-{n}"; return id; }
        SequenceStepDefinition New(string role, string suffix, SequenceStepAction action, string target, string value, int timeout) => new()
        {
            Id = Unique($"ng-pusher.{pusherId}.{suffix}"),
            Name = UnitSequenceGenerationWorkflow.StepName(role, pusher.Name),
            Action = action,
            TargetId = target,
            Parameter = value,
            TimeoutMs = timeout
        };
        var added = new[]
        {
            New("extend", "extend", SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, "true", 0),
            New("extended", "extended", SequenceStepAction.WaitSignal, cylinder.ExtendedSensorChannelId, "true", OpenVisionLab.Machine.Sequence.Authoring.UnitSequenceGenerator.MotionTimeoutMs),
            New("retract", "retract", SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, "false", 0),
            New("retracted", "retracted", SequenceStepAction.WaitSignal, cylinder.RetractedSensorChannelId, "true", OpenVisionLab.Machine.Sequence.Authoring.UnitSequenceGenerator.MotionTimeoutMs)
        };
        for (var i = 0; i < added.Length; i++)
        {
            added[i].NextStepId = i + 1 < added.Length ? added[i + 1].Id : nextId;
            sequence.Steps.Insert(index + i, added[i]);
        }

        // 분기 바로 뒤면 NG 갈래 연결(FailureStepId)을 바꾸고, 아니면 앞 스텝의 다음 연결을 바꾼다.
        if (ReferenceEquals(after, branch)) branch.FailureStepId = added[0].Id;
        else after.NextStepId = added[0].Id;
        return true;
    }

    private void SetRunOutcome(string text, bool setStatus = false)
    {
        if (_disposed) return;
        _runOutcomeText = text;
        if (setStatus && text.Length > 0) StatusMessage = ForcedSignalCount is > 0 and var forced
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RunForcedKeptNotice"), forced) : text;
        OnPropertyChanged(nameof(RunOutcomeText));
        OnPropertyChanged(nameof(RunStateCaptionText));
    }

    private void RaiseRunModeChanged()
    {
        foreach (var name in new[] { nameof(EffectiveRunMode), nameof(IsRunModeOne), nameof(IsRunModeRecipe), nameof(IsRunModeContinuous), nameof(RunButtonText), nameof(RunButtonTooltip), nameof(IsRunAllImageSetsVisible), nameof(RunAllImageSetsText), nameof(RunButtonCommand), nameof(RunModeUnavailableTooltip), nameof(RunAsConfiguredOptionText), nameof(RunOneCycleOptionText), nameof(RunContinuousOptionText), nameof(RunOneCycleOptionNameText), nameof(RunOneCycleOptionSubText), nameof(RunAsConfiguredOptionNameText), nameof(RunAsConfiguredOptionSubText), nameof(RunContinuousOptionNameText), nameof(RunContinuousOptionSubText), nameof(RunSettingsSummaryText), nameof(RecordCycleTimingTooltip) })
            OnPropertyChanged(name);
    }

    public ICommand PauseCommand => _pauseCommand ??= CreateAsyncCommand(
        async _ =>
        {
            _sessionParticipants.InvalidatePendingCommands();
            await _simulationSession.RunControl.PauseAsync(userRequest: true);
        },
        _ => !_isModeTransitioning && _simulationSession.RunControl.CanPause());

    public ICommand ToggleSimulationPauseShortcutCommand => _toggleSimulationPauseShortcutCommand ??= CreateAsyncCommand(
        parameter =>
        {
            var document = CurrentProject;
            var inputIsCurrent = (Func<bool>)parameter!;
            var simulationOverview = Navigation.IsSimulationOverviewWorkspace;
            return _simulationSession.RunControl.TogglePauseShortcutAsync(document.Id,
                () => ReferenceEquals(document, CurrentProject) && CanUsePauseShortcut(inputIsCurrent)
                    && (!simulationOverview || Navigation.IsSimulationOverviewWorkspace),
                allowAutomaticResume: simulationOverview);
        },
        parameter => parameter is Func<bool> inputIsCurrent && CanUsePauseShortcut(inputIsCurrent)
            && _simulationSession.RunControl.CanTogglePauseShortcut(CurrentProject.Id, allowAutomaticResume: Navigation.IsSimulationOverviewWorkspace));

    private bool CanUsePauseShortcut(Func<bool> inputIsCurrent) => !_disposed
        && !_sessionCloseRequested && !_isModeTransitioning && !IsStartupChoiceVisible
        && !Navigation.IsModalOverlayOpen && !IsBatchRunning && !IsConditionBatchRunning && inputIsCurrent();

    public ICommand StopCommand => PauseCommand;

    public ICommand AbortSequenceCommand => _abortSequenceCommand ??= CreateAsyncCommand(
        async _ =>
        {
            // spec5:1422 - 조건별 일괄 실행 중의 [정지]는 일괄만 멈춘다. 완료한 기록은 그대로 둔다.
            if (IsBatchRunning)
            {
                _runEvidence?.CancelBatch();
                ShowToast(OpenVisionLanguageService.T("Shell.BatchStopToast"));
                return;
            }

            // 알람 정지 · 알람 뒤 초기화(재시도 대기)에서 [정지]: 그 실행을 끝내고 처음 상태로 둔다. 그 뒤 [1사이클 실행]으로 새로 시작한다.
            if (IsRunStopEndingAlarm)
            {
                var ended = await _simulationSession.RunControl.EndAlarmStopAsync();
                if (ended)
                {
                    RuntimeDebugger.ClearSequenceError();
                    _terminalSensorFaultEdit = null;
                    // 역할 실습 R1(2026-12-06): 초기화로 끝난 실행 기록(LastTerminalRun)이 지워져 자동 편집 전환 조건이 맞지 않았고,
                    // 장비 배치의 속성 입력이 꺼진 채 "■ 정지하세요"만 남았다([정지]는 이미 꺼짐). 사용자가 끝낸 이 런타임은 편집으로 돌려도 된다.
                    _alarmStopEndedRuntimeGeneration = _simulationSession.Engine.CurrentSnapshot.RuntimeGeneration;
                    ResumeEditingAfterFinishedRun();
                }
                ShowToast(OpenVisionLanguageService.T(ended ? "Alarm.StopEndedToast" : "Alarm.StopEndFailedToast"));
                RaiseCanExecuteChanged(_runOneCycleCommand);
                return;
            }

            // 역할 실습 R2(2026-12-06) 결함 7: 실행 방식 [연속 실행]의 RunCommand는 자동 실행 사이클이 끝나도 시뮬레이션 시간을 계속 흘린다(고정 지그는 투입 1개라 제품 수가 1에서 멈춤).
            // 그동안 실행 중인 시퀀스가 없어 [정지]가 꺼져 있었다. 시퀀스 없이 시간만 흐르면 [정지]는 사이클 완료 때와 같은 멈춤(엔진 진행 정지)을 한다.
            if (IsRunningWithoutSequence())
            {
                await _simulationSession.RunControl.PauseAsync(userRequest: true, runCompletion: true);
                RaiseCanExecuteChanged(_runOneCycleCommand);
                return;
            }

            // 조건별 일괄(ConditionBatchRunner)은 남은 조건을 멈추고, 진행 중인 실행도 아래에서 기존대로 정지한다.
            var userStop = Navigation.IsSimulationOverviewWorkspace && !IsConditionBatchRunning;
            _runTools?.StopConditionBatch();
            await _simulationSession.RunControl.AbortSequenceAsync(userStop: userStop);
        },
        _ => _simulationSession.RunControl.CanAbortSequence() || (IsBatchRunning && !IsBatchCancellationRequested) || IsConditionBatchRunning
            || (!_isModeTransitioning && _simulationSession.RunControl.CanEndAlarmStop()) || IsRunningWithoutSequence());

    // 시뮬레이션은 돌고 있는데 자동 실행 · 일괄 실행이 끝났고 실행 중인 시퀀스도 알람 정지도 없는 상태(시간만 흐름).
    // 수동 조작 · 다축 조작 레시피 실행도 시퀀스 없이 IsRunning이지만 제어 소유자가 Manual이다. 그때 [정지]가 사이클 완료 일시정지를 보내면
    // 상태가 '완료'로 남고 수동 조작을 이어 갈 수 없으므로(검수 2026-12-06 [8]) 제어 소유자가 Manual이면 해당하지 않는다. 투영이 늦을 수 있어 엔진 스냅숏도 함께 본다.
    private bool IsRunningWithoutSequence() =>
        IsRunning && !_isModeTransitioning && !IsBatchRunning && !IsConditionBatchRunning && !RuntimeProjection.AutomaticRun.IsActive
        && RuntimeProjection.ControlOwner != SimulationControlOwner.Manual
        && _simulationSession.Engine.CurrentSnapshot.ControlOwner != SimulationControlOwner.Manual
        && !_simulationSession.RunControl.CanAbortSequence() && !_simulationSession.RunControl.CanEndAlarmStop()
        && _simulationSession.RunControl.CanPause() && RuntimeProjection.RecipeSequences.All(sequence => sequence.Status != SequenceExecutionStatus.Running);

    public ICommand RetrySequenceCommand => _retrySequenceCommand ??= CreateAsyncCommand(
        async _ => await _simulationSession.RunControl.RetrySequenceAsync(),
        _ => _simulationSession.RunControl.CanRetrySequence());

    public ICommand StepCommand => _stepCommand ??= CreateAsyncCommand(
        async _ =>
        {
            _sessionParticipants.InvalidatePendingCommands();
            await _simulationSession.RunControl.StepAsync();
        },
        _ => !IsStartupChoiceVisible && _simulationSession.RunControl.CanStep());

    private sealed record EditResetReceipt(MachineProjectDocument Document, string CommandId, string ProjectId,
        long RuntimeGeneration, Extensibility.StudioTrialEdit? TrialEdit = null, string? PreviousRunId = null, string? RetrySequenceId = null);
    private EditResetReceipt? _editResetReceipt;
    private ICommand? _returnToEditingAfterManualResetCommand;
    private ICommand? _returnToEditingForRoiCommand;

    public ICommand ReturnToEditingForRoiCommand => _returnToEditingForRoiCommand ??= CreateRelayCommand(
        _ =>
        {
            if (CanReturnToEditingForRoi()) IsDesignMode = true;
        },
        _ => CanReturnToEditingForRoi());

    private bool CanReturnToEditingForRoi()
    {
        if (_disposed || IsDesignMode || _runQuantityPending || IsLessonVisible
            || !Navigation.IsInspectionWorkspace || Navigation.IsModalOverlayOpen
            || !CanUseEditResetReceipt() || IsBatchRunning || IsConditionBatchRunning || HasActiveSimulationRun)
            return false;

        var engine = _simulationSession.Engine;
        var snapshot = engine.CurrentSnapshot;
        return snapshot.ProjectId == CurrentProject.Id && snapshot.RunMode == SimulationRunMode.Paused
            && snapshot.ControlOwner != SimulationControlOwner.Manual
            && !snapshot.AutomaticRun.IsActive
            && ((ISimulationRunRecordSource)engine).LastTerminalRun is { } terminal
            && terminal.RuntimeGeneration == snapshot.RuntimeGeneration
            && RunHistory.Runs.Any(run => run.Record.Id == terminal.RunId
                && run.Record.RecipeId == CurrentProject.Id && run.Record.Outcome == "Completed")
            && _camera.RoiPreview.HasCurrentBuiltInDraftFor(CurrentProject.Id, snapshot.RuntimeGeneration);
    }

    private void OnRoiPreviewPropertyChanged(object? sender, PropertyChangedEventArgs args) =>
        RaiseCanExecuteChanged(_returnToEditingForRoiCommand);

    public bool ShowReturnToEditingAfterManualReset =>
        _editResetReceipt is { TrialEdit: null } receipt && MatchesEditReset(receipt);

    internal bool CanReturnToEditingForTrial =>
        _editResetReceipt is { TrialEdit: not null } receipt && MatchesEditReset(receipt) && CanUseEditResetReceipt();

    internal void ReturnToEditingForTrial()
    {
        if (!CanReturnToEditingForTrial) return;
        ClearEditResetReceipt();
        ApplyDesignMode(true);
        InspectionTrials?.RequestRefresh();
    }

    public ICommand ReturnToEditingAfterManualResetCommand => _returnToEditingAfterManualResetCommand ??= CreateAsyncCommand(
        async _ =>
        {
            if (!CanReturnToEditingAfterManualReset() || _editResetReceipt is not { } receipt) return;
            if (receipt.RetrySequenceId is { } retryId)
            {
                var identity = new SimulationRuntimeIdentity(receipt.ProjectId, receipt.RuntimeGeneration);
                if (!await _simulationSession.RunControl.ResetForDesignModeAsync(
                        expectedRuntime: identity, endFaultRetrySequenceId: retryId)) return;

                var reset = _simulationSession.Engine.CurrentSnapshot;
                if (_disposed || !ReferenceEquals(CurrentProject, receipt.Document) ||
                    reset.ProjectId != receipt.ProjectId || reset.RuntimeGeneration != receipt.RuntimeGeneration + 1 ||
                    reset.ResetRetrySequenceId is not null || HasActiveSimulationRun) return;
            }

            ClearEditResetReceipt();
            ApplyDesignMode(true);
        },
        _ => CanReturnToEditingAfterManualReset());

    private bool CanReturnToEditingAfterManualReset()
    {
        if (!ShowReturnToEditingAfterManualReset || !Navigation.IsEquipmentWorkspace || !CanUseEditResetReceipt())
            return false;
        if (_editResetReceipt?.RetrySequenceId is null) return true;

        var snapshot = _simulationSession.Engine.CurrentSnapshot;
        return !FaultManager.HasActiveConditions && !FaultManager.IsOperationPending && _conditionsModule?.HasFaults(snapshot) != true &&
            snapshot.Signals.All(signal => signal.OverrideValue is null);
    }

    private void OnFaultEditingAvailabilityChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 알람 띠의 [이상 조건 끄기] · 첫 원인 줄은 켜진 이상 조건이 바뀔 때 다시 정한다.
        if (!_disposed && e.PropertyName is nameof(IFaultManager.HasActiveConditions) or nameof(IFaultManager.ActiveConditionCount)
            && RuntimeAlarmBand?.IsVisible == true)
            RuntimeAlarmBand.RefreshEditState();
        if (!_disposed && _editResetReceipt?.RetrySequenceId is not null &&
            e.PropertyName is nameof(IFaultManager.HasActiveConditions) or nameof(IFaultManager.IsOperationPending))
            RaiseCanExecuteChanged(_returnToEditingAfterManualResetCommand);
    }

    private bool CanUseEditResetReceipt() => !_isModeTransitioning && !_isApplyingProject && !IsValidationBusy
        && !_manualEquipment.IsStartingManualControl && !_simulationSession.RunControl.IsBusy && !IsDryRunPlaybackActive
        && !IsRunning && !_sessionCloseRequested && !_simulationSession.IsShutdownRequested;

    private bool MatchesEditReset(EditResetReceipt receipt)
    {
        if (_disposed || IsDesignMode || !ReferenceEquals(receipt.Document, CurrentProject)
            || receipt.ProjectId != CurrentProject.Id || HasActiveSimulationRun) return false;

        if (receipt.TrialEdit is { } trial && InspectionTrials?.PendingEdit != trial) return false;

        var snapshot = _simulationSession.Engine.CurrentSnapshot;
        return snapshot.ProjectId == receipt.ProjectId && snapshot.RuntimeGeneration == receipt.RuntimeGeneration
            && snapshot.RunMode == SimulationRunMode.Paused && snapshot.ControlOwner == SimulationControlOwner.Definition
            && !snapshot.AutomaticRun.IsActive && snapshot.ResetRetrySequenceId == receipt.RetrySequenceId
            && snapshot.Sequences.All(sequence => sequence.Status == SequenceExecutionStatus.Ready)
            && snapshot.Cameras.All(camera => camera.State == VirtualCameraState.Idle);
    }

    private void ClearEditResetReceipt()
    {
        if (_editResetReceipt is null) return;
        _editResetReceipt = null;
        OnPropertyChanged(nameof(ShowReturnToEditingAfterManualReset));
        RaiseCanExecuteChanged(_returnToEditingAfterManualResetCommand);
    }

    public ICommand ResetCommand => _resetCommand ??= CreateAsyncCommand(
        async _ =>
        {
            _sessionParticipants.InvalidatePendingCommands();
            var priorFaultEdit = _editResetReceipt is { RetrySequenceId: not null } previous && MatchesEditReset(previous)
                ? previous : null;
            ClearEditResetReceipt();
            var lessonReset = Lessons?.BeginReset();
            var document = CurrentProject;
            var priorTerminal = ((ISimulationRunRecordSource)_simulationSession.Engine).LastTerminalRun;
            var priorTrial = InspectionTrials?.PendingEdit is { } pending && pending.PreviousRunId == priorTerminal?.RunId ? pending : null;
            await _simulationSession.RunControl.ResetAsync(explicitResetAccepted: (result, before, after) =>
            {
                if (ReferenceEquals(document, CurrentProject) && before.ProjectId == document.Id
                    && after.ProjectId == document.Id && after.RuntimeGeneration > before.RuntimeGeneration)
                {
                    if (before.ControlOwner == SimulationControlOwner.Manual)
                    {
                        var receipt = new EditResetReceipt(document, result.CommandId, document.Id, after.RuntimeGeneration);
                        if (MatchesEditReset(receipt)) _editResetReceipt = receipt;
                    }
                    else if (priorTrial is not null && InspectionTrials?.PendingEdit == priorTrial)
                    {
                        var receipt = new EditResetReceipt(document, result.CommandId, document.Id, after.RuntimeGeneration, priorTrial);
                        if (MatchesEditReset(receipt)) _editResetReceipt = receipt;
                    }
                    else if (!IsLessonVisible &&
                        before.ControlOwner is SimulationControlOwner.Definition or SimulationControlOwner.EmbeddedSequence &&
                        after.RuntimeGeneration == before.RuntimeGeneration + 1 &&
                        after.ResetRetrySequenceId is { } retryId && document.Simulation.AutomaticRun?.SequenceId == retryId &&
                        (priorFaultEdit?.RetrySequenceId == retryId ||
                            (priorTerminal is not null && priorTerminal.RuntimeGeneration == before.RuntimeGeneration &&
                             priorTerminal.Sequences.Any(sequence => sequence.SequenceId == retryId &&
                                 sequence.Status == SequenceExecutionStatus.Faulted))))
                    {
                        var receipt = new EditResetReceipt(document, result.CommandId, document.Id, after.RuntimeGeneration,
                            PreviousRunId: priorFaultEdit?.PreviousRunId ?? priorTerminal?.RunId, RetrySequenceId: retryId);
                        if (MatchesEditReset(receipt)) _editResetReceipt = receipt;
                    }
                }

                lessonReset?.Invoke(before, after);
            });
            OnPropertyChanged(nameof(ShowReturnToEditingAfterManualReset));
            RaiseCanExecuteChanged(_returnToEditingAfterManualResetCommand);
            RaiseCanExecuteChanged(_runOneCycleCommand);
            InspectionTrials?.RequestRefresh();
        },
        _ => !IsStartupChoiceVisible && _simulationSession.RunControl.CanReset());

    public ICommand CycleStartCommand => _cycleStartCommand ??= CreateAsyncCommand(
        async _ => { _ngSampleAtRunStart = false; SetRunCondition(CurrentProject.MaterialFlow.CondId, null); await _simulationSession.RunControl.CycleStartAsync(); },
        _ => !_runQuantityPending && _simulationSession.RunControl.CanCycleStart());

    public ICommand StartManualEquipmentControlCommand =>
        _manualEquipment.StartManualEquipmentControlCommand;

    public ICommand StartManualCameraControlCommand => _camera.StartManualCameraControlCommand;

    public ICommand TriggerCameraCommand => _camera.TriggerCameraCommand;

    public ICommand OpenEquipmentCameraSettingsCommand => _openEquipmentCameraSettingsCommand ??= CreateRelayCommand(_ =>
    {
        if (!TryResolvePendingPlacementDraft()) return;
        Navigation.IsInspectionWorkspace = true;
        Navigation.SelectedInspectionSettingsTabIndex = 0;
        Navigation.IsInspectorOpen = true;
    }, _ => Navigation.IsEquipmentWorkspace && Layout.SelectedItem?.Component?.Kind == LayoutComponentKind.Camera);

    public ICommand CorrectCameraGridAxisCommand => _correctCameraGridAxisCommand ??= CreateRelayCommand(parameter =>
    {
        if (!CanCorrectCameraGridAxis(parameter) || parameter is not CameraCaptureGridCorrection correction) return;
        var axis = Layout.Definition!.Components.First(part => part.Id == correction.AxisComponentId);
        var unitId = axis.UnitId;
        var selectedIds = Layout.SelectedItems.Select(item => item.Id).ToArray();
        var primaryId = Layout.SelectedItem?.Id;
        Func<UnitSequenceGenerationOutcome>? generate = LibraryDefaultSteps.AutoConnect && unitId is not null
            ? () => GenerateUnitSequencesWithTableNgPick(null, automaticUnitId: unitId)
            : null;
        if (!_layoutAuthoring.TryApplyCameraGridDirection(correction, generate, out var refreshed)) return;
        if (!refreshed)
        {
            MarkProjectChanged();
            RefreshDefinitionPresentation(primaryId);
            Layout.SelectMany(selectedIds, primaryId);
        }
        RefreshCameraCommissioningProjection();
    }, CanCorrectCameraGridAxis);

    private bool CanCorrectCameraGridAxis(object? parameter) =>
        IsSceneEditable && !IsEditLockedByRun && !HasPendingPropertyInput &&
        parameter is CameraCaptureGridCorrection correction &&
        correction == (Navigation.IsEquipmentWorkspace ? Layout.SelectedComponentEditor?.CaptureGridCorrection
            : Navigation.IsInspectionWorkspace ? Camera.CaptureGridCorrection : null);

    public ICommand FocusSequenceUnitDevicesCommand => _focusSequenceUnitDevicesCommand ??= CreateRelayCommand(parameter => FocusSequenceUnitDevices(parameter as SequenceUnitNavigationItem), _ => !_disposed);

    public ICommand ShowCameraEquipmentLocationCommand => _showCameraEquipmentLocationCommand ??= CreateRelayCommand(_ => ShowCameraEquipmentLocation(),
        _ => !_disposed && !IsModeTransitioning && Layout.Items.Any(item => item.Component?.Kind == LayoutComponentKind.Camera && item.BehaviorBindingId == _camera.SelectedCameraId));



    public ICommand NavigateRuntimeErrorCommand => _navigateRuntimeErrorCommand ??= CreateRelayCommand(NavigateRuntimeError, CanNavigateRuntimeError);

    public ICommand NavigateRuntimeAlarmListErrorCommand => _navigateRuntimeAlarmListErrorCommand ??= CreateRelayCommand(parameter =>
    {
        var completed = BeginAlarmListNavigationObservation?.Invoke();
        if (TryNavigateRuntimeError(parameter) && parameter is RuntimeSequenceErrorLocation location)
            completed?.Invoke(location);
    }, CanNavigateRuntimeError);

    public ICommand AddLayoutComponentCommand => _layoutAuthoring.AddLayoutComponentCommand;

    public ICommand AddEquipmentLayoutComponentCommand => _addEquipmentLayoutComponentCommand ??= CreateRelayCommand(
        parameter => AddEquipmentLayoutComponent(parameter, resolveSingleUnitFromOverview: false),
        _ => IsSceneEditable && Navigation.IsEquipmentWorkspace && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen);

    /// <summary>시안은 설계 변경 차단을 관찰 작업공간에서만 건다: 시뮬레이션 장면 화면(시안 74~81 그림)과 4단계(실험 조건·이상 모드가 아닐 때).</summary>
    private bool IsObservationWorkspace => Navigation.IsSimulationOverviewWorkspace
        || Navigation.IsExperimentWorkspace && !Navigation.IsExperimentFaultConditionMode;

    /// <summary>[장비·공정 → + 장치] 메뉴 전용. 4단계 관찰 작업공간에서는 항목을 활성으로 두고 설계 변경 없이 차단 토스트만 띄운다(시안 74~81). 그 밖의 뷰는 장치 추가 명령 그대로.</summary>
    public ICommand AddEquipmentLayoutComponentFromMenuCommand => _addEquipmentLayoutComponentFromMenuCommand ??= CreateRelayCommand(
        parameter =>
        {
            if (IsObservationWorkspace)
                ShowToast(OpenVisionLanguageService.T("Shell.ObservationDesignChangeBlockedToast"));
            else if (AddEquipmentLayoutComponentCommand.CanExecute(parameter))
                AddEquipmentLayoutComponent(parameter, resolveSingleUnitFromOverview: true);
        },
        parameter => IsObservationWorkspace || AddEquipmentLayoutComponentCommand.CanExecute(parameter));

    /// <summary>[장비·공정 → 그룹으로 묶기] 메뉴 전용. 시안은 항목을 항상 활성으로 두므로 조건이 안 맞으면 안내 토스트만 띄운다.</summary>
    public ICommand CreateLayoutGroupFromMenuCommand => _createLayoutGroupFromMenuCommand ??= CreateRelayCommand(
        _ =>
        {
            if (CreateLayoutGroupCommand.CanExecute(null))
                CreateLayoutGroupCommand.Execute(null);
            else if (Layout.CanCreateGroup && !IsSceneEditable)
                ShowEditLockedHint();
            else
                ShowToast(OpenVisionLanguageService.T("Layout.GroupNeedsTwoToast", "장치를 2개 이상 선택하세요. (Ctrl+클릭)", "Select two or more devices. (Ctrl+click)"));
        },
        _ => true);

    /// <summary>[장비·공정 → 그룹 풀기] 메뉴 전용. 풀 그룹이 없으면 안내 토스트만 띄운다.</summary>
    public ICommand UngroupLayoutSelectionFromMenuCommand => _ungroupLayoutSelectionFromMenuCommand ??= CreateRelayCommand(
        _ =>
        {
            if (UngroupLayoutSelectionCommand.CanExecute(null))
                UngroupLayoutSelectionCommand.Execute(null);
            else if (Layout.CanUngroup && !IsSceneEditable)
                ShowEditLockedHint();
            else
                ShowToast(OpenVisionLanguageService.T("Layout.UngroupNoneToast", "풀 그룹이 없습니다. 그룹에 든 장치를 먼저 선택하세요.", "No group to ungroup. Select a device in a group first."));
        },
        _ => true);

    /// <summary>spec5 R5ZT9: 라이브러리 [트레이(고정 지그)] — 컨베이어 · 회전 테이블이 없는 유닛의 고정 지그를 켠다.</summary>
    public ICommand AddTrayJigCommand => _addTrayJigCommand ??= CreateRelayCommand(
        _ => _layoutAuthoring.TryAddTrayJig(),
        _ => IsSceneEditable && Navigation.IsEquipmentWorkspace && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen);

    public ICommand OpenEquipmentComponentLibraryDialogCommand => _openEquipmentComponentLibraryDialogCommand ??= CreateRelayCommand(
        _ => OpenEquipmentComponentLibraryDialog(),
        _ => IsSceneEditable && Navigation.IsEquipmentWorkspace && !IsEquipmentComponentLibraryDialogOpen
            && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen);

    public ICommand CloseEquipmentComponentLibraryDialogCommand => _closeEquipmentComponentLibraryDialogCommand ??= CreateRelayCommand(
        _ => IsEquipmentComponentLibraryDialogOpen = false,
        _ => IsEquipmentComponentLibraryDialogOpen);

    public ICommand OpenMaterialFlowSetupCommand { get; private set; } = null!;

    // 추가 후 닫기. 매개변수가 없으면 선택한 카드의 종류를 추가한다.
    public ICommand AddEquipmentComponentFromLibraryCommand => _addEquipmentComponentFromLibraryCommand ??= CreateRelayCommand(
        parameter => AddEquipmentComponentFromLibrary(parameter, closeDialog: true),
        parameter => CanAddEquipmentComponentFromLibrary(parameter, out _));

    public ICommand AddEquipmentComponentFromLibraryAndContinueCommand => _addEquipmentComponentFromLibraryAndContinueCommand ??= CreateRelayCommand(
        parameter => AddEquipmentComponentFromLibrary(parameter, closeDialog: false),
        parameter => CanAddEquipmentComponentFromLibrary(parameter, out _));

    public ICommand SelectEquipmentComponentLibraryCardCommand => _selectEquipmentComponentLibraryCardCommand ??= CreateRelayCommand(
        parameter => SelectEquipmentComponentLibraryCard(parameter as DeviceCardItem),
        parameter => IsEquipmentComponentLibraryDialogOpen && parameter is DeviceCardItem { IsAvailable: true });

    // 시안 [유닛 추가…]: 대화상자를 닫고 기존 유닛 편집기를 연다.
    public ICommand OpenStationUnitEditorFromLibraryCommand => _openStationUnitEditorFromLibraryCommand ??= CreateRelayCommand(
        _ =>
        {
            IsEquipmentComponentLibraryDialogOpen = false;
            OpenStationUnitEditor();
        },
        _ => IsEquipmentComponentLibraryDialogOpen && IsSceneEditable && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen);

    public ICommand ShowEquipmentOverviewCommand => _showEquipmentOverviewCommand ??= CreateRelayCommand(
        _ =>
        {
            if (!TryResolvePendingPlacementDraft()) return;
            _selectionSynchronization.ClearSelection();
            Layout.ShowOverview();
            Properties.Show(CurrentProject);
            Navigation.IsInspectorOpen = true;
            IsBulkMoveEditorOpen = false;
            OnPropertyChanged(nameof(SelectionStatusText));
            OnPropertyChanged(nameof(EquipmentSelectionStatusText));
            OnPropertyChanged(nameof(EquipmentSelectionNameText));
        });

    public ICommand ShowEquipmentStationCommand => _showEquipmentStationCommand ??= CreateRelayCommand(
        parameter =>
        {
            var station = CurrentProject.Stations.FirstOrDefault(candidate => candidate.Id == parameter as string);
            if (station is null || !TryResolvePendingPlacementDraft()) return;
            _selectionSynchronization.ClearSelection();
            Layout.ShowStation(station.Id);
            Properties.Show(station);
            Navigation.IsInspectorOpen = true;
            IsBulkMoveEditorOpen = false;
            OnPropertyChanged(nameof(SelectionStatusText));
            OnPropertyChanged(nameof(EquipmentSelectionStatusText));
            OnPropertyChanged(nameof(EquipmentSelectionNameText));
        });

    public ICommand ShowEquipmentUnitCommand => _showEquipmentUnitCommand ??= CreateRelayCommand(
        parameter =>
        {
            if (parameter is not string unitId || string.IsNullOrWhiteSpace(unitId))
            {
                return;
            }

            var unit = CurrentProject.Stations.SelectMany(station => station.Units).FirstOrDefault(candidate => candidate.Id == unitId);
            if (unit is null || !TryResolvePendingPlacementDraft()) return;
            _selectionSynchronization.ClearSelection();
            Layout.ShowUnit(unitId);
            Properties.Show(unit);
            Navigation.IsInspectorOpen = true;
            IsBulkMoveEditorOpen = false;
            OnPropertyChanged(nameof(SelectionStatusText));
            OnPropertyChanged(nameof(EquipmentSelectionStatusText));
            OnPropertyChanged(nameof(EquipmentSelectionNameText));
        });

    public ICommand OpenStationUnitEditorCommand => _openStationUnitEditorCommand ??= CreateRelayCommand(
        _ => OpenStationUnitEditor(),
        _ => IsSceneEditable
            && (Navigation.IsEquipmentWorkspace || Navigation.IsSimulationWorkspace)
            && !IsStationUnitEditorOpen
            && !IsBulkMoveEditorOpen);

    // 공정 라인 막대 [+ 유닛 추가]: 대화상자 없이 기본 공정 유닛 하나를 만든다(활성 조건은 OpenStationUnitEditorCommand와 같다).
    public ICommand QuickAddProcessUnitCommand => _quickAddProcessUnitCommand ??= CreateRelayCommand(
        _ => AddQuickProcessUnit(),
        _ => true); // 시안은 단추를 끄지 않는다. 못 하는 사유는 AddQuickProcessUnit이 알린다.

    public ICommand AddStationUnitCommand => _addStationUnitCommand ??= CreateRelayCommand(
        _ => AddStationUnit(),
        _ => CanAddStationUnit);

    public ICommand CancelStationUnitEditorCommand => _cancelStationUnitEditorCommand ??= CreateRelayCommand(
        _ => CancelStationUnitEditor(),
        _ => IsStationUnitEditorOpen);

    public ICommand RemoveEquipmentUnitCommand => _removeEquipmentUnitCommand ??= CreateRelayCommand(
        RemoveEquipmentUnit,
        CanRemoveEquipmentUnit);

    public ICommand SelectWholeUnitCommand => _selectWholeUnitCommand ??= CreateRelayCommand(
        p => SelectWholeUnit(p as string),
        p => p is string id && FindStationAndUnit(id) is not null);

    public ICommand MoveWholeUnitCommand => _moveWholeUnitCommand ??= CreateRelayCommand(
        p => { if (SelectWholeUnit(p as string)) OpenBulkMoveEditor(wholeUnit: true); },
        p => p is string id && FindStationAndUnit(id) is not null
            && IsSceneEditable && Navigation.IsEquipmentWorkspace && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen);

    // 줄의 [유닛 설정] 단추와 같은 슬롯 패널을 연다(spec5:618). 선택은 바꾸지 않는다.
    public ICommand OpenUnitSettingsCommand => _openUnitSettingsCommand ??= CreateRelayCommand(
        p => OpenUnitSettings(p as string),
        p => p is string id && FindStationAndUnit(id) is not null
            && EquipmentMaterialFlow.HasSlots && Navigation.IsEquipmentWorkspace);

    private ICommand? _selectDeviceForContextMenuCommand;
    public ICommand SelectDeviceForContextMenuCommand => _selectDeviceForContextMenuCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is LayoutItem item) SelectDeviceForContextMenu(item);
    });

    /// <summary>왼쪽 목록 장치 행 우클릭: 누른 장치가 선택 밖이면 그 장치만 선택하고, 선택 안이면 선택을 유지한다(spec5:602).</summary>
    public void SelectDeviceForContextMenu(LayoutItem item)
    {
        if (!item.IsSelected) Layout.Select(item.Id);
    }

    // 여러 개를 골랐으면 첫 항목이 대상 장치 이름 · ID를 보인다(spec5 R5N4).
    public string DeviceRenameMenuText(LayoutItem item) => Layout.SelectedItems.Count > 1
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5N4.RenameTarget"), item.CurrentName, item.Id)
        : OpenVisionLanguageService.T("R5N4.Rename");

    public string DeviceSelectUnitMenuText(LayoutItem item) => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("R5N4.SelectUnit"),
        Layout.UnitOverviewItems.FirstOrDefault(unit => string.Equals(unit.UnitId, item.UnitId, StringComparison.Ordinal))?.UnitName ?? item.UnitId);

    // [그룹 이름 바꾸기…] 입력값 적용. 앞뒤 공백을 뺀 이름이 1~60자가 아니면 바꾸지 않고 토스트로 알린다.
    public bool TryRenameActiveLayoutGroup(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > OpenVisionLab.Machine.Core.Layouts.LayoutGroupNormalizer.MaxNameLength)
        {
            ShowToast(OpenVisionLanguageService.T("Layout.GroupRenameInvalid", "그룹 이름은 1~60자여야 합니다", "Group name must be 1-60 characters"));
            return false;
        }
        return Layout.ActiveLayoutGroupId is { } groupId && _layoutAuthoring.TryRenameLayoutGroup(groupId, trimmed);
    }

    // shortcut: 속성 패널의 이름 칸으로 초점을 옮기는 기존 길이 없어 대상 장치 하나만 선택하고 속성 패널을 여는 데까지만 한다. 이름 칸 초점 요청이 생기면 여기서 보낸다.
    public ICommand RenameDeviceCommand => _renameDeviceCommand ??= CreateRelayCommand(
        p => { if (p is LayoutItem item) OpenDeviceInspector(item, selectOnly: true); },
        p => p is LayoutItem && IsSceneEditable && Navigation.IsEquipmentWorkspace);

    public ICommand ShowDevicePropertiesCommand => _showDevicePropertiesCommand ??= CreateRelayCommand(
        p => { if (p is LayoutItem item) OpenDeviceInspector(item, selectOnly: false); },
        p => p is LayoutItem && Navigation.IsEquipmentWorkspace);

    private void OpenDeviceInspector(LayoutItem item, bool selectOnly)
    {
        if (!TryResolvePendingPlacementDraft()) return;
        if (selectOnly || !item.IsSelected) Layout.SelectEquipmentOutlinePartCommand.Execute(item);
        Navigation.IsInspectorOpen = true;
    }

    public ICommand RemoveSelectedStationCommand => _removeSelectedStationCommand ??= CreateRelayCommand(
        _ => RemoveSelectedStation(),
        _ => CanRemoveSelectedStation);

    public ICommand OpenBulkMoveEditorCommand => _openBulkMoveEditorCommand ??= CreateRelayCommand(
        _ => OpenBulkMoveEditor(),
        _ => IsSceneEditable && !Layout.HasLockedSelection
            && Navigation.IsEquipmentWorkspace
            && Layout.HasSelection
            && !IsStationUnitEditorOpen
            && !IsBulkMoveEditorOpen);

    public ICommand OpenEquipmentSequenceReferencesCommand => _openEquipmentSequenceReferencesCommand ??= CreateRelayCommand(
        _ =>
        {
            var project = CurrentProject;
            var references = Layout.EquipmentSelectionStepReferences;
            if (references.Count == 0) return;
            var index = references.Count == 1 ? 0 : EquipmentStepPrompt(Layout.EquipmentSelectionNameText,
                LayoutPlacementImpact.StepLabels(project, references));
            if (index < 0 || index >= references.Count || !ReferenceEquals(project, CurrentProject)) return;
            var reference = references[index];
            if (!Layout.EquipmentSelectionStepReferences.Contains(reference) || !TryResolvePendingPlacementDraft() ||
                !ReferenceEquals(project, CurrentProject) || !Layout.EquipmentSelectionStepReferences.Contains(reference)) return;
            SequenceEditor.SelectStep(reference.SequenceId, reference.StepId);
            if (SequenceEditor.SelectedSequence?.Id != reference.SequenceId || SequenceEditor.SelectedStep?.Id != reference.StepId) return;
            Navigation.SelectSimulationTab(1);
        },
        _ => (Navigation.IsEquipmentWorkspace || Navigation.IsSequenceWorkspace) && Layout.EquipmentSelectionStepReferences.Count > 0 && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen);

    public ICommand OpenExperimentCameraInputCommand => _openExperimentCameraInputCommand ??= CreateRelayCommand(
        parameter =>
        {
            if (parameter is not CameraExecutionInputItem input || !CanOpenExperimentCameraInput(input) || !TryResolvePendingPlacementDraft()) return;
            if (!CanOpenExperimentCameraInput(input)) return;
            Camera.SelectCameraCommand.Execute(input.Id);
            if (Camera.SelectedCameraId == input.Id) Navigation.IsInspectionWorkspace = true;
        },
        parameter => parameter is CameraExecutionInputItem input && CanOpenExperimentCameraInput(input));

    public CameraSequenceStepReference? SelectedCaptureWorkStep => Navigation.SelectedInspectionSettingsTabIndex == 4
        ? Camera.CurrentCaptureWorkSteps.FirstOrDefault(row => row.SequenceId == SequenceEditor.SelectedSequence?.Id && row.StepId == SequenceEditor.SelectedStep?.Id)
        : null;

    public ICommand OpenCaptureWorkStepEditorCommand => _openCaptureWorkStepEditorCommand ??= CreateRelayCommand(
        parameter =>
        {
            if (parameter is not CameraSequenceStepReference reference || !OpenCaptureWorkStepEditorCommand.CanExecute(reference)
                || !TryResolvePendingPlacementDraft() || !Camera.CurrentCaptureWorkSteps.Contains(reference)) return;
            SequenceEditor.SelectStep(reference.SequenceId, reference.StepId);
            if (SequenceEditor.SelectedSequence?.Id != reference.SequenceId || SequenceEditor.SelectedStep?.Id != reference.StepId) return;
            Navigation.SelectedInspectionSettingsTabIndex = 4;
            Navigation.IsInspectionSettingsPanelOpen = true;
            OnPropertyChanged(nameof(SelectedCaptureWorkStep));
        },
        parameter => Navigation.IsInspectionWorkspace && !Navigation.IsModalOverlayOpen && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen
            && parameter is CameraSequenceStepReference reference && Camera.CurrentCaptureWorkSteps.Contains(reference));

    public ICommand OpenCameraAcquisitionStepCommand => _openCameraAcquisitionStepCommand ??= CreateRelayCommand(
        parameter =>
        {
            if (parameter is not CameraSequenceStepReference reference || !OpenCameraAcquisitionStepCommand.CanExecute(reference) || !TryResolvePendingPlacementDraft()) return;
            if (!Camera.CurrentAcquisitionSteps.Contains(reference)) return;
            SequenceEditor.SelectStep(reference.SequenceId, reference.StepId);
            if (SequenceEditor.SelectedSequence?.Id == reference.SequenceId && SequenceEditor.SelectedStep?.Id == reference.StepId)
                Navigation.OpenSequenceEditorCommand.Execute(null);
        },
        parameter => Navigation.IsInspectionWorkspace && !Navigation.IsModalOverlayOpen && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen
            && parameter is CameraSequenceStepReference reference && Camera.CurrentAcquisitionSteps.Contains(reference));

    public ICommand ObserveSimulationUnitCommand => _observeSimulationUnitCommand ??= CreateRelayCommand(
        parameter =>
        {
            if (!CanObserveSimulationScope() || FindSimulationObservationUnit(parameter) is not { } unit) return;
            var project = CurrentProject;
            if (!TryResolvePendingPlacementDraft() || !CanObserveSimulationScope()
                || !ReferenceEquals(project, CurrentProject) || !ReferenceEquals(unit, FindSimulationObservationUnit(parameter))
                || SequenceEditor.HasPendingStepDraft || Layout.SelectedComponentEditor?.HasPendingInspectorDraft == true) return;
            Layout.ShowUnit(unit.Id);
            Layout.SelectedItem = null;
        }, parameter => CanObserveSimulationScope() && FindSimulationObservationUnit(parameter) is not null);

    public ICommand ObserveWholeSimulationCommand => _observeWholeSimulationCommand ??= CreateRelayCommand(
        _ =>
        {
            if (!CanObserveSimulationScope()) return;
            var project = CurrentProject;
            if (!TryResolvePendingPlacementDraft() || !CanObserveSimulationScope() || !ReferenceEquals(project, CurrentProject)
                || SequenceEditor.HasPendingStepDraft || Layout.SelectedComponentEditor?.HasPendingInspectorDraft == true) return;
            Layout.ShowOverview();
        }, _ => CanObserveSimulationScope());

    public ICommand OpenDockStepInSequenceCommand => _openDockStepInSequenceCommand ??= CreateRelayCommand(parameter =>
    {
        if (parameter is not SequenceStepEditorItem step || !CanOpenDockStepInSequence(step)) return;
        if (!TryResolvePendingPlacementDraft() || !CanOpenDockStepInSequence(step)) return;
        Navigation.OpenProcessWorkspaceCommand.Execute(null);
        if (Navigation.IsSequenceWorkspace && SequenceEditor.Steps.Contains(step)) SequenceEditor.SelectedStep = step;
    }, parameter => parameter is SequenceStepEditorItem step && CanOpenDockStepInSequence(step));

    private ICommand? _openDockStepInSequenceCommand;
    private ICommand? _openSimulationProgressStepCommand;

    public ICommand OpenSimulationProgressStepCommand => _openSimulationProgressStepCommand ??= CreateRelayCommand(parameter =>
    {
        if (parameter is SimulationProgressChip step) OpenSimulationAuthoredStep(step);
    });

    private bool CanOpenDockStepInSequence(SequenceStepEditorItem step) => CanNavigateSequenceUnits
        && !Navigation.IsModalOverlayOpen && !SequenceEditor.QuickEdit.IsOpen && !SequenceEditor.IsSelectingRouteDestination
        && SequenceEditor.Steps.Contains(step) && Navigation.OpenProcessWorkspaceCommand.CanExecute(null);

    internal void OpenSimulationAuthoredStep(SimulationProgressChip row)
    {
        if (_disposed || _isApplyingProject || _isModeTransitioning || !Navigation.IsSimulationOverviewWorkspace ||
            Navigation.IsModalOverlayOpen || IsStationUnitEditorOpen || IsBulkMoveEditorOpen) return;
        var project = CurrentProject;
        var scope = Layout.ActiveUnitId;
        if (!TryResolvePendingPlacementDraft() || !ReferenceEquals(project, CurrentProject) || scope != Layout.ActiveUnitId ||
            !Navigation.IsSimulationOverviewWorkspace || project.Sequences.All(sequence => sequence.Id != row.SequenceId ||
                scope is not null && sequence.UnitId != scope || sequence.Steps.All(step => step.Id != row.StepId))) return;
        SequenceEditor.SelectStep(row.SequenceId, row.StepId);
        if (SequenceEditor.SelectedSequence?.Id == row.SequenceId && SequenceEditor.SelectedStep?.Id == row.StepId)
            Navigation.OpenSequenceEditorCommand.Execute(null);
    }

    public ICommand OpenSimulationObservationStepCommand => _openSimulationObservationStepCommand ??= CreateRelayCommand(
        parameter =>
        {
            if (parameter is not SimulationSequenceObservation observation || !CanOpenSimulationObservationStep(observation) || !TryResolvePendingPlacementDraft()) return;
            if (!CanOpenSimulationObservationStep(observation)) return;
            SequenceEditor.SelectStep(observation.SequenceId, observation.StepId!);
            if (SequenceEditor.SelectedSequence?.Id == observation.SequenceId && SequenceEditor.SelectedStep?.Id == observation.StepId)
                Navigation.OpenSequenceEditorCommand.Execute(null);
        },
        parameter => parameter is SimulationSequenceObservation observation && CanOpenSimulationObservationStep(observation));

    public ICommand OpenMutualWaitStepCommand => _openMutualWaitStepCommand ??= CreateRelayCommand(parameter =>
    {
        if (parameter is SignalWaitStepLink link && AreSimulationObservationsCurrent && link.ProjectId == CurrentProject.Id
            && link.Generation == _simulationSession.Engine.CurrentSnapshot.RuntimeGeneration)
            NavigateVerificationStep(link.SequenceId, link.StepId);
    });

    public ICommand OpenMutualWaitSignalCommand => _openMutualWaitSignalCommand ??= CreateRelayCommand(parameter =>
    {
        if (parameter is not string id || !AreSimulationObservationsCurrent) return;
        var signal = DigitalIo.Signals.FirstOrDefault(item => item.Id == id);
        if (signal is null) return;
        Navigation.OpenLiveIoPanelCommand.Execute(null);
        DigitalIo.SelectedSignal = signal;
    });

    public ICommand OpenStepAxisSettingsCommand => _openStepAxisSettingsCommand ??= CreateRelayCommand(
        _ =>
        {
            if (!CanOpenStepAxisSettings() || _selectionSynchronization.FindStepAxisSettingsTarget() is not { } target) return;
            var project = CurrentProject;
            var sequence = SequenceEditor.SelectedSequence;
            string? stepId = SequenceEditor.SelectedStep?.Id;
            string? axisId = SequenceEditor.SelectedStepDraft?.TargetId;
            if (!TryResolvePendingPlacementDraft()) return;
            if (!ReferenceEquals(project, CurrentProject) || !ReferenceEquals(sequence, SequenceEditor.SelectedSequence)
                || stepId != SequenceEditor.SelectedStep?.Id || axisId != SequenceEditor.SelectedStepDraft?.TargetId || !CanOpenStepAxisSettings()
                || !ReferenceEquals(target, _selectionSynchronization.FindStepAxisSettingsTarget())) return;
            _selectionSynchronization.SelectSequenceStepTarget();
            if (!ReferenceEquals(Layout.SelectedItem, target)) return;
            Navigation.OpenEquipmentWorkspaceCommand.Execute(null);
            if (Navigation.IsEquipmentWorkspace && ReferenceEquals(Layout.SelectedItem, target)) OpenEquipmentDriveTabCommand.Execute(null);
            if (!IsEquipmentDriveTabOpen || !ReferenceEquals(Layout.SelectedItem, target)) return;
            TeachingReturnsToProcess = true;
            if (sequence is not null && stepId is not null)
                Layout.SelectedComponentEditor?.Teaching?.ReviewStep(sequence, stepId, () =>
                    TeachingReturnsToProcess && IsEquipmentDriveTabOpen && Navigation.IsEquipmentWorkspace &&
                    ReferenceEquals(CurrentProject, project) && ReferenceEquals(Layout.SelectedItem, target) &&
                    ReferenceEquals(SequenceEditor.SelectedSequence, sequence) && SequenceEditor.SelectedStep?.Id == stepId &&
                    !SequenceEditor.HasPendingStepDraft);
        },
        _ => CanOpenStepAxisSettings());

    /// <summary>위치 티칭을 공정 편집의 스텝에서 열었는지. 위치 티칭의 복귀 단추가 [공정 편집으로]/[장치 배치로] 중 하나를 고른다(시안 teachClose).</summary>
    public bool TeachingReturnsToProcess
    {
        get => _teachingReturnsToProcess;
        private set { if (SetProperty(ref _teachingReturnsToProcess, value)) OnPropertyChanged(nameof(TeachingReturnText)); }
    }
    private bool _teachingReturnsToProcess;
    public string TeachingReturnText => OpenVisionLanguageService.Tr(_teachingReturnsToProcess ? "공정 편집으로" : "장치 배치로");
    /// <summary>위치 티칭 닫기. 스텝에서 왔으면 공정 편집으로(선택 스텝 유지), 아니면 같은 장치의 배치 탭으로 돌아간다. 미적용 변경은 각 명령의 기존 확인 경로를 탄다.</summary>
    // 가능 여부가 두 다른 명령을 따르므로 CommandManager 재질의로 갱신한다(CreateRelayCommand는 재질의를 끈다).
    public ICommand CloseTeachingCommand => _closeTeachingCommand ??= new RelayCommand(
        _ =>
        {
            if (TeachingReturnsToProcess) Navigation.OpenSequenceEditorCommand.Execute(null);
            else OpenEquipmentPropertiesCommand.Execute(null);
        },
        _ => !_disposed && !_sessionCloseRequested
            && (TeachingReturnsToProcess ? Navigation.OpenSequenceEditorCommand.CanExecute(null) : OpenEquipmentPropertiesCommand.CanExecute(null)));
    private ICommand? _closeTeachingCommand;

    public ICommand OpenEquipmentPropertiesCommand => _openEquipmentPropertiesCommand ??= CreateRelayCommand(
        _ =>
        {
            if (!TryResolvePendingPlacementDraft()) return;
            TeachingReturnsToProcess = false;
            IsEquipmentSinglePartCheckOpen = false;
            IsEquipmentDriveTabOpen = false;
            Navigation.IsInspectorOpen = true;
        },
        _ => !_isModeTransitioning && !_isApplyingProject
            && Navigation.IsEquipmentWorkspace
            && Layout.HasSelection
            && !IsStationUnitEditorOpen
            && !IsBulkMoveEditorOpen);

    public ICommand OpenEquipmentDriveTabCommand => _openEquipmentDriveTabCommand ??= CreateRelayCommand(
        _ =>
        {
            if (!TryResolvePendingPlacementDraft()) return;
            ShowEquipmentDriveTab();
        },
        _ => !_isModeTransitioning && !_isApplyingProject
            && Navigation.IsEquipmentWorkspace
            && Layout.HasSelection
            && !IsStationUnitEditorOpen
            && !IsBulkMoveEditorOpen);

    private void ShowEquipmentDriveTab()
    {
        TeachingReturnsToProcess = false;
        IsEquipmentSinglePartCheckOpen = false;
        IsEquipmentDriveTabOpen = true;
        Navigation.IsInspectorOpen = true;
    }

    private bool TryApplyTeachingBatch(TeachingBatchSelection selection)
    {
        if (selection is not { Axis: { } selectedAxis, Positions: { Count: > 0 }, Steps: not null }
            || Layout.SelectedItem?.Component is not { Kind: LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage } component
            || Layout.SelectedComponentEditor is not { Teaching: { } teaching } editor || Layout.Definition is not { } layout)
            return false;

        var project = CurrentProject;
        var axis = project.Axes.FirstOrDefault(candidate => candidate.Id == component.BehaviorBindingId);
        if (!ReferenceEquals(axis, selectedAxis)) return false;
        string axisId = selectedAxis.Id;
        string unit = selectedAxis.Unit;
        double min = selectedAxis.SoftLimitMin ?? 0;
        double max = selectedAxis.SoftLimitMax ?? 300;

        bool CanApplyCurrentSelection()
        {
            if (_disposed || _sessionCloseRequested || _isModeTransitioning || IsValidationBusy || IsEquipmentRunOpen
                || _equipmentInspectorManualBusy || _manualEquipment.IsStartingManualControl || _simulationSession.RunControl.IsBusy
                || !_layoutAuthoring.CanApplyDefinitionChange || !Navigation.IsEquipmentWorkspace || !Navigation.IsInspectorOpen
                || Navigation.IsModalOverlayOpen || IsEquipmentSinglePartCheckOpen || IsStationUnitEditorOpen || IsBulkMoveEditorOpen
                || Layout.IsHintDragging || Layout.IsHintPicking || Layout.SelectionCount != 1 || !ReferenceEquals(component, Layout.SelectedItem?.Component)
                || !ReferenceEquals(editor, Layout.SelectedComponentEditor) || !ReferenceEquals(teaching, editor.Teaching)
                || !ReferenceEquals(project, CurrentProject) || !ReferenceEquals(layout, Layout.Definition)
                || !project.Layouts.Contains(layout) || !layout.Components.Contains(component) || layout.Components.Count(item => item.Id == component.Id) != 1
                || component.BehaviorBindingId != axisId || selectedAxis.Id != axisId || selectedAxis.Unit != unit
                || !project.Axes.Contains(selectedAxis) || project.Axes.Count(item => item.Id == axisId) != 1
                || (selectedAxis.SoftLimitMin ?? 0) != min || (selectedAxis.SoftLimitMax ?? 300) != max
                || editor.HasPendingPlacementDraft || editor.HasPendingAxisDriveDraft || SequenceEditor.HasPendingStepDraft
                || teaching.PendingStepTarget is not null || !teaching.IsBatchReview
                || editor.SettingsFields.Any(field => field.Id != "teach" && !field.IsToggle && field.Value != field.Baseline))
                return false;

            var snapshot = _simulationSession.Engine.CurrentSnapshot;
            return snapshot.RunMode == SimulationRunMode.Paused && !snapshot.AutomaticRun.IsActive
                && snapshot.Sequences.All(sequence => sequence.Status != SequenceExecutionStatus.Running)
                && snapshot.Axes.All(item => item.State != AxisState.Moving && item.Velocity == 0);
        }

        if (!double.IsFinite(min) || !double.IsFinite(max) || min >= max || !CanApplyCurrentSelection()
            || !teaching.Validate(min, max, out var proposed, out _) || !CanApplyCurrentSelection()
            || selectedAxis.TeachingPositions is not { } positions || positions.Count != selection.OriginalPositions.Count
            || positions.Count != proposed.Count || positions.Any(entry =>
                !selection.OriginalPositions.TryGetValue(entry.Key, out var value) || value != entry.Value))
            return false;

        var changes = new Dictionary<string, TeachingPositionChange>(StringComparer.Ordinal);
        foreach (var change in selection.Positions)
        {
            if (change is null || string.IsNullOrWhiteSpace(change.Name) || string.IsNullOrWhiteSpace(change.NewName)
                || change.Name == change.NewName && change.Before == change.After || !double.IsFinite(change.Before) || !double.IsFinite(change.After)
                || change.After < min || change.After > max
                || !positions.TryGetValue(change.Name, out var before) || before != change.Before
                || !proposed.TryGetValue(change.NewName, out var after) || after != change.After
                || !changes.TryAdd(change.Name, change))
                return false;
        }

        var updatedPositions = new Dictionary<string, double>(positions.Comparer);
        foreach (var (name, value) in positions)
        {
            var change = changes.GetValueOrDefault(name);
            if (!updatedPositions.TryAdd(change?.NewName ?? name, change?.After ?? value)) return false;
        }

        var reviewed = new HashSet<SequenceStepDefinition>(ReferenceEqualityComparer.Instance);
        foreach (var target in selection.ReviewedSteps)
            if (target is null || !changes.ContainsKey(target.PositionName) || !target.IsCurrent(project, selectedAxis) || !reviewed.Add(target.Step))
                return false;

        var renamed = changes.Values.Where(change => change.Name != change.NewName).ToDictionary(change => change.Name, StringComparer.Ordinal);
        var newNames = renamed.Values.Select(change => change.NewName).ToHashSet(StringComparer.Ordinal);
        var stepUpdates = new Dictionary<SequenceStepDefinition, (string? Link, string Parameter)>(ReferenceEqualityComparer.Instance);
        foreach (var sequence in project.Sequences)
        foreach (var step in sequence.Steps)
        {
            if (step.Action != SequenceStepAction.MoveAxis || step.TargetId != axisId || step.TeachingPositionName is not { } name) continue;
            if (newNames.Contains(name) && !positions.ContainsKey(name)) return false;
            if (!renamed.ContainsKey(name)) continue;
            if (!reviewed.Contains(step)) return false;
            stepUpdates[step] = (null, step.Parameter);
        }

        var selectedSteps = new HashSet<SequenceStepDefinition>(ReferenceEqualityComparer.Instance);
        foreach (var target in selection.Steps)
        {
            if (target is null || !reviewed.Contains(target.Step) || !selectedSteps.Add(target.Step)
                || !changes.TryGetValue(target.PositionName, out var change) || !target.IsCurrent(project, selectedAxis)
                || !OpenVisionLab.Machine.Sequence.Authoring.TeachingPath.IsMoveInRange(selectedAxis,
                    change.After, target.Step, project.Sequences.First(sequence => sequence.Steps.Contains(target.Step)).Steps))
                return false;
            stepUpdates[target.Step] = (change.NewName, target.OriginalGoal == change.After ? target.Step.Parameter : change.After.ToString("R", CultureInfo.InvariantCulture));
        }

        Action? applyCaptureOffset = null;
        if (selection.CaptureOffset is { } offset &&
            (!ReferenceEquals(offset, teaching.PendingCaptureOffset) ||
             selection.Steps.Where(target => target.OriginalGoal != changes[target.PositionName].After).ToArray() is not [var move] ||
             (applyCaptureOffset = offset.Prepare(project, selectedAxis, move, changes[move.PositionName].After)) is null))
            return false;

        if (!_layoutAuthoring.TryCommitSequenceEdit(() =>
            {
                selectedAxis.TeachingPositions = updatedPositions;
                foreach (var (step, update) in stepUpdates)
                {
                    step.Parameter = update.Parameter;
                    step.TeachingPositionName = update.Link;
                }
                applyCaptureOffset?.Invoke();
            })) return false;

        if (ReferenceEquals(editor, Layout.SelectedComponentEditor)) editor.DiscardSettingsDraft();
        MarkProjectChanged();
        OnLayoutDefinitionChanged();
        InvalidateCommands();
        return true;
    }

    public ICommand OpenEquipmentSinglePartCheckCommand => _openEquipmentSinglePartCheckCommand ??= CreateAsyncCommand(
        async _ =>
        {
            if (Layout.SelectedItem?.Component is not { } part || IsEditLockedByRun
                || RuntimeProjection.ControlOwner != SimulationControlOwner.Definition || HasPendingPropertyInput) return;
            IsEquipmentSinglePartCheckOpen = true;
            IsEquipmentDriveTabOpen = false;
            Navigation.IsInspectorOpen = true;
            if (part.Kind is LayoutComponentKind.Camera or LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition) return;
            var project = CurrentProject;
            var revision = _projectLifecycle.Revision;
            await EquipmentObservation.RunAsync(project, part, SimulationFixedStep,
                () => BuildRuntimeConfiguration(project, CurrentProjectPath),
                () => !_disposed && !_sessionCloseRequested && IsEquipmentSinglePartCheckOpen && Navigation.IsEquipmentWorkspace
                    && !IsEditLockedByRun && ReferenceEquals(CurrentProject, project) && _projectLifecycle.Revision == revision
                    && Layout.SelectedItem?.Id == part.Id,
                FaultManager.CaptureObservationStimuli());
        },
        _ => !_isModeTransitioning && !_isApplyingProject
            && !IsEditLockedByRun && RuntimeProjection.ControlOwner == SimulationControlOwner.Definition && !HasPendingPropertyInput
            && Navigation.IsEquipmentWorkspace
            && Layout.SelectionCount == 1
            && !IsStationUnitEditorOpen
            && !IsBulkMoveEditorOpen);

    public ICommand ApplyBulkMoveCommand => _applyBulkMoveCommand ??= CreateRelayCommand(
        _ => ApplyBulkMove(),
        _ => IsBulkMoveEditorOpen && !Layout.HasLockedSelection
            && IsSceneEditable
            && Layout.HasSelection
            && (UsesBulkMoveAnchor ? _bulkMoveReview is { CanApply: true } && Layout.SelectedItems.SequenceEqual(_bulkMoveItems)
                : TryGetBulkMoveOffsets(out var ignoredX, out var ignoredZ)));

    public ICommand CancelBulkMoveCommand => _cancelBulkMoveCommand ??= CreateRelayCommand(
        _ => IsBulkMoveEditorOpen = false,
        _ => IsBulkMoveEditorOpen);

    public ICommand DeleteLayoutComponentCommand => _layoutAuthoring.DeleteLayoutComponentCommand;

    public ICommand SceneSelectionRequestedCommand => _layoutAuthoring.SceneSelectionRequestedCommand;

    public object? SequenceClickRecorder => _authoringTools?.ClickRecorder;
    public object? GhostDraft => _authoringTools?.GhostDraft;
    internal readonly IAuthoringTools? _authoringTools;

    public ICommand CloneUnitCommand { get; }
    public ICommand ProcessTemplateCommand { get; }
    public ICommand SaveUnitBlueprintCommand { get; }
    public ICommand OpenUnitBlueprintLibraryCommand { get; }
    public ICommand OpenFloorZoneCommand { get; }
    public ICommand OpenSceneLayersCommand { get; }
    public ICommand OpenDeviceCatalogCommand { get; }
    public ICommand OpenBlockTemplateCommand { get; }
    public ICommand OpenSensorCommandDraftCommand { get; }
    public ICommand OpenIntegrationWizardCommand { get; }

    private void OpenMenuStepDraft(StepDraftKind kind) =>
        _mainWpfInteractionHost.OpenStepDraft(MachineModules.Current.Get<IAuthoringShellModule>(), kind, SequenceEditor);

    internal void RaiseStationChoicesChanged()
    {
        OnPropertyChanged(nameof(ProjectStations));
        OnPropertyChanged(nameof(ProjectUnits));
        OnPropertyChanged(nameof(StationUnitStationChoices));
    }

    private ICommand? _recordableSceneSelection;
    private ICommand? _recordableScenePick;
    // 시안 r225AutoInfo의 안내 창. 화면 없는 시험에서 바꿔 끼울 수 있게 속성으로 둔다.
    internal Action<MainViewModel>? SequenceGenerationInfoPresenter { get; set; }

    // 시안 r47 act 래퍼: 적용하지 않은 클릭 기록이 있으면 레시피를 바꾸는 동작(새로 만들기 · 열기 · 복구 파일 · 예제 · 첫 사용 · 닫기 · 공정 시작)
    // 대신 "미적용 클릭 기록이 있습니다"를 보이고 멈춘다. 예전에는 문서를 바꾸면 기록이 알림 없이 사라졌다(CompleteProjectRuntimeApplication의 Cancel).
    private bool TryResolvePendingClickRecording() => _disposed || _authoringTools?.TryResolvePendingRecording() != false;

    // 시안 r225AutoInfo: 하단 도크(와 장치 라이브러리)의 자동 생성 칩도 흐름도 칩처럼 "자동 생성 상태" 창을 연다. 창의 고칠 단추는 그 명령을 지금 실행할 수 있을 때만 보인다.
    // 상태가 없을 때(None) 도크 칩 문구는 [기본 시퀀스 자동 생성]이라 예전처럼 바로 만든다.
    private ICommand? _showSequenceGenerationInfoCommand;
    public ICommand ShowSequenceGenerationInfoCommand => _showSequenceGenerationInfoCommand ??= CreateRelayCommand(_ =>
    {
        if (SequenceEditor.GenerationState != SequenceGenerationState.None) SequenceGenerationInfoPresenter?.Invoke(this);
        else if (GenerateUnitSequenceCommand.CanExecute(null)) GenerateUnitSequenceCommand.Execute(null);
    }, _ => SequenceEditor.GenerationState != SequenceGenerationState.None || GenerateUnitSequenceCommand.CanExecute(null));
    public ICommand RecordableSceneSelectionCommand => _recordableSceneSelection ??= CreateRelayCommand(parameter =>
    {
        if (Navigation.IsEquipmentWorkspace && Keyboard.Modifiers == ModifierKeys.None
            && parameter is LayoutItem { Component: { } part } && _authoringTools?.TryConsumeSceneClick(part) == true) return;
        if (SceneSelectionRequestedCommand.CanExecute(parameter)) SceneSelectionRequestedCommand.Execute(parameter);
    }, parameter => SceneSelectionRequestedCommand.CanExecute(parameter));
    public ICommand RecordableScenePickCommand => _recordableScenePick ??= CreateRelayCommand(parameter =>
    {
        // 이동 도구에서는 누를 때(끌기 준비 선택)와 뗄 때 고르기가 한 번씩 와서, 누를 때 고르기는 기록하지 않고 평소처럼 선택한다.
        if (Navigation.IsEquipmentWorkspace && parameter is View.Scene.MachineScene3DViewport.Scene3DPick
                { Toggle: false, SingleDevice: false, Item.Component: { } part }
            && Mouse.LeftButton != MouseButtonState.Pressed
            && _authoringTools?.TryConsumeSceneClick(part) == true) return;
        if (Layout.SelectScenePickCommand.CanExecute(parameter)) Layout.SelectScenePickCommand.Execute(parameter);
        // 3D 미리보기는 평면 보기와 달리 BrowsePickCompletedCommand가 없어, 일반 클릭으로 고른 항목을 튜토리얼 3단계에도 알린다.
        if (parameter is View.Scene.MachineScene3DViewport.Scene3DPick { Toggle: false, Item: { } picked } && ReferenceEquals(picked, Layout.SelectedItem))
            OnLessonScenePick(picked.Component);
    }, parameter => Layout.SelectScenePickCommand.CanExecute(parameter));

    public ICommand SceneMoveRequestedCommand => _layoutAuthoring.SceneMoveRequestedCommand;
    public ICommand AlignConveyorCommand { get; }
    public ICommand ReviewAlignmentCommand { get; }
    public ICommand ShowPlacementImpactCommand { get; }
    public ICommand SuggestPlacementCommand { get; }
    public ICommand ReplaceDeviceCommand { get; }
    public ICommand CheckLayoutClearanceCommand { get; }
    public ICommand CheckConveyorTransferCommand { get; }

    public ICommand SceneMarqueeSelectionRequestedCommand => _layoutAuthoring.SceneMarqueeSelectionRequestedCommand;

    public ICommand SceneTransformRequestedCommand => _layoutAuthoring.SceneTransformRequestedCommand;

    // 팔레트 카드를 놓으면 클릭 추가와 같은 메서드(AddEquipmentPaletteCard)를 놓은 위치로 부른다. 카드가 없으면(왼쪽 라이브러리 끌기) 기존 흐름.
    public ICommand SceneLibraryComponentDropRequestedCommand => _sceneLibraryComponentDropRequestedCommand ??= CreateRelayCommand(
        parameter =>
        {
            if (parameter is SceneLibraryComponentDropRequest { Card: { } card } request)
                AddEquipmentPaletteCard(card, request.WorldPoint.X, request.WorldPoint.Y);
            else
                _layoutAuthoring.SceneLibraryComponentDropRequestedCommand.Execute(parameter);
        },
        parameter => parameter is SceneLibraryComponentDropRequest { Card: { } card }
            ? CanAddEquipmentPaletteCard(card)
            : _layoutAuthoring.SceneLibraryComponentDropRequestedCommand.CanExecute(parameter));

    public ICommand NudgeLayoutComponentCommand => _layoutAuthoring.NudgeLayoutComponentCommand;

    public ICommand AlignLayoutSelectionCommand => _layoutAuthoring.AlignLayoutSelectionCommand;

    public ICommand ChangeLayoutLayerOrderCommand => _layoutAuthoring.ChangeLayoutLayerOrderCommand;

    public ICommand GenerateUnitSequenceCommand => _layoutAuthoring.GenerateUnitSequenceCommand;

    // R453 스텝 넣기 창의 [분기 넣기]: 편집 잠금 알림과 성공 · 실패 알림이 함께 나오는 TryAddJudgmentBranch로 잇는다.
    private RelayCommand? _addJudgmentBranchCommand;
    public ICommand AddJudgmentBranchCommand => _addJudgmentBranchCommand ??= new RelayCommand(_ =>
    {
        if (ResolveSequenceGenerationUnitId() is { } unitId) TryAddJudgmentBranch(unitId);
    });

    public ICommand TurnOffSequenceGenerationCommand => _layoutAuthoring.TurnOffSequenceGenerationCommand;

    internal IReadOnlyList<string> LayoutEditNames(bool redo) => _layoutAuthoring.EditNames(redo);
    public ICommand UndoLayoutEditCommand => _layoutAuthoring.UndoLayoutEditCommand;

    public ICommand RedoLayoutEditCommand => _layoutAuthoring.RedoLayoutEditCommand;

    public ICommand UndoLayoutEditKeyCommand => _layoutAuthoring.UndoLayoutEditKeyCommand;

    public ICommand RedoLayoutEditKeyCommand => _layoutAuthoring.RedoLayoutEditKeyCommand;

    public ICommand CopyLayoutSelectionCommand => _layoutAuthoring.CopyLayoutSelectionCommand;

    public ICommand DuplicateLayoutSelectionCommand => _layoutAuthoring.DuplicateLayoutSelectionCommand;

    public ICommand CreateLayoutGroupCommand => _layoutAuthoring.CreateLayoutGroupCommand;

    public ICommand UngroupLayoutSelectionCommand => _layoutAuthoring.UngroupLayoutSelectionCommand;

    public ICommand PasteLayoutSelectionCommand => _layoutAuthoring.PasteLayoutSelectionCommand;

    public ICommand? ReturnToProcessPlanCommand => _recipeAuthoring?.ProcessPlanReview.ReturnToProcessPlanCommand;

    public ICommand? PreviousProcessPlanReviewStepCommand => _recipeAuthoring?.ProcessPlanReview.PreviousStepCommand;

    public ICommand? NextProcessPlanReviewStepCommand => _recipeAuthoring?.ProcessPlanReview.NextStepCommand;

    public ICommand ExitCommand => _exitCommand ??= CreateRelayCommand(_ => _mainWpfInteractionHost.RequestApplicationClose());

    #endregion

    #region Project File Operations

    internal bool TryResolvePendingPlacementDraft()
    {
        if (SequenceEditor is not null && !SequenceEditor.ResolvePendingStepDraft()) return false;
        return ResolvePendingInspectorDraft();
    }

    /// <summary>장비 배치 속성 열의 적용하지 않은 변경(장치 속성 초안)만 확인한다. 시퀀스 편집기의 스텝 고르기도 이 확인을 거친다(시안 v24 V9-b).</summary>
    private bool ResolvePendingInspectorDraft()
    {
        var editor = Layout?.SelectedComponentEditor;
        if (editor is null || !editor.HasPendingInspectorDraft) return true;
        if (_isResolvingPlacementDraft) return false;

        _isResolvingPlacementDraft = true;
        try
        {
            switch (PlacementDraftPrompt())
            {
                case PlacementDraftDecision.Apply:
                    return editor.TryApplyInspectorDraft();
                case PlacementDraftDecision.Discard:
                    editor.DiscardInspectorDraft();
                    return true;
                default:
                    return false;
            }
        }
        finally
        {
            _isResolvingPlacementDraft = false;
        }
    }

    internal bool IsSelectionHistoryBlocked => _disposed || _isApplyingProject || _isResolvingPlacementDraft
        || IsStartupChoiceVisible || Navigation.IsModalOverlayOpen || Navigation.IsCommandPaletteOpen
        || IsNewProjectNameDialogOpen || IsStationUnitEditorOpen || IsEquipmentComponentLibraryDialogOpen
        || IsBulkMoveEditorOpen || IsRecipeGalleryOpen || SequenceEditor.QuickEdit.IsOpen
        || SequenceEditor.IsSelectingRouteDestination || SequenceEditor.IsStepTestBusy || Layout.IsHintDragging || Layout.IsHintPicking
        || RunHistory.HasUnfinishedChange;

    internal bool TryResolveSelectionHistoryTransition() => !IsSelectionHistoryBlocked && TryResolvePendingPlacementDraft();

    internal Task<bool> OpenProjectAsync(string path) => TryResolvePendingPlacementDraft()
        ? _projectLifecycle.OpenProjectAsync(path)
        : Task.FromResult(false);

    internal Task<bool> OpenProjectReplacingCurrentAsync(string path) =>
        _projectLifecycle.OpenProjectReplacingCurrentAsync(path, TryResolvePendingPlacementDraft);

    private Task<bool> MeasureRecipeCreationAsync(Func<Task<bool>> create) => _runTools?.MeasureRecipeCreationAsync(create) ?? create();

    internal Task<bool> CreateNewProjectAsync() => TryResolvePendingPlacementDraft()
        ? MeasureRecipeCreationAsync(() => _projectLifecycle.CreateNewProjectAsync())
        : Task.FromResult(false);

    internal Task<bool> CreateNewProjectAsync(string? name, Action<MachineProjectDocument>? seed = null)
    {
        if (!ProjectLifecycleCoordinator.TryNormalizeNewProjectName(name, out var normalizedName)
            || !TryResolvePendingPlacementDraft())
        {
            return Task.FromResult(false);
        }

        return MeasureRecipeCreationAsync(() => _projectLifecycle.CreateNewProjectAsync(normalizedName, seed));
    }

    // 시안의 새 레시피: ST-01 "그룹 1" 아래 빈 유닛 U-01 "유닛 1"(장치 · 스텝 없음)로 시작한다. 새 문서에 미리 넣어 미저장 변경 · 편집 이력이 생기지 않는다.
    private static void SeedEmptyFirstUnit(MachineProjectDocument project)
    {
        var unitName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.QuickUnitName", "유닛 {0}", "Unit {0}"), 1);
        var station = new MachineStationDefinition { Id = QuickAddProcessUnit.DefaultStationId, Name = OpenVisionLanguageService.T("RecipeStart.BasicUnit.GroupName") };
        station.Units.Add(new MachineUnitDefinition
        {
            Id = QuickAddProcessUnit.NextUnitId(Array.Empty<string>()),
            Name = unitName,
            SlotName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), unitName),
            BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(0),
            Goal = new UnitProcessGoalDefinition { Kind = "common" }
        });
        project.Stations.Add(station);
    }

    internal async Task<bool> ConfirmNewProjectNameAsync()
    {
        if (!IsNewProjectNameDialogOpen || IsNewProjectNameConfirming || _disposed || _isApplyingProject || IsValidationBusy)
        {
            return false;
        }

        _newProjectNameValidationAttempted = true;
        OnPropertyChanged(nameof(NewProjectNameValidationText));
        OnPropertyChanged(nameof(HasNewProjectNameValidationError));
        if (!ProjectLifecycleCoordinator.TryNormalizeNewProjectName(NewProjectNameDraft, out var name))
        {
            return false;
        }

        IsNewProjectNameConfirming = true;
        try
        {
            if (!await CreateNewProjectAsync(name, SeedEmptyFirstUnit)) return false;
            Layout.ShowOverview();
            CloseNewProjectNameDialog();
            return true;
        }
        finally { IsNewProjectNameConfirming = false; }
    }

    private void OpenNewProjectNameDialog()
    {
        if (!TryResolvePendingClickRecording()) return;
        _newProjectNameValidationAttempted = false;
        OnPropertyChanged(nameof(NewProjectNameValidationText));
        OnPropertyChanged(nameof(HasNewProjectNameValidationError));
        NewProjectNameDraft = OpenVisionLanguageService.T("Project.NewRecipeDefaultName");
        IsNewProjectNameDialogOpen = true;
    }

    private void CloseNewProjectNameDialog()
    {
        _newProjectNameValidationAttempted = false;
        IsNewProjectNameDialogOpen = false;
        OnPropertyChanged(nameof(NewProjectNameValidationText));
        OnPropertyChanged(nameof(HasNewProjectNameValidationError));
    }

    private void OnBlankLayoutStarted()
    {
        if (_disposed)
        {
            return;
        }

        StatusMessage = OpenVisionLanguageService.T("Scene.BlankLayoutReadyStatus");
        InvalidateCommands();
    }

    private async Task OpenBundledSampleAsync()
    {
        if (!TryResolvePendingPlacementDraft()) return;
        var before = CurrentProject.Id;
        var openedFromWelcome = Navigation.IsStartupChoiceVisible;
        // 시안 [검사 장비 예제 열기]는 exampleRecipe("컨베이어 검사 셀": 검사 컨베이어 유닛 · 장치 12 · 스텝 26)를 연다.
        // 예전에는 번들 파일(Samples/R19InspectionFlow.ovmachine, OHT 컨베이어 유닛)을 열어 시안과 장치 · 이름이 달랐다.
        var error = await _projectLifecycle.OpenGeneratedSampleAsync(OpenVisionLanguageService.T("InspectionExample.Recipe"), BuildInspectionExample);
        if (error is not null) { ReportBasicUnitFailure(error); return; }
        if (CurrentProject.Id == before) return;
        if (openedFromWelcome) Navigation.IsSimulationOverviewWorkspace = true;
        if (Navigation.IsSimulationOverviewWorkspace && !Layout.HasSelection &&
            Layout.Items.FirstOrDefault(item => item.Component?.Kind == LayoutComponentKind.Conveyor) is { } conveyor)
        {
            var openedStatus = StatusMessage;
            Layout.Select(conveyor.Id);
            StatusMessage = openedStatus;
        }
        ShowToast(OpenVisionLanguageService.T("Shell.SampleOpenedToast"));
    }

    private async Task OpenLargeLayoutSampleAsync()
    {
        if (!TryResolvePendingPlacementDraft()) return;
        var before = CurrentProject.Id;
        await _projectLifecycle.OpenLargeLayoutSampleAsync();
        // 숫자는 번들 대규모 예제 값(유닛 10 · 장치 120 · 스텝 100) 그대로다.
        if (CurrentProject.Id != before) ShowToast(OpenVisionLanguageService.T("Shell.LargeLayoutToast", "유닛 10 · 장치 120 · 100개 스텝 대규모 설비 모드로 확장되었습니다.", "Expanded to large-plant mode: 10 units, 120 devices, 100 steps."));
    }

    private bool ResolveCameraDrafts()
    {
        if (_disposed || _camera is null) return true;
        var source = Camera.ImageSourceEditor;
        var capture = Camera.CaptureEditor;
        var pixel = capture.PixelInspectionEditor;
        var selected = Camera.SelectedCameraId;
        var pending = CurrentProject.Devices.Where(device => device.Kind == DeviceKind.Camera)
            .Select(device => device.Id)
            .Where(id => source.HasDraftFor(id) || capture.HasCaptureDraft(id) || capture.HasInspectionDraft(id)
                || pixel.HasDraftFor(id))
            .ToArray();
        if (pending.Length == 0) return true;
        if (_isResolvingPlacementDraft) return false;

        _isResolvingPlacementDraft = true;
        try
        {
            foreach (var id in pending)
            {
                if (Camera.SelectedCameraId != id) Camera.SelectedCameraId = id;
                if (Camera.SelectedCameraId != id) return false;
                if (!Resolve(id, "Camera.Source", source.HasDraftFor, source.ApplyCommand,
                        () => source.RevertCommand.Execute(null), () => source.ValidationText)
                    || !Resolve(id, "Camera.NumericalSourceBadge", capture.HasCaptureDraft, capture.ApplyCommand,
                        capture.DiscardCaptureDraft, () => capture.Status)
                    || !Resolve(id, "Camera.InspectionConnection", capture.HasInspectionDraft, capture.ApplyInspectionCommand,
                        capture.DiscardInspectionDraft, () => capture.Status)
                    || !Resolve(id, "Camera.Pixel.Title", pixel.HasDraftFor, pixel.ApplyCommand,
                        pixel.DiscardDraft, () => pixel.Status))
                    return false;
            }
            return true;
        }
        finally
        {
            _pendingDraftChangeLines = [];
            _isResolvingPlacementDraft = false;
            if (Camera.SelectedCameraId != selected) Camera.SelectedCameraId = selected;
        }

        bool Resolve(string id, string key, Func<string, bool> dirty, ICommand apply, Action discard, Func<string> status)
        {
            if (!dirty(id)) return true;
            _pendingDraftChangeLines = [$"{ScreenNames.Device(CurrentProject, id)} · {OpenVisionLanguageService.T(key)}"];
            switch (PlacementDraftPrompt())
            {
                case PlacementDraftDecision.Apply:
                    if (apply.CanExecute(null)) apply.Execute(null);
                    if (!dirty(id)) return true;
                    ShowToast(status());
                    return false;
                case PlacementDraftDecision.Discard:
                    discard();
                    return !dirty(id);
                default:
                    return false;
            }
        }
    }

    internal Task SaveProjectAsync(string path) => TryResolvePendingPlacementDraft() && ResolveCameraDrafts()
        ? _projectLifecycle.SaveProjectAsync(path)
        : Task.FromException(new OperationCanceledException("Placement changes remain unapplied."));


    private async Task<bool> TrySaveCurrentProjectAsync(bool saveAs = false)
    {
        var lessonSave = saveAs ? null : Lessons?.BeginSave();
        if (!TryResolvePendingPlacementDraft() || !ResolveCameraDrafts()) return false;
        var attempt = await _projectLifecycle.TrySaveCurrentProjectWithResultAsync(saveAs);
        bool saved = attempt.IsSuccessful;
        if (!_disposed)
            lessonSave?.Invoke(!HasUnsavedChanges && attempt.Save is { Applied: true } result ? result.Receipt.SavedPath : null);
        if (saved && !_disposed && attempt.Save is { } write)
        {
            var key = !write.Applied ? "Shell.SavedSnapshot" : saveAs ? "Shell.SaveAsToast" : "Shell.SavedToast";
            ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), Path.GetFileName(write.Receipt.SavedPath)));
        }
        return saved;
    }

    // 시안 firstUseRecipe: 기본 예제에서 3D 카메라를 뺀 2D 레시피(이 코드의 기본 유닛은 2D 카메라만 가진다). 이동 확인은 CreateNewProjectAsync가 한다.
    // 카메라 소스 파일은 시안도 fileId를 비워 두므로 미리 고르지 않는다.
    internal async Task<bool> OpenFirstUseRecipeAsync(bool builtIn = false)
    {
        var name = builtIn ? OpenVisionLanguageService.T("FirstUse.BuiltInRecipeName") : OpenVisionLanguageService.T("InspectionExample.Standard2DTemplate");
        if (!await StartWithBasicUnitAsync(name)) return false;
        if (builtIn)
        {
            CurrentProject.BuiltInFirstUseExample = true;
            CurrentProject.Simulation.AutomaticRun = new AutomaticRunDefinition { SequenceId = CurrentProject.Sequences.Single().Id };
        }
        else CurrentProject.FirstUse = true;
        // 시안 firstUseRecipe: 판정 공급자 2D · 블록 모드 · 타임아웃 3 s. 실행 투입 1개 · NG 샘플 없음은 기존 MaterialFlow 값을 쓴다.
        CurrentProject.MaterialFlow.TotalFeedCount = builtIn ? 3 : 1;
        CurrentProject.MaterialFlow.NgSampleRule = builtIn && MaterialFlowRuntimeProviders.IsAvailable ? NgSampleRule.Every3 : NgSampleRule.None;
        var provider = builtIn ? CameraInspectionProvider.BuiltIn : CameraInspectionProvider.External2D;
        foreach (var camera in CurrentProject.Devices.Select(device => device.Camera).OfType<VirtualCameraDefinition>())
            camera.Inspection = new CameraInspectionDefinition { Provider = provider, Mode = CameraInspectionResultMode.Block, TimeoutSeconds = 3 };
        foreach (var unit in CurrentProject.Stations.SelectMany(station => station.Units)) unit.Goal = new UnitProcessGoalDefinition { Kind = "sort" };
        MarkProjectChanged();
        if (builtIn)
        {
            RunMode = RunExecutionMode.Recipe;
            Navigation.IsSimulationOverviewWorkspace = true;
        }
        else Navigation.OpenInspectionStatusCommand.Execute(null);
        return true;
    }

    // 시안 "표준 2D 비전 검사 라인": 장치 11개 · 시퀀스 24카드 템플릿(Standard2DInspectionTemplate). StartWithBasicUnitAsync와 같은 순서로 열되 "유닛 추가됨" 알림은 내지 않는다(호출부가 "템플릿을 열었습니다"를 띄운다).
    internal Task<bool> OpenStandard2DTemplateAsync() =>
        MeasureRecipeCreationAsync(OpenStandard2DTemplateCoreAsync);

    private async Task<bool> OpenStandard2DTemplateCoreAsync()
    {
        var groupName = OpenVisionLanguageService.T("InspectionExample.Station");
        var unitName = OpenVisionLanguageService.T("InspectionExample.Unit");
        if (!ProjectLifecycleCoordinator.TryNormalizeNewProjectName(OpenVisionLanguageService.T("InspectionExample.Standard2DTemplate"), out var name)
            || !TryResolvePendingPlacementDraft() || !await _projectLifecycle.CreateNewProjectAsync(name)) return false;
        var unit = new MachineUnitDefinition
        {
            Id = QuickAddProcessUnit.NextUnitId(CurrentProject.Stations.SelectMany(station => station.Units).Select(item => item.Id)),
            Name = unitName,
            SlotName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), unitName),
            BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(0)
        };
        string? error = null;
        if (!_layoutAuthoring.TryApplyDefinitionChange(() =>
            {
                var station = new MachineStationDefinition { Id = QuickAddProcessUnit.DefaultStationId, Name = groupName };
                CurrentProject.Stations.Add(station);
                station.Units.Add(unit);
                error = Standard2DInspectionTemplate.Build(CurrentProject, unit);
            }, includeStations: true)) error ??= "The layout edit was not admitted.";
        if (error is not null)
        {
            if (UndoLayoutEditCommand.CanExecute(null)) UndoLayoutEditCommand.Execute(null);
            ReportBasicUnitFailure(error);
            return false;
        }

        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        OnPropertyChanged(nameof(ProjectStations));
        OnPropertyChanged(nameof(ProjectUnits));
        OnPropertyChanged(nameof(StationUnitStationChoices));
        Layout.ShowUnit(unit.Id);
        InvalidateCommands();
        Navigation.OpenEquipmentWorkspaceCommand.Execute(null);
        _runtimeObservabilityJournal.Log("Project", "Created standard 2D inspection template");
        return true;
    }

    // 시안 [검사 장비 예제 열기](exampleRecipe "컨베이어 검사 셀")와 같은 장치 12개 · 스텝 26개 예제를 문서로 먼저 만든 뒤 예제 열기 전환으로 연다.
    // 편집 기록 없이 열려 저장 안 한 변경이 없고(Rev.1), 고치지 않고 닫으면 저장을 묻지 않는다(예전 번들 예제 파일과 같은 동작).
    private static string? BuildInspectionExample(MachineProjectDocument project)
    {
        var unitName = OpenVisionLanguageService.T("InspectionExample.Unit");
        var unit = new MachineUnitDefinition
        {
            Id = QuickAddProcessUnit.NextUnitId([]),
            Name = unitName,
            SlotName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), unitName),
            BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(0)
        };
        var station = new MachineStationDefinition { Id = QuickAddProcessUnit.DefaultStationId, Name = OpenVisionLanguageService.T("InspectionExample.Station") };
        project.Stations.Add(station);
        station.Units.Add(unit);
        var error = Standard2DInspectionTemplate.BuildInspectionExample(project, unit);
        // 빈 문서에 부품을 넣으면 배치가 "Main Cell"로 만들어진다. 검증 화면 머리가 배치 이름을 쓰므로 시안처럼 유닛 이름이 보이게 한다.
        if (error is null && project.Layouts.Count == 1) project.Layouts[0].Name = unitName;
        return error;
    }

    // 예제 · 템플릿 목록의 표준 2D 행과 되돌리기만 이 전환을 사용한다.
    internal Task<bool> OpenStandard2DTemplateWithUndoAsync() =>
        MeasureRecipeCreationAsync(OpenStandard2DTemplateWithUndoCoreAsync);

    private async Task<bool> OpenStandard2DTemplateWithUndoCoreAsync()
    {
        bool CanTransition() => !_disposed && !_sessionCloseRequested && !_isApplyingProject
            && !IsModeTransitioning && !IsValidationBusy && !IsRunning && !HasActiveSimulationRun;
        if (!CanTransition() || !TryResolvePendingPlacementDraft()) return false;

        try
        {
            string? unitId = null;
            var undo = await _projectLifecycle.OpenStandardTemplateWithUndoAsync(
                OpenVisionLanguageService.T("InspectionExample.Standard2DTemplate"),
                project =>
                {
                    var unitName = OpenVisionLanguageService.T("InspectionExample.Unit");
                    var unit = new MachineUnitDefinition
                    {
                        Id = QuickAddProcessUnit.NextUnitId(Array.Empty<string>()),
                        Name = unitName,
                        SlotName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), unitName),
                        BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(0)
                    };
                    project.Stations.Add(new MachineStationDefinition
                    {
                        Id = QuickAddProcessUnit.DefaultStationId,
                        Name = OpenVisionLanguageService.T("InspectionExample.Station"),
                        Units = [unit]
                    });
                    unitId = unit.Id;
                    return Standard2DInspectionTemplate.Build(project, unit);
                },
                CaptureReversibleProjectPresentation,
                CanTransition,
                ReportBasicUnitFailure);
            if (undo is null) return false;

            if (unitId is not null) Layout.ShowUnit(unitId);
            OnPropertyChanged(nameof(HasUnsavedChanges));
            RefreshProjectIdentity();
            _runtimeObservabilityJournal.Log("Project", "Created standard 2D inspection template");
            ShowToast(OpenVisionLanguageService.Tr("템플릿을 열었습니다"), OpenVisionLanguageService.T("R24.Revert"),
                () => _ = RestoreRecipeBeforeTemplateAsync(undo, CanTransition));
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Template open failed: " + ex);
            ShowToast(OpenVisionLanguageService.T("InternalError.RestoreFailed"));
            return false;
        }
    }

    private Action CaptureReversibleProjectPresentation()
    {
        var layout = _layoutAuthoring.CaptureRollbackPoint();
        int workspace = Navigation.SelectedWorkspaceIndex;
        int tab = Navigation.SelectedDocumentTabIndex;
        string? unit = Layout.ActiveUnitId;
        string? station = Layout.ActiveStationId;
        string? sequence = SequenceEditor.SelectedSequence?.Id;
        string? step = SequenceEditor.SelectedStep?.Id;
        return () =>
        {
            Navigation.SelectedWorkspaceIndex = workspace;
            Navigation.SelectedDocumentTabIndex = tab;
            if (unit is not null) Layout.ShowUnit(unit);
            else if (station is not null) Layout.ShowStation(station);
            else Layout.ShowOverview();
            if (sequence is not null) SequenceEditor.SelectSequence(sequence);
            SequenceEditor.SelectedStep = SequenceEditor.Steps.FirstOrDefault(item => item.Id == step);
            _layoutAuthoring.Rollback(layout);
            Layout.SelectMany(layout.State.SelectedComponentIds, layout.State.PrimaryComponentId);
        };
    }

    private async Task RestoreRecipeBeforeTemplateAsync(ProjectTemplateUndo undo, Func<bool> canTransition)
    {
        try
        {
            if (!await _projectLifecycle.RestoreTemplateAsync(
                    undo, canTransition, applying => _isApplyingHistoricalDraft = applying))
            {
                ShowToast(OpenVisionLanguageService.T("InternalError.RestoreFailed"));
                return;
            }

            OnPropertyChanged(nameof(HasUnsavedChanges));
            RefreshProjectIdentity();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Template undo failed: " + ex);
            ShowToast(OpenVisionLanguageService.T("InternalError.RestoreFailed"));
        }
    }

    private async Task<bool> StartWithBasicUnitAsync(string? recipeName = null)
    {
        var groupName = OpenVisionLanguageService.T("RecipeStart.BasicUnit.GroupName");
        var unitName = OpenVisionLanguageService.T("RecipeStart.BasicUnit.UnitName");

        // 새 레시피를 열기 전에 임시 문서에서 같은 구성을 먼저 만들어, 실패하면 시작 화면에 남긴다.
        var trialUnit = new MachineUnitDefinition { Id = "trial-unit", Name = unitName, BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(0) };
        var trial = new MachineProjectDocument { Stations = [new() { Id = "trial-group", Name = groupName, Units = [trialUnit] }] };
        var trialError = TryBuildBasicUnit(trial, trialUnit);
        if (trialError is null && UnitSequenceGenerationWorkflow.Apply(trial, null).ChangedUnitIds.Count == 0) trialError = "Sequence generation produced no sequence.";
        if (trialError is not null)
        {
            ReportBasicUnitFailure(trialError);
            return false;
        }

        if (!await CreateNewProjectAsync(recipeName ?? OpenVisionLanguageService.T("RecipeStart.BasicUnit.RecipeName"))) return false;
        // 시안과 같은 ID 규칙(ST-01 · U-01, 빠른 유닛 추가와 같음). 스테이션 · 유닛 · 장치 · 값 · 자동 생성 켜짐을 편집 이력 한 건으로 묶는다.
        var unit = new MachineUnitDefinition
        {
            Id = QuickAddProcessUnit.NextUnitId(CurrentProject.Stations.SelectMany(station => station.Units).Select(item => item.Id)),
            Name = unitName,
            SlotName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), unitName),
            BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(0)
        };
        string? error = null;
        if (!_layoutAuthoring.TryApplyDefinitionChange(() =>
            {
                var station = new MachineStationDefinition { Id = QuickAddProcessUnit.DefaultStationId, Name = groupName };
                CurrentProject.Stations.Add(station);
                station.Units.Add(unit);
                error = TryBuildBasicUnit(CurrentProject, unit);
            }, includeStations: true)) error ??= "The layout edit was not admitted.";
        if (error is null && !CurrentProject.Sequences.Any(sequence => sequence.UnitId == unit.Id && sequence.Steps.Count > 0)) error = "Sequence generation produced no sequence.";
        if (error is not null)
        {
            if (UndoLayoutEditCommand.CanExecute(null)) UndoLayoutEditCommand.Execute(null);
            ReportBasicUnitFailure(error);
            return false;
        }

        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        OnPropertyChanged(nameof(ProjectStations));
        OnPropertyChanged(nameof(ProjectUnits));
        OnPropertyChanged(nameof(StationUnitStationChoices));
        Layout.ShowUnit(unit.Id);
        InvalidateCommands();
        StatusMessage = OpenVisionLanguageService.T("RecipeStart.BasicUnit.Done");
        ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.QuickUnitAdded", "{0} 유닛이 추가되고 3D 뷰가 이동했습니다.", "Unit {0} was added and the 3D view moved."), unit.Id) + OpenVisionLanguageService.Tr(" · 판정 분기와 NG 푸셔 경로 · NG 배출 박스(EX-02)까지 만들었습니다"));
        _runtimeObservabilityJournal.Log("Project", "Created basic unit recipe");
        return true;
    }

    private void ReportBasicUnitFailure(string detail)
    {
        StatusMessage = OpenVisionLanguageService.T("Layout.Add.InvalidDefinition");
        _runtimeObservabilityJournal.Log("Project", $"Basic unit rejected · {detail}");
        ProjectOpenFailurePresenter(detail);
    }

    // 시안 r66QuickAddProcessUnit(spec5 338행): 그룹이 없으면 ST-01을 만들고, 첫 그룹에 U-nn 기본 공정 유닛을 격자 자리에 만든다.
    // 스테이션 · 유닛 · 장치 · 시퀀스 생성은 편집 이력 "새 유닛 추가" 한 건이다. 만드는 중 실패하면 그 한 건을 실행 취소해 기존 유닛 · 장치를 건드리지 않은 상태로 돌린다.
    private void AddQuickProcessUnit()
    {
        if (IsEditLockedByRun)
        {
            StatusMessage = OpenVisionLanguageService.T("Equipment.QuickUnitRunning", "실행 중에는 유닛을 추가할 수 없습니다.", "Units cannot be added while running.");
            return;
        }

        if (!IsSceneEditable
            || (!Navigation.IsEquipmentWorkspace && !Navigation.IsSimulationWorkspace)
            || !TryResolvePendingPlacementDraft())
        {
            return;
        }

        var existingUnits = CurrentProject.Stations.SelectMany(station => station.Units).ToList();
        var origin = QuickAddProcessUnit.GridOrigin(existingUnits.Count);
        var unitName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.QuickUnitName", "유닛 {0}", "Unit {0}"), existingUnits.Count + 1);
        var unit = new MachineUnitDefinition
        {
            Id = QuickAddProcessUnit.NextUnitId(existingUnits.Select(item => item.Id)),
            Name = unitName,
            SlotName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), unitName),
            BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(existingUnits.Count),
            Goal = new UnitProcessGoalDefinition { Kind = "common" }
        };

        string? error = null;
        bool applied;
        using (Layout.EditHistory.BeginEdit(OpenVisionLanguageService.T("Layout.EditName.QuickUnit", "새 유닛 추가", "Add unit")))
        {
            applied = _layoutAuthoring.TryApplyDefinitionChange(() =>
            {
                var station = CurrentProject.Stations.FirstOrDefault();
                if (station is null)
                {
                    station = new MachineStationDefinition { Id = QuickAddProcessUnit.DefaultStationId, Name = OpenVisionLanguageService.T("RecipeStart.BasicUnit.GroupName") };
                    CurrentProject.Stations.Add(station);
                }

                station.Units.Add(unit);
                error = TryBuildBasicUnit(CurrentProject, unit, origin.X, origin.Y);
            }, includeStations: true);
        }

        if (!applied) return; // 변경이 허용되지 않아 모델은 그대로다.
        if (error is null && !CurrentProject.Sequences.Any(sequence => sequence.UnitId == unit.Id && sequence.Steps.Count > 0)) error = "Sequence generation produced no sequence.";
        if (error is not null)
        {
            if (UndoLayoutEditCommand.CanExecute(null)) UndoLayoutEditCommand.Execute(null);
            StatusMessage = OpenVisionLanguageService.T("Layout.Add.InvalidDefinition");
            _runtimeObservabilityJournal.Log("Project", $"Quick unit rejected · {error}");
            return;
        }

        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        OnPropertyChanged(nameof(ProjectStations));
        OnPropertyChanged(nameof(ProjectUnits));
        OnPropertyChanged(nameof(StationUnitStationChoices));
        Layout.ShowUnit(unit.Id);
        InvalidateCommands();
        ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.QuickUnitAdded", "{0} 유닛이 추가되고 3D 뷰가 이동했습니다.", "Unit {0} was added and the 3D view moved."), unit.Id));
    }

    // 장치는 기존 추가 서비스(LayoutAuthoringMutationWorkflow.TryAdd가 부르는 것)로 만들고, 시안 자리 · 값만 모델에 쓴다. 성공하면 null.
    // originX/originY: 새 유닛의 격자 자리(QuickAddProcessUnit.GridOrigin). 모든 월드 좌표에 더하고, 카메라가 보는 점(Geometry.CenterY)은 컨베이어 Y(= originY)로 둔다.
    internal static string? TryBuildBasicUnit(MachineProjectDocument project, MachineUnitDefinition unit, double originX = 0, double originY = 0)
    {
        var service = new LayoutComponentAuthoringService();
        string? failure = null;

        LayoutComponentDefinition? Add(LayoutComponentKind kind, string presetId, string suffixKey, double x, double y)
        {
            x += originX;
            y += originY;
            var added = service.TryAdd(project, kind, null, x, y, unit.Id, presetId == "camera2d" ? NumericalCameraInputKind.Image2D : null, presetId);
            if (!added.IsSuccess)
            {
                failure ??= added.Failure?.ValidationError?.Message ?? added.Failure?.Kind.ToString();
                return null;
            }

            var component = added.Component!;
            new LayoutComponentPlacementService().Place(project, added.Layout!, component, x, y, snapToGrid: false);
            component.Name = unit.Name + " " + OpenVisionLanguageService.T(suffixKey);
            if (project.Devices.FirstOrDefault(device => device.Id == component.BehaviorBindingId) is { } device) device.Name = component.Name;
            return component;
        }

        // 컨베이어 x는 중심 좌표: 시안 시작점 0 + 길이 900 / 2.
        var conveyor = Add(LayoutComponentKind.Conveyor, "conveyor", "RecipeStart.BasicUnit.Conveyor", 450, 0);
        var feed = Add(LayoutComponentKind.FeedPosition, "feeder", "RecipeStart.BasicUnit.Feed", 50, 0);
        var sensor = Add(LayoutComponentKind.DigitalSensor, "sensor", "RecipeStart.BasicUnit.StopSensor", 420, 72);
        var pusher = Add(LayoutComponentKind.PneumaticCylinder, "pusher", "RecipeStart.BasicUnit.RejectPusher", 680, -110);
        var camera = Add(LayoutComponentKind.Camera, "camera2d", "RecipeStart.BasicUnit.Camera", 383, 0);
        var exit = Add(LayoutComponentKind.ExitPosition, "exit", "RecipeStart.BasicUnit.Exit", 850, 0);
        if (failure is not null) return failure;

        DeviceDefinition DeviceOf(LayoutComponentDefinition component) => project.Devices.First(device => device.Id == component.BehaviorBindingId);
        conveyor!.Size = new Size2D { Width = 900, Height = 120 };
        DeviceOf(conveyor).Conveyor!.SpeedUnitsPerSecond = 200;
        feed!.Size.Width = 80;
        feed.MaterialConveyorId = conveyor.Id;
        sensor!.Size = new Size2D { Width = 20, Height = 120 };
        var sensorDefinition = DeviceOf(sensor).Sensor!;
        (sensorDefinition.DetectionCenterY, sensorDefinition.OnDelayMilliseconds, sensorDefinition.OffDelayMilliseconds, sensorDefinition.UseMillisecondDelays) = (originY, 10, 10, true); // 감지 중심 Y도 월드 좌표(컨베이어 Y)
        var cylinder = DeviceOf(pusher!).Cylinder!;
        var step = Math.Max(1, project.Simulation.FixedStepMilliseconds);
        cylinder.Stroke = 70;
        cylinder.ExtendDurationMilliseconds = cylinder.RetractDurationMilliseconds = Math.Max(1, (int)Math.Round(250d / step)) * step;
        DeviceOf(camera!).Camera!.Geometry = new CameraGeometryDefinition(120, 90, 160, 120, null, 0, originY);
        camera!.VerticalEnvelope!.BaseElevation = 380 - camera.VerticalEnvelope.Height;
        exit!.Size.Width = 100;
        (exit.MaterialRoute, exit.MaterialConveyorId) = ("OK", conveyor.Id);

        unit.SequenceGeneration = new UnitSequenceGenerationDefinition();
        var validation = new MachineProjectLayoutValidator().Validate(project);
        return validation.IsValid ? null : validation.Errors[0].Message;
    }

    #endregion

    #region Layout Authoring And Scene Interaction

    private void OpenStationUnitEditor()
    {
        if (!IsSceneEditable
            || (!Navigation.IsEquipmentWorkspace && !Navigation.IsSimulationWorkspace)
            || !TryResolvePendingPlacementDraft())
        {
            return;
        }

        IsEquipmentSinglePartCheckOpen = false;
        var firstStation = CurrentProject.Stations.FirstOrDefault();
        IsCreatingNewStation = firstStation is null;
        SelectedStationId = firstStation?.Id;
        StationNameDraft = OpenVisionLanguageService.T(
            "Equipment.StationUnitDefaultStation",
            "새 스테이션",
            "New station");
        UnitNameDraft = OpenVisionLanguageService.T(
            "Equipment.StationUnitDefaultUnit",
            "새 유닛",
            "New unit");
        OnPropertyChanged(nameof(ProjectStations));
        OnPropertyChanged(nameof(ProjectUnits));
        OnPropertyChanged(nameof(StationUnitStationChoices));
        OnPropertyChanged(nameof(SelectedStationChoiceId));
        IsStationUnitEditorOpen = true;
    }

    private void OpenEquipmentComponentLibraryDialog()
    {
        if (!IsSceneEditable || !Navigation.IsEquipmentWorkspace || IsEquipmentComponentLibraryDialogOpen
            || IsStationUnitEditorOpen || IsBulkMoveEditorOpen)
        {
            return;
        }

        if (EquipmentComponentLibraryUnits.Count == 0)
        {
            OpenStationUnitEditor();
            return;
        }

        if (!TryResolvePendingPlacementDraft()) return;
        Layout.LibrarySearchText = string.Empty;
        EquipmentComponentLibraryDialogStatusText = string.Empty;
        OnPropertyChanged(nameof(EquipmentComponentLibraryUnits));
        // 시안 ⑤-6: 대상 유닛 = 왼쪽 유닛 선택. "전체"면 현재(선택 장치의) 유닛, 없으면 첫 유닛.
        var filterUnitId = Layout.EquipmentOutlineUnitFilterId;
        EquipmentComponentLibraryUnitId = EquipmentComponentLibraryUnits.Any(unit => unit.Key == filterUnitId) ? filterUnitId : ResolveActiveEquipmentUnitId() ?? EquipmentComponentLibraryUnits[0].Key;
        RebuildEquipmentComponentLibraryCards();
        IsEquipmentComponentLibraryDialogOpen = true;
    }

    // 시안 카드 목록을 앱 라이브러리와 맞춘다. 같은 Kind · PresetId가 없는 카드는 IsAvailable=false(꺼 둠). 시안 상태 68처럼 광전 센서를 미리 선택한다.
    private void RebuildEquipmentComponentLibraryCards(string? preferredTypeId = null)
    {
        var cards = BuildDeviceCards();
        _equipmentComponentLibraryCardGroups = BuildDeviceCardGroups(cards);
        OnPropertyChanged(nameof(EquipmentComponentLibraryCardGroups));
        _selectedEquipmentComponentLibraryCard = null;
        SelectEquipmentComponentLibraryCard(cards.FirstOrDefault(card => preferredTypeId is not null && card.Item?.PresetId == preferredTypeId)
            ?? cards.FirstOrDefault(card => card.IsAvailable
            && card.Spec.Kind == LayoutComponentKind.DigitalSensor && card.Spec.PresetId is null));
    }

    private DeviceCardItem[] BuildDeviceCards()
    {
        var items = EquipmentComponentLibraryItems;
        var builtIns = MachineLayoutViewModel.DeviceCardCatalog.Where(spec => RobotPickPlaceCard.IsAvailable || spec.Kind is not (LayoutComponentKind.Robot or LayoutComponentKind.RotaryStage)).Select(spec => new DeviceCardItem(spec, spec.Kind is { } kind
            ? items.FirstOrDefault(item => item.Kind == kind && item.PresetId == spec.PresetId
                && (spec.PresetId is not null || item.CameraInputKind == spec.CameraInputKind))
            : null));
        var custom = EquipmentCustomTypes.Where(type => RobotPickPlaceCard.IsAvailable || type.Kind is not (LayoutComponentKind.Robot or LayoutComponentKind.RotaryStage)).Select(type =>
        {
            var baseIcon = MachineLayoutViewModel.DeviceCardCatalog.FirstOrDefault(spec => spec.Kind == type.Kind)?.Icon ?? "studio.table";
            var description = string.IsNullOrWhiteSpace(type.Description)
                ? CustomEquipmentTypeEditorViewModel.ActionName(type.Action) : type.Description;
            var spec = new DeviceCardSpec(CustomEquipmentTypeEditorViewModel.CategoryName(type.Category),
                type.Name, description, baseIcon, type.Kind, type.Id, type.CameraInputKind) { IsUserDefined = true };
            return new DeviceCardItem(spec, items.FirstOrDefault(item => item.PresetId == type.Id));
        });
        return builtIns.Concat(custom).ToArray();
    }

    private static DeviceCardGroup[] BuildDeviceCardGroups(DeviceCardItem[] cards) => cards.GroupBy(card => card.Spec.Category)
        .Select(group => new DeviceCardGroup(OpenVisionLanguageService.Tr(group.Key), group.ToArray())).ToArray();

    private bool CanAddEquipmentPaletteCard(DeviceCardItem? card) =>
        card is { IsAvailable: true, Item: { } item } && IsSceneEditable && Navigation.IsEquipmentWorkspace && !IsEquipmentComponentLibraryDialogOpen
        && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen && AddEquipmentLayoutComponentCommand.CanExecute(item.Kind);

    private string PaletteUnitId(IReadOnlyList<KeyValuePair<string, string>> units)
    {
        var filter = Layout.EquipmentOutlineUnitFilterId;
        return units.Any(unit => unit.Key == filter) ? filter : ResolveActiveEquipmentUnitId() ?? units[0].Key;
    }

    internal Func<BeltPlacementViewModel, bool>? ReviewBeltPlacement { get; set; }

    internal string PalettePlacementText(DeviceCardItem card)
    {
        if (card.Item is not { Kind: LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor } item ||
            Layout.Definition is not { } layout || EquipmentComponentLibraryUnits is not { Count: > 0 } units)
            return card.PreviewPressLine;
        var unit = PaletteUnitId(units);
        if (LibraryAutoPlacement.InspectionSpot(CurrentProject, layout, unit, item.Kind) is not { } spot)
            return layout.Components.Count(part => part.UnitId == unit && part.Kind == LayoutComponentKind.Conveyor) > 1
                ? OpenVisionLanguageService.T("Layout.Card.ChooseBelt") : card.PreviewPressLine;
        var belt = Layout.Items.FirstOrDefault(candidate => candidate.Id == spot.Belt.Id);
        return belt is null ? card.PreviewPressLine : string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Layout.Card.SuggestedSpot"), Layout.PartLabel(belt), Layout.SceneChannelCodeResolver(belt),
            spot.X, spot.Y);
    }

    // worldX/worldY가 null이면 카드 기본 위치(클릭), 값이 있으면 그 위치(장면에 끌어 놓기).
    private void AddEquipmentPaletteCard(DeviceCardItem? card, double? worldX = null, double? worldY = null, bool reviewBelts = false)
    {
        if (!CanAddEquipmentPaletteCard(card) || !TryResolvePendingPlacementDraft()) return;
        var units = EquipmentComponentLibraryUnits;
        if (units.Count == 0)
        {
            // spec5:712 유닛이 없으면 "그룹 1" · "유닛 1"을 만들고 이어서 추가한다. 실행 취소 1회에 유닛 생성 + 장치 추가가 함께 돌아간다.
            _layoutAuthoring.TryRunAsOneEdit(() => { if (CreateFirstEquipmentUnit()) AddEquipmentPaletteCard(card, worldX, worldY); });
            return;
        }

        var unitId = PaletteUnitId(units);
        LayoutComponentDefinition? belt = null;
        if (reviewBelts && card?.Item?.Kind is LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor &&
            Layout.Definition is { } layout && layout.Components.Count(c => c.UnitId == unitId && c.Kind == LayoutComponentKind.Conveyor) > 1)
        {
            var review = new BeltPlacementViewModel(CurrentProject, layout, unitId, card);
            void UpdateOutline(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(review.PreviewOutline)) Layout.BeltPreview = review.PreviewOutline;
            }
            review.PropertyChanged += UpdateOutline;
            try
            {
                if (ReviewBeltPlacement?.Invoke(review) != true || !review.CanApply) return;
            }
            finally
            {
                review.PropertyChanged -= UpdateOutline;
                Layout.BeltPreview = null;
            }
            if (!review.IsCurrent(CurrentProject) || unitId != PaletteUnitId(EquipmentComponentLibraryUnits) ||
                !ReferenceEquals(layout, Layout.Definition) || !CanAddEquipmentPaletteCard(card))
            {
                ShowToast(OpenVisionLanguageService.T("Layout.Belt.Stale"));
                return;
            }
            belt = review.Selected!.Belt;
            (worldX, worldY) = (belt.Transform.X, belt.Transform.Y);
        }
        // 추가 대상 유닛은 활성 유닛이므로 먼저 그 유닛을 보인다(대화상자 추가도 추가 뒤 같은 유닛을 보인다).
        Layout.ShowUnit(unitId);
        _layoutAuthoring.TryAddEquipmentPaletteComponent(card!.Item!.Kind, worldX, worldY, card.Item.CameraInputKind, card.Item.PresetId, card.Item.Kind == LayoutComponentKind.ExitPosition ? null : card.Spec.NewNameFor(Layout.Definition, unitId), componentId =>
        {
            Lessons?.DeviceAdded(componentId);
            // 시안 v24(V1): 넣은 장치가 선택되고 같은 열이 그 장치의 [속성]으로 바뀐다. 셸이 탭을 바꾼다.
            EquipmentDeviceAdded?.Invoke(this, componentId);
        }, belt); // spec5:716 · 763 배출구 이름은 추가 규칙이 정하고, 드롭도 클릭 추가와 같은 경로(위치만 놓은 자리)
    }

    /// <summary>장치 라이브러리(팔레트)에서 장치를 넣었다(인자: 부품 ID). 시안 v24 E04: 셸이 같은 열의 [속성] 탭을 연다.</summary>
    public event EventHandler<string>? EquipmentDeviceAdded;

    // 빈 유닛 하나(AddQuickProcessUnit과 같은 ID · 이름 · 자리 규칙, 장치 · 스텝 없음). 그룹이 없으면 ST-01 "그룹 1"을 만든다.
    private bool CreateFirstEquipmentUnit()
    {
        var unitName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.QuickUnitName", "유닛 {0}", "Unit {0}"), 1);
        var unit = new MachineUnitDefinition
        {
            Id = QuickAddProcessUnit.NextUnitId(Array.Empty<string>()),
            Name = unitName,
            SlotName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), unitName),
            BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(0),
            Goal = new UnitProcessGoalDefinition { Kind = "common" }
        };
        if (!_layoutAuthoring.TryApplyDefinitionChange(() =>
            {
                var station = CurrentProject.Stations.FirstOrDefault();
                if (station is null)
                {
                    station = new MachineStationDefinition { Id = QuickAddProcessUnit.DefaultStationId, Name = OpenVisionLanguageService.T("RecipeStart.BasicUnit.GroupName") };
                    CurrentProject.Stations.Add(station);
                }

                station.Units.Add(unit);
            }, includeStations: true))
        {
            return false;
        }

        MarkProjectChanged();
        RefreshDefinitionPresentation(null);
        OnPropertyChanged(nameof(ProjectStations));
        OnPropertyChanged(nameof(ProjectUnits));
        OnPropertyChanged(nameof(StationUnitStationChoices));
        OnPropertyChanged(nameof(EquipmentComponentLibraryUnits));
        return true;
    }

    private void SelectEquipmentComponentLibraryCard(DeviceCardItem? card)
    {
        if (card is { IsAvailable: false }) return;
        if (_selectedEquipmentComponentLibraryCard is not null) _selectedEquipmentComponentLibraryCard.IsSelected = false;
        _selectedEquipmentComponentLibraryCard = card;
        if (card is not null) card.IsSelected = true;
        ApplyEquipmentComponentLibraryCardDefaults();
        EquipmentComponentLibraryDialogStatusText = string.Empty;
        OnPropertyChanged(nameof(SelectedEquipmentComponentLibraryCard));
        RaiseAddEquipmentComponentFromLibraryCanExecute();
    }

    // 시안은 카드를 고를 때 이름 · X · Y를 그 종류의 기본값으로 되돌린다.
    private void ApplyEquipmentComponentLibraryCardDefaults()
    {
        var spec = _selectedEquipmentComponentLibraryCard?.Spec;
        EquipmentComponentLibraryName = spec?.NewNameFor(Layout.Definition, EquipmentComponentLibraryUnitId) ?? string.Empty;
        EquipmentComponentLibraryX = spec is null ? string.Empty : DeviceCardSpec.DefaultX.ToString(CultureInfo.CurrentCulture);
        EquipmentComponentLibraryY = spec is null ? string.Empty : spec.DefaultY.ToString(CultureInfo.CurrentCulture);
        RebuildEquipmentComponentLibraryPositions();
    }

    private void SetEquipmentComponentLibraryInput(ref string field, string? value, string propertyName)
    {
        if (!SetProperty(ref field, value ?? string.Empty, propertyName)) return;
        EquipmentComponentLibraryDialogStatusText = string.Empty;
        RaiseAddEquipmentComponentFromLibraryCanExecute();
    }

    private void RaiseAddEquipmentComponentFromLibraryCanExecute()
    {
        RaiseCanExecuteChanged(_addEquipmentComponentFromLibraryCommand);
        RaiseCanExecuteChanged(_addEquipmentComponentFromLibraryAndContinueCommand);
    }

    private bool UsesEquipmentComponentLibraryInputs(ComponentLibraryItem? item) =>
        item is not null && item.Equals(_selectedEquipmentComponentLibraryCard?.Item);

    // X · Y가 모두 비어 있으면 좌표 없이(기존 자동 배치), 둘 다 유한한 수이면 그 좌표로, 그 외에는 추가를 막는다.
    private bool TryReadEquipmentComponentLibraryPlacement(out double? x, out double? y)
    {
        x = y = null;
        var xText = EquipmentComponentLibraryX.Trim();
        var yText = EquipmentComponentLibraryY.Trim();
        if (xText.Length == 0 && yText.Length == 0) return true;
        if (!double.TryParse(xText, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsedX) || !double.IsFinite(parsedX)
            || !double.TryParse(yText, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsedY) || !double.IsFinite(parsedY))
        {
            return false;
        }

        x = parsedX;
        y = parsedY;
        return true;
    }

    private bool CanAddEquipmentComponentFromLibrary(object? parameter, out ComponentLibraryItem? item)
    {
        item = parameter as ComponentLibraryItem ?? (parameter is LayoutComponentKind kind
            ? EquipmentComponentLibraryItems.FirstOrDefault(candidate => candidate.Kind == kind)
            : parameter is null ? _selectedEquipmentComponentLibraryCard?.Item : null);
        return IsEquipmentComponentLibraryDialogOpen && IsSceneEditable && Navigation.IsEquipmentWorkspace
            && (!UsesEquipmentComponentLibraryInputs(item) || TryReadEquipmentComponentLibraryPlacement(out _, out _))
            && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen && item is not null
            && EquipmentComponentLibraryUnits.Any(unit => unit.Key == EquipmentComponentLibraryUnitId)
            && EquipmentComponentLibraryItems.Contains(item) && AddEquipmentLayoutComponentCommand.CanExecute(item.Kind);
    }

    private void OnEquipmentLibraryLayoutPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MachineLayoutViewModel.AutoConnectDefaultSteps)) RaiseCanExecuteChanged(_pickLineFormCommand);
        if (args.PropertyName == nameof(MachineLayoutViewModel.UnitOverviewItems))
        {
            OnPropertyChanged(nameof(SequenceNavigationItems)); OnPropertyChanged(nameof(SequencePipelineBadgeText)); RaiseSequenceCardsChanged();
            OnPropertyChanged(nameof(SelectedSequenceNavigationKey));
        }
        if (args.PropertyName is nameof(MachineLayoutViewModel.UnitOverviewItems) or nameof(MachineLayoutViewModel.SceneTitleText))
        {
            OnPropertyChanged(nameof(SimulationTrailUnitText));
            OnPropertyChanged(nameof(SimulationProgressTitleText));
        }
        if (args.PropertyName == nameof(MachineLayoutViewModel.ActiveUnitId)) { OnPropertyChanged(nameof(SelectedSequenceNavigationKey)); RaiseSimulationBandChanged(); OnPropertyChanged(nameof(UnitSettingsButtonText)); }
        if (args.PropertyName != nameof(MachineLayoutViewModel.FilteredLibraryItems)) return;
        OnPropertyChanged(nameof(EquipmentComponentLibraryItems));
        OnPropertyChanged(nameof(EquipmentComponentLibraryHasNoMatches));
        RaiseAddEquipmentComponentFromLibraryCanExecute();
    }

    private void AddEquipmentComponentFromLibrary(object? parameter, bool closeDialog)
    {
        if (!CanAddEquipmentComponentFromLibrary(parameter, out var item)) return;
        // 이름 · X · Y는 선택한 카드의 종류에만 쓴다. 다른 종류를 매개변수로 직접 추가하면 기존처럼 자동 이름 · 자동 배치다.
        var useInputs = UsesEquipmentComponentLibraryInputs(item);
        double? worldX = null, worldY = null;
        if (useInputs && !TryReadEquipmentComponentLibraryPlacement(out worldX, out worldY)) return;

        var unitId = EquipmentComponentLibraryUnitId!;
        string? addedId = null;
        if (_layoutAuthoring.TryAddComponent(item!.Kind, worldX, worldY, item.CameraInputKind, item.PresetId, useInputs ? EquipmentComponentLibraryName : null, stepPosition: useInputs ? SelectedEquipmentComponentLibraryPosition : null, onAdded: id => addedId = id))
        {
            Layout.ShowUnit(unitId);
            if (!closeDialog)
            {
                ApplyEquipmentComponentLibraryCardDefaults();
                EquipmentComponentLibraryDialogStatusText = StatusMessage;
                if (addedId is not null) Lessons?.DeviceAdded(addedId);
                return;
            }

            IsEquipmentComponentLibraryDialogOpen = false;
            OpenEquipmentPropertiesCommand.Execute(null);
            if (item.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition)
                MaterialFlowSettings.OpenCommand.Execute(null);
            if (addedId is not null) Lessons?.DeviceAdded(addedId);
        }
        else
        {
            EquipmentComponentLibraryDialogStatusText = StatusMessage;
        }
    }

    private void AddEquipmentLayoutComponent(object? parameter, bool resolveSingleUnitFromOverview)
    {
        var unitId = ResolveActiveEquipmentUnitId();
        if (resolveSingleUnitFromOverview && unitId is null
            && CurrentProject.Stations.SelectMany(station => station.Units).Take(2).ToArray() is [var unit])
            unitId = unit.Id;

        string? feedConveyorId = null;
        if (resolveSingleUnitFromOverview && parameter is LayoutComponentKind.FeedPosition
            && CurrentProject.MaterialFlow.Enabled && unitId is not null)
        {
            var parts = Layout.Definition?.Components.Where(part => part.UnitId == unitId).ToArray() ?? [];
            if (parts.Where(part => part.Kind == LayoutComponentKind.Conveyor).Take(2).ToArray() is not [var conveyor])
            {
                ShowToast(OpenVisionLanguageService.T("R24.ConveyorRequired"));
                return;
            }

            feedConveyorId = conveyor.Id;
        }

        if (!TryResolvePendingPlacementDraft()) return;
        if (!resolveSingleUnitFromOverview) unitId = ResolveActiveEquipmentUnitId();
        if (unitId is null)
        {
            StatusMessage = OpenVisionLanguageService.T("Equipment.LibraryUnitRequired");
            OpenStationUnitEditor();
            return;
        }

        if (resolveSingleUnitFromOverview)
        {
            if (Layout.ActiveUnitId != unitId) Layout.ShowUnit(unitId);
            _layoutAuthoring.AddComponentFromEquipmentMenu(parameter, feedConveyorId);
        }
        else if (AddLayoutComponentCommand.CanExecute(parameter))
        {
            AddLayoutComponentCommand.Execute(parameter);
        }
    }

    private void AddStationUnit()
    {
        if (!CanAddStationUnit)
        {
            return;
        }

        MachineStationDefinition station;
        if (IsCreatingNewStation)
        {
            station = new MachineStationDefinition
            {
                Id = Guid.NewGuid().ToString("n"),
                Name = StationNameDraft.Trim()
            };
            CurrentProject.Stations.Add(station);
        }
        else
        {
            var existingStation = CurrentProject.Stations.FirstOrDefault(item =>
                string.Equals(item.Id, SelectedStationId, StringComparison.Ordinal));
            if (existingStation is null)
            {
                OnPropertyChanged(nameof(StationUnitValidationText));
                RaiseCanExecuteChanged(_addStationUnitCommand);
                return;
            }

            station = existingStation;
        }

        var unit = new MachineUnitDefinition
        {
            Id = Guid.NewGuid().ToString("n"),
            Name = UnitNameDraft.Trim(),
            SlotName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat"), UnitNameDraft.Trim()),
            BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(CurrentProject.Stations.Sum(item => item.Units.Count))
        };
        station.Units.Add(unit);

        MarkProjectChanged(requiresRuntimeRebuild: false);
        RefreshDefinitionPresentation(null);
        OnPropertyChanged(nameof(ProjectStations));
        OnPropertyChanged(nameof(ProjectUnits));
        OnPropertyChanged(nameof(StationUnitStationChoices));
        OnPropertyChanged(nameof(SelectedStationChoiceId));
        ProjectTree.SelectedNode = ProjectTree.Roots
            .SelectMany(root => root.Children)
            .Where(group => group.Kind == TreeNodeKind.Stations)
            .SelectMany(group => group.Children)
            .SelectMany(stationNode => stationNode.Children)
            .FirstOrDefault(unitNode => string.Equals(unitNode.Id, unit.Id, StringComparison.Ordinal));
        IsStationUnitEditorOpen = false;
        if (Navigation.IsEquipmentWorkspace)
        {
            Properties.Show(unit);
            Navigation.IsInspectorOpen = true;
        }
        StatusMessage = OpenVisionLanguageService.T("Equipment.StationUnitAddedStatus");
        InvalidateCommands();
    }

    private void CancelStationUnitEditor() => IsStationUnitEditorOpen = false;

    private bool CanRemoveEquipmentUnit(object? parameter) => IsSceneEditable
        && (Navigation.IsEquipmentWorkspace || Navigation.IsSimulationWorkspace)
        && !IsStationUnitEditorOpen
        && !IsEquipmentComponentLibraryDialogOpen
        && !IsBulkMoveEditorOpen
        && !_isApplyingProject
        && !_sessionCloseRequested
        && !_disposed
        && parameter is string unitId
        && !string.IsNullOrWhiteSpace(unitId)
        && FindStationAndUnit(unitId) is not null;

    private void RemoveEquipmentUnit(object? parameter)
    {
        if (parameter is not string unitId || !CanRemoveEquipmentUnit(unitId)
            || FindStationAndUnit(unitId) is not { } target)
        {
            return;
        }

        if (!TryResolvePendingPlacementDraft())
        {
            return;
        }

        var assignedComponentCount = CurrentProject.Layouts
            .SelectMany(layout => layout.Components)
            .Count(component => string.Equals(component.UnitId, target.Unit.Id, StringComparison.Ordinal));
        if (assignedComponentCount > 0)
        {
            StatusMessage = string.Format(CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Equipment.UnitRemovalBlocked"), target.Unit.Name, assignedComponentCount);
            EquipmentUnitRemovalBlockedPresenter(StatusMessage);
            return;
        }

        var ownedSequenceIds = CurrentProject.Sequences.Where(sequence => sequence.UnitId == unitId).Select(sequence => sequence.Id).ToHashSet(StringComparer.Ordinal);
        var dependentSequence = CurrentProject.Sequences.FirstOrDefault(sequence => !ownedSequenceIds.Contains(sequence.Id)
            && sequence.Steps.Any(step => step.Action == SequenceStepAction.CallSubsequence && ownedSequenceIds.Contains(step.TargetId)
                || step.Action == SequenceStepAction.TransferUnitWorkpiece && step.DestinationUnitId == unitId));
        var dependentUnit = CurrentProject.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id != unitId && unit.ReceiveFromUnitId == unitId);
        bool automaticRunReference = CurrentProject.Simulation.AutomaticRun is { } automaticRun && ownedSequenceIds.Contains(automaticRun.SequenceId);
        if (automaticRunReference || dependentSequence is not null || dependentUnit is not null)
        {
            StatusMessage = automaticRunReference
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.UnitRemovalRunBlocked"), target.Unit.Name)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.UnitRemovalReferenceBlocked"), target.Unit.Name, dependentSequence?.Name ?? dependentUnit!.Name);
            EquipmentUnitRemovalBlockedPresenter(StatusMessage);
            return;
        }

        if (!EquipmentUnitRemovalPrompt(target.Station, target.Unit))
        {
            return;
        }

        target.Station.Units.Remove(target.Unit);
        CurrentProject.Sequences.RemoveAll(sequence => ownedSequenceIds.Contains(sequence.Id));
        OnPropertyChanged(nameof(StationUnitRemovalHintText));
        OnPropertyChanged(nameof(HasSelectedStationChildren));
        RaiseCanExecuteChanged(_removeSelectedStationCommand);
        MarkProjectChanged(requiresRuntimeRebuild: ownedSequenceIds.Count > 0);
        RefreshDefinitionPresentation(null);
        StatusMessage = OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Equipment.UnitRemovedStatus"), target.Unit.Name));
    }

    // 유닛 소속 장치(작업물 제외)와 그 장치에 장착된 카메라를 선택한다. 장치가 없으면 선택을 바꾸지 않고 안내만 남긴다.
    private bool SelectWholeUnit(string? unitId)
    {
        if (unitId is null || !TryResolvePendingPlacementDraft()) return false;
        var components = CurrentProject.Layouts.SelectMany(layout => layout.Components).ToArray();
        var ids = components.Where(c => c.Kind != LayoutComponentKind.Workpiece && string.Equals(c.UnitId, unitId, StringComparison.Ordinal)).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0)
        {
            StatusMessage = OpenVisionLanguageService.T("R5E7.UnitHasNoDevices");
            return false;
        }

        ids.UnionWith(components.Where(c => c.Kind == LayoutComponentKind.Camera && c.MountedOnComponentId is { } host && ids.Contains(host)).Select(c => c.Id).ToArray());
        Layout.SelectMany(ids);
        return true;
    }

    private void RemoveSelectedStation()
    {
        var station = SelectedExistingStation;
        if (!CanRemoveSelectedStation || station is null)
        {
            return;
        }

        if (!TryResolvePendingPlacementDraft())
        {
            return;
        }

        if (station.Units.Count > 0)
        {
            OnPropertyChanged(nameof(StationUnitRemovalHintText));
            return;
        }

        if (!EquipmentStationRemovalPrompt(station))
        {
            return;
        }

        CurrentProject.Stations.Remove(station);
        OnPropertyChanged(nameof(ProjectStations));
        OnPropertyChanged(nameof(ProjectUnits));
        OnPropertyChanged(nameof(StationUnitStationChoices));
        OnPropertyChanged(nameof(SelectedStationChoiceId));
        SelectedStationId = null;
        IsCreatingNewStation = true;
        StationNameDraft = OpenVisionLanguageService.T("Equipment.StationUnitDefaultStation");
        MarkProjectChanged(requiresRuntimeRebuild: false);
        RefreshDefinitionPresentation(null);
        StatusMessage = OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Equipment.StationRemovedStatus"), station.Name));
    }

    private (MachineStationDefinition Station, MachineUnitDefinition Unit)? FindStationAndUnit(string unitId)
    {
        foreach (var station in CurrentProject.Stations)
        {
            var unit = station.Units.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, unitId, StringComparison.Ordinal));
            if (unit is not null)
            {
                return (station, unit);
            }
        }

        return null;
    }

    private void OpenBulkMoveEditor(bool wholeUnit = false)
    {
        if (Layout.HasLockedSelection)
        {
            ShowToast(OpenVisionLanguageService.T("Layout.Lock.Hint"));
            return;
        }
        if (!TryResolvePendingPlacementDraft()) return;
        IsEquipmentSinglePartCheckOpen = false;
        _bulkMoveItems = wholeUnit ? [] : Layout.SelectedItems.ToArray();
        BulkMoveModeIndex = 0;
        BulkMoveAnchorNames = _bulkMoveItems.Select(item =>
        {
            var tag = Layout.SceneChannelCodeResolver(item);
            return string.IsNullOrEmpty(tag) ? item.Name : $"{item.Name} · {tag}";
        }).ToArray();
        _bulkMoveAnchorIndex = Math.Max(0, Array.FindIndex(_bulkMoveItems, item => item == Layout.SelectedItem));
        OnPropertyChanged(nameof(CanChooseBulkMoveMode));
        OnPropertyChanged(nameof(BulkMoveAnchorNames));
        OnPropertyChanged(nameof(BulkMoveAnchorIndex));
        BulkMoveXText = "0";
        BulkMoveZText = "0";
        IsBulkMoveEditorOpen = true;
    }

    private LayoutSelectionAlignment BulkAlignment => BulkMoveModeIndex switch
    {
        2 => LayoutSelectionAlignment.HorizontalSpacing,
        3 => LayoutSelectionAlignment.VerticalSpacing,
        _ => LayoutSelectionAlignment.RelativePosition
    };

    private void RefreshBulkMovePreview()
    {
        _bulkMoveReview = null;
        _bulkMoveInput = null;
        double y = 0;
        if (UsesBulkMoveAnchor && BulkMoveAnchorIndex < _bulkMoveItems.Length &&
            NumericExpression.TryEvaluate(BulkMoveXText, out var x) &&
            (UsesBulkMoveGap ? x >= 0 : NumericExpression.TryEvaluate(BulkMoveZText, out y)))
        {
            _bulkMoveInput = new(_bulkMoveItems[BulkMoveAnchorIndex], x, y);
            _bulkMoveReview = Layout.PlanAlignment(BulkAlignment, _bulkMoveInput);
        }
        OnPropertyChanged(nameof(BulkMoveValidationText));
        OnPropertyChanged(nameof(BulkMovePreviewText));
        RaiseCanExecuteChanged(_applyBulkMoveCommand);
    }

    private void ApplyBulkMove()
    {
        if (UsesBulkMoveAnchor)
        {
            if (_bulkMoveReview is not { CanApply: true } preview || _bulkMoveInput is not { } input) return;
            if (_layoutAuthoring.ReviewAlignment(BulkAlignment,
                review => review.Message == preview.Message && review.Rows.SequenceEqual(preview.Rows),
                () => IsBulkMoveEditorOpen && IsSceneEditable && Layout.SelectedItems.SequenceEqual(_bulkMoveItems), input))
                IsBulkMoveEditorOpen = false;
            else
            {
                RefreshBulkMovePreview();
                ShowToast(OpenVisionLanguageService.T("Layout.Arrange.Stale"));
            }
            return;
        }
        if (TryGetBulkMoveOffsets(out var deltaX, out var deltaZ))
        {
            _layoutAuthoring.TryMoveSelectionBy(deltaX, deltaZ);
        }
        IsBulkMoveEditorOpen = false;
    }

    private bool TryGetBulkMoveOffsets(out double deltaX, out double deltaZ)
    {
        var hasX = double.TryParse(BulkMoveXText, NumberStyles.Float, CultureInfo.CurrentCulture, out deltaX);
        var hasZ = double.TryParse(BulkMoveZText, NumberStyles.Float, CultureInfo.CurrentCulture, out deltaZ);
        // 시안 moveDlg: 범위 -5000~5000mm.
        return hasX && hasZ && deltaX is >= -5000 and <= 5000 && deltaZ is >= -5000 and <= 5000;
    }

    private string? ResolveLayoutAuthoringUnitId() => Navigation.IsEquipmentWorkspace
        ? IsEquipmentComponentLibraryDialogOpen ? EquipmentComponentLibraryUnitId : ResolveActiveEquipmentUnitId()
        : ProjectTree.SelectedNode is { Kind: TreeNodeKind.Unit, Model: MachineUnitDefinition unit }
            ? unit.Id
            : null;

    private string? ResolveSequenceGenerationUnitId()
    {
        var unitId = Navigation.IsSequenceWorkspace
            ? SequenceEditor.SelectedSequence?.UnitId ?? Layout.ActiveUnitId
            : ResolveLayoutAuthoringUnitId() ?? Layout.ActiveUnitId ?? SequenceEditor.SelectedSequence?.UnitId;
        var units = CurrentProject.Stations.SelectMany(station => station.Units).ToList();
        if (unitId is null) return units.FirstOrDefault()?.Id;
        return units.Any(unit => string.Equals(unit.Id, unitId, StringComparison.Ordinal)) ? unitId : null;
    }

    private string? ResolveActiveEquipmentUnitId()
    {
        var activeUnitId = Layout.ActiveUnitId;
        return activeUnitId is not null && CurrentProject.Stations
            .SelectMany(station => station.Units)
            .Any(unit => string.Equals(unit.Id, activeUnitId, StringComparison.Ordinal))
                ? activeUnitId
                : null;
    }

    public bool TryAddLayoutComponent(
        LayoutComponentKind kind,
        double? worldX = null,
        double? worldY = null) =>
        _layoutAuthoring.TryAddComponent(kind, worldX, worldY);

    internal void RefreshDefinitionPresentation(string? selectedComponentId)
    {
        _selectionSynchronization.ClearAnalogEditor();
        ProjectTree.LoadProject(CurrentProject);
        Layout.Load(CurrentProject);
        EquipmentMaterialFlow.Update(CurrentProject, Layout.Items, PresentationSnapshot, SceneProductRunNumber);
        if (selectedComponentId is not null)
        {
            Layout.Select(selectedComponentId);
        }
        _recipeAuthoring?.Connections.Load(CurrentProject, Layout.SelectedItem?.Id);
        if (!SequenceEditor.ReloadSequencesIfReplaced())
            SequenceEditor.RefreshAuthoringTargets();
        Camera.CaptureEditor.RefreshAuthoringTargets();
        MaterialFlowSettings?.CaptureConditionEditor?.ReloadIfSourceChanged();
        SequenceEditor.ReloadUnitRepeatDraft();
        Properties.Show(Layout.SelectedItem?.Component);
        OnPropertyChanged(nameof(AxisCountText));
        OnPropertyChanged(nameof(LayoutComponentCountText));
        OnPropertyChanged(nameof(CameraCountText));
        OnPropertyChanged(nameof(HasAuthoredLayout));
        OnPropertyChanged(nameof(SelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionNameText));
        OnPropertyChanged(nameof(RunTargetText));
        OnPropertyChanged(nameof(RunTargetSummaryText));
        OnPropertyChanged(nameof(UnitSettingsButtonText));
        OnPropertyChanged(nameof(RunButtonText));
        // 생성 편집 · 실행 취소가 자동 실행 정의를 넣거나 뺄 수 있다(새 레시피의 첫 유닛 시퀀스, 실행 전 점검의 고칠 단추).
        OnPropertyChanged(nameof(HasAutomaticRun));
        OnPropertyChanged(nameof(ControlOwnerHelpText));
        NotifySelectedResponseLimit();
        // 실행 취소 · 다시 실행이 MaterialFlow.RunMode를 되돌렸을 수 있어 세션 값을 레시피에 맞춘다(저장 표시 없음).
        _runMode = ToRunExecutionMode(CurrentProject.MaterialFlow.RunMode);
        OnPropertyChanged(nameof(RunMode));
        RaiseRunModeChanged();
        InvalidateCommands();
    }

    #endregion

    #region Project Application And Runtime Definition

    private async Task<bool> ApplyProjectAsync(MachineProjectDocument project)
    {
        var differentProject = project.Id != CurrentProject.Id;
        var applied = await _projectRuntimeApplicationWorkflow.ApplyAsync(project);
        // 새 레시피(다른 프로젝트 Id)를 열면 보관된 강제 목록을 비운다(spec5 A절).
        if (applied && differentProject) DigitalIo.ClearSessionForces();
        return applied;
    }

    internal async Task<bool> ApplyHistoricalRecipeDraftAsync(MachineProjectDocument draft)
    {
        if (draft.Id != CurrentProject.Id || !TryResolvePendingPlacementDraft()
            || !await _projectLifecycle.TryResolveUnsavedChangesAsync()) return false;
        if (_disposed || _sessionCloseRequested || draft.Id != CurrentProject.Id) return false;
        _isApplyingHistoricalDraft = true;
        try
        {
            if (!await ApplyProjectAsync(draft)) return false;
            MarkProjectChanged(requiresRuntimeRebuild: false);
            StatusMessage = OpenVisionLanguageService.T("RunHistory.DraftApplied");
            return true;
        }
        finally { _isApplyingHistoricalDraft = false; }
    }

    // OpenVisionLanguageService.GetConfigDirectory는 private이라 같은 규칙을 StudioUiPreferenceStore.ConfigDirectory 한 곳에 둔다.
    private static string GetRecentRecipeListPath() => Path.Combine(StudioUiPreferenceStore.ConfigDirectory(), RecentRecipeListStore.FileName);

    private void RefreshRecentRecipes()
    {
        _recentRecipeStore ??= new RecentRecipeListStore(GetRecentRecipeListPath());
        FillRecentRecipes(_recentRecipeStore.Read().Items);
    }

    // 목록 갱신 실패는 레시피 열기·저장 결과에 영향을 주지 않고 Journal에만 남긴다.
    private void RecordRecentRecipe(string? path, string name)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        _recentRecipeStore ??= new RecentRecipeListStore(GetRecentRecipeListPath());
        var result = _recentRecipeStore.Add(path, name);
        if (result.Error is not null)
        {
            _runtimeObservabilityJournal.Log("RecentRecipes", string.Format(OpenVisionLanguageService.T("RecipeStart.RecentListSaveFailed"), result.Error));
        }

        FillRecentRecipes(result.Items);
    }

    private void FillRecentRecipes(IReadOnlyList<RecentRecipeEntry> items)
    {
        _recentRecipes.Clear();
        // 실행 기록 화면은 기록을 읽을 때 보관 수(RunHistoryKeep)를 넘는 옛 파일을 지우므로 같은 기준으로 센다.
        var runs = MachineModules.Current.Get<IRunRecordStoreFactory>()?.Open(GetRunHistoryDirectory());
        var keep = Settings.RunHistoryKeep;
        foreach (var item in items.Take(Settings.RecentRecipeCount))
        {
            var exists = ProjectDocumentFileStore.GetLastSavedTime(item.Path) is not null;
            var recipeId = exists ? ProjectDocumentFileStore.TryReadProjectId(item.Path) : null;
            int? runCount = recipeId is null ? null : runs?.CountRecords(recipeId) is int count ? (keep > 0 ? Math.Min(count, keep) : count) : null;
            _recentRecipes.Add(new RecentRecipeItemViewModel(item.Name, item.Path, exists, runCount,
                exists ? ProjectDocumentFileStore.TryReadCameraInspectionProviders(item.Path) : null));
        }
        OnPropertyChanged(nameof(RecentRecipeCount));
        OnPropertyChanged(nameof(RecentRecipeCountText));
        OnPropertyChanged(nameof(HasRecentRecipes));
    }

    internal static string GetRunHistoryDirectory()
    {
        var directory = Environment.GetEnvironmentVariable("OPENVISIONLAB_MACHINE_STUDIO_RUN_HISTORY_DIR");
        if (!string.IsNullOrWhiteSpace(directory)) return Path.GetFullPath(directory);
        var smokeDirectory = Environment.GetEnvironmentVariable("OPENVISIONLAB_MACHINE_STUDIO_SMOKE_CONFIG_DIR");
        return !string.IsNullOrWhiteSpace(smokeDirectory) ? Path.Combine(Path.GetFullPath(smokeDirectory), "RunHistory")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVisionLab", "MachineStudio", "RunHistory");
    }

    private void OnProjectRuntimeApplicationStateChanged(bool isApplying)
    {
        if (_disposed)
        {
            return;
        }

        if (isApplying)
        {
            _sessionParticipants.InvalidatePendingCommands();
            _runEvidence?.InvalidatePendingExecution();
            _simulationSession.RunControl.InvalidatePendingExecution();
            _camera.InvalidatePreparation();
            _captureGeneration?.Cancel();
            InspectionLink?.CancelAutomaticRequest();
        }

        if (isApplying) FaultManager?.VisionConditions?.SetRunInRecipe(false);
        _isApplyingProject = isApplying;
        OnPropertyChanged(nameof(CanNavigateSequenceUnits));
        RefreshManualEquipmentProjection();
        RefreshCameraCommissioningProjection();
        NotifyAxisCommissioningChanged(invalidateCommands: false);
        UpdateRunToolAvailability();
        InvalidateCommands();
    }

    private void OnProjectRuntimeApplicationRejected(RuntimeDefinitionApplicationResult result)
    {
        if (_disposed)
        {
            return;
        }

        if (result.Outcome == RuntimeDefinitionApplicationOutcome.CompilationRejected)
        {
            _runtimeObservabilityJournal.Log("Project", $"Project rejected · {result.CompilationDetail}");
        }
        else if (result.CommandResult is { } commandResult)
        {
            _runtimeObservabilityJournal.Log("Project", $"Project rejected · {commandResult.ErrorCode}: {commandResult.Detail}");
        }

        StatusMessage = OpenVisionLanguageService.T("Project.OpenFailedStatus");
        string detail = result.Outcome == RuntimeDefinitionApplicationOutcome.CompilationRejected
            ? result.CompilationDetail ?? string.Empty
            : $"{result.CommandResult?.ErrorCode}: {result.CommandResult?.Detail}";
        ProjectOpenFailurePresenter(detail);
    }

    private ICommand? _timingChartToastCommand;

    private bool IsCurrentTimingDocument(MachineProjectDocument document) =>
        !_disposed && ReferenceEquals(document, CurrentProject);

    private void PublishCompletedRunTiming(MachineProjectDocument document, bool showToast, bool hasTrace)
    {
        if (!IsCurrentTimingDocument(document)) return;
        // Keep the timing record separate from the completed run's status text.
        if (showToast && TimingChart is not null)
        {
            ShowToast(OpenVisionLanguageService.T("Shell.Run.TimingRecordedToast"), OpenVisionLanguageService.T("Shell.Run.OpenTimingChart"), () =>
            {
                if (!IsCurrentTimingDocument(document)) return;
                Navigation.OpenSimulationOverviewWorkspaceCommand.Execute(null);
                Navigation.IsSimulationBottomFolded = false;
                Navigation.SelectedEquipmentEvidenceTabIndex = ShellNavigationViewModel.TimingChartEquipmentEvidenceTabIndex;
                Navigation.IsEvidenceExpanded = true;
            });
            _timingChartToastCommand = ToastActionCommand;
        }
        if (hasTrace && _simulationSession.Engine is FixedStepSimulationEngine engine)
            TimingChart?.Apply(engine.LastTimingTrace);
    }

    private void CompleteProjectRuntimeApplication(MachineProjectDocument project)
    {
        if (_disposed)
        {
            return;
        }

        _camera.InvalidatePreparation();
        var replacingDocument = !ReferenceEquals(project, CurrentProject);
        if (project.Id != CurrentProject.Id) Navigation.ClearResultSettingsReturn();
        _projectLifecycle.ReplaceProject(project);
        if (replacingDocument)
        {
            _authoringTools?.CancelRecording();
            TimingChart?.Apply(null);
            TimingChart?.ClearVerificationRecords();
            if (_timingChartToastCommand is not null && ReferenceEquals(ToastActionCommand, _timingChartToastCommand))
                ClearToast();
            _timingChartToastCommand = null;
        }
        ImageTools?.ResetDocument();
        _runEvidence?.Reset();
        _sessionParticipants.ResetEvidence();
        _camera.ClearEvidence();
        ApplyProjectPresentation(project);
        RuntimeDebugger.LoadProject(project, resetSession: true);
        _passedSteps.Reset();
        _layoutAuthoring.Reset();
        _runtimeDefinitionDirty = false;
        _recipeEditedAfterRun = false;
        _finishedRunKeptForEditing = false;
        OnPropertyChanged(nameof(IsRecipeEditedAfterRun));
        UpdateRunToolAvailability();
        IsRunning = false;
        ApplyDesignMode(true);
        var currentSnapshot = _simulationSession.Engine.CurrentSnapshot;
        SceneSnapshots.Publish(currentSnapshot);
        ApplyMonitorSnapshot(currentSnapshot);
        SimulationWorkspace.AcceptRuntimeProjectionDefaults();
        if (!_isApplyingHistoricalDraft) AcceptCurrentProjectAsSaved();
        ScheduleLastGoodRecipeCapture();
    }

    private bool RequiresRuntimeApplication => _runtimeDefinitionDirty || _replayRuntimeApplied ||
        _runtimeDefinitionApplicationWorkflow.SampleFolderChanged;

    internal async Task<bool> EnsureRuntimeDefinitionAppliedAsync()
    {
        if (_disposed)
        {
            return false;
        }

        if (!RequiresRuntimeApplication)
        {
            return true;
        }

        var result = await _runtimeDefinitionApplicationWorkflow.ApplyAsync(CurrentProject);
        if (_disposed)
        {
            return false;
        }

        if (result.IsAccepted) _replayRuntimeApplied = false;

        if (!result.IsAccepted)
        {
            StatusMessage = RuntimeDefinitionRejectionText.Status(CurrentProject, result);
            // StatusMessage는 화면에 묶인 곳이 없어 실행 · 수동 조작 시작이 말없이 거절됐다(역할 2회차). 사용자가 시작한 경로에서는 같은 글을 알림으로 보인다.
            // 레시피를 고칠 때마다 도는 장면 재구성(RebuildSceneAfterRecipeEditAsync)에서는 알림을 띄우지 않는다.
            if (!_isRebuildingAfterRecipeEdit) ShowToast(StatusMessage);
            if (result.Outcome == RuntimeDefinitionApplicationOutcome.CompilationRejected)
            {
                _runtimeObservabilityJournal.Log("Project", $"Simulation build rejected · {result.CompilationDetail}");
            }
            else if (result.CommandResult is { } commandResult)
            {
                _runtimeObservabilityJournal.Log("Project", $"Simulation build rejected · {commandResult.ErrorCode}: {commandResult.Detail}");
            }
            return false;
        }

        _runtimeDefinitionDirty = false;
        UpdateRunToolAvailability();
        ApplyMonitorSnapshot(_simulationSession.Engine.CurrentSnapshot);
        _runtimeObservabilityJournal.Log("Runtime", "Authored machine rebuilt for Simulation ON");
        return true;
    }

    // 시안 rerunReplayCurrent: 저장 이미지 재실행은 레시피 문서를 바꾸지 않는다. 이번 실행의 런타임 정의만 카메라 입력을 재생 세트로 바꾼 사본으로 만들고,
    // 실행 기록의 "당시 설정"에는 레시피 원본을 남긴다. 다음 일반 실행 · 수동 조작은 EnsureRuntimeDefinitionAppliedAsync가 레시피 정의로 다시 적용한다.
    private async Task<bool> ApplyReplayRuntimeDefinitionAsync(IRunInputOverride replay, MachineProjectDocument requested)
    {
        if (_disposed || !ReferenceEquals(requested, CurrentProject)) return false;
        MachineProjectDocument runtimeProject;
        try { runtimeProject = replay.CreateRuntimeProject(requested); }
        catch (Exception exception) when (exception is InvalidOperationException or ProjectDocumentLoadException or System.Text.Json.JsonException)
        {
            StatusMessage = replay.LocksFeedCount ? OpenVisionLanguageService.T("RunHistory.SampleOrder.Changed")
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Replay.RuntimeRejected"), exception.Message);
            return false;
        }

        _replayRuntimeApplied = true;
        var result = await _runtimeDefinitionApplicationWorkflow.ApplyAsync(runtimeProject, requested);
        if (_disposed) return false;
        if (!result.IsAccepted)
        {
            var detail = result.CompilationDetail ?? (result.CommandResult is { } command ? $"{command.ErrorCode}: {command.Detail}" : string.Empty);
            StatusMessage = replay.LocksFeedCount ? RuntimeDefinitionRejectionText.Status(runtimeProject, result)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Replay.RuntimeRejected"), detail);
            _runtimeObservabilityJournal.Log("Project", $"Replay build rejected · {detail}");
            return false;
        }

        _runtimeDefinitionDirty = false;
        UpdateRunToolAvailability();
        ApplyMonitorSnapshot(_simulationSession.Engine.CurrentSnapshot);
        _runtimeObservabilityJournal.Log("Runtime", $"Camera input replay applied for this run · {replay.RunLabel} · cameras {replay.CameraCount}");
        return true;
    }

    private void ApplyProjectPresentation(MachineProjectDocument project)
    {
        RunHistory?.LoadProject();
        IsStationUnitEditorOpen = false;
        IsEquipmentComponentLibraryDialogOpen = false;
        _recipeAuthoring?.ResetPresentation();
        _camera.LoadProject(project, CurrentProjectPath);
        OnPropertyChanged(nameof(ProjectAxes));
        OnPropertyChanged(nameof(ProjectDevices));
        OnPropertyChanged(nameof(ProjectUnits));
        _selectionSynchronization.ClearEditors();
        ProjectTree.LoadProject(project);
        Layout.Load(project);
        RefreshSimulationDeviceRows(project);
        _recipeAuthoring?.Connections.Load(project, Layout.SelectedItem?.Id);
        _recipeAuthoring?.Connections.SetProjectRevision(_projectLifecycle.Revision);
        SequenceEditor.Load(project);
        DockSequence.Refresh(SequenceEditor.SelectedSequence, SequenceEditor.Steps);
        DockSequence.SelectedStepId = SequenceEditor.SelectedStep?.Id;
        OnPropertyChanged(nameof(SequenceNavigationItems)); OnPropertyChanged(nameof(SequencePipelineBadgeText)); RaiseSequenceCardsChanged();
        OnPropertyChanged(nameof(SelectedSequenceNavigationKey));
        SimulationWorkspace.LoadProjectScenario(project.Simulation);
        _sessionParticipants.LoadProject(project);
        RefreshManualEquipmentProjection();
        RefreshCameraCommissioningProjection();
        Properties.ShowNode(null);
        RefreshProjectIdentity();
        StatusMessage = OpenVisionLanguageService.T("Shell.Status.Ready");
        // 레시피를 열 때는 저장된 값을 필드에 직접 넣는다. setter를 거치면 저장 전 표시와 Rev가 올라간다.
        _runMode = ToRunExecutionMode(project.MaterialFlow.RunMode);
        OnPropertyChanged(nameof(RunMode));
        RaiseRunModeChanged();
        OnPropertyChanged(nameof(ProjectStatusText));
        OnPropertyChanged(nameof(ProjectRevisionText));
        OnPropertyChanged(nameof(EquipmentFooterStatusText));
        OnPropertyChanged(nameof(SelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionNameText));
        OnPropertyChanged(nameof(AxisCountText));
        OnPropertyChanged(nameof(LayoutComponentCountText));
        OnPropertyChanged(nameof(HasEmbeddedSequence));
        OnPropertyChanged(nameof(HasAutomaticRun));
        OnPropertyChanged(nameof(RunTargetText));
        OnPropertyChanged(nameof(RunTargetSummaryText));
        OnPropertyChanged(nameof(HasAuthoredLayout));
        OnPropertyChanged(nameof(HasCycleStartInput));
        OnPropertyChanged(nameof(ControlOwnerHelpText));
        OnPropertyChanged(nameof(SceneTitleText));
        OnPropertyChanged(nameof(CurrentSequenceName));
        OnPropertyChanged(nameof(CurrentSequenceStepText));
        _sessionParticipants.Refresh(invalidateCommands: true);
        InvalidateCommands();
    }

    internal static SimulationRuntimeConfiguration BuildRuntimeConfiguration(MachineProjectDocument project, string? projectPath = null)
    {
        var result = ImageSetJudgmentPreparer.CompileProject(new MachineProjectRuntimeCompiler(SimulationFixedStep), project, projectPath, BuildIdentity.Current);
        if (result.IsSuccess)
        {
            return result.Configuration!;
        }

        var errors = string.Join(
            "; ",
            result.Errors.Select(error =>
                $"{error.Code}({error.TargetId ?? "project"}): {error.Message}"));
        throw new InvalidDataException(errors);
    }

    #endregion

    #region Runtime Projection

    private void RefreshManualEquipmentProjection(
        SimulationSnapshot? snapshot = null,
        bool invalidateCommands = true)
    {
        if (_disposed) return;
        _manualEquipment.RefreshProjection(snapshot, invalidateCommands);
        RefreshEquipmentInspectorManualPresentation();
        _studioHost?.RaiseRuntimeProjectionChanged(); // 시운전 모듈의 장치 칸(1-c2)도 같은 때 다시 판정한다.
    }

    private async Task<bool> PrepareSelectedManualControlAsync()
    {
        if (!_isManualControlEntryReady || _disposed || _sessionCloseRequested || _isModeTransitioning
            || _isApplyingProject || IsValidationBusy || _simulationSession.RunControl.IsBusy
            || IsRunning || RuntimeProjection.AutomaticRun.IsActive
            || RuntimeProjection.CurrentSequence?.Status == SequenceExecutionStatus.Running
            || Layout.SelectionCount != 1 || !Navigation.IsEquipmentWorkspace
            || IsStationUnitEditorOpen || IsBulkMoveEditorOpen) return false;
        if (!TryResolvePendingPlacementDraft()) return false;
        var project = CurrentProject;
        _manualEquipment.BeginRuntimePreparation();
        return await EnsureRuntimeDefinitionAppliedAsync() && ReferenceEquals(project, CurrentProject);
    }

    private ManualEquipmentProjection CreateManualEquipmentProjection(SimulationSnapshot? snapshot = null) =>
        new(
            snapshot ?? PresentationSnapshot,
            Layout.SelectedItem?.Id,
            Layout.SelectedItem?.Component?.Kind,
            IsRunMode,
            _isApplyingProject,
            IsValidationBusy,
            _runtimeDefinitionDirty,
            IsRunning,
            RuntimeProjection.ControlOwner,
            RuntimeProjection.AutomaticRun.IsActive,
            RuntimeProjection.CurrentSequence?.Status,
            RuntimeProjection.CurrentAxis is not null,
            RuntimeProjection.CurrentAxis?.State == AxisState.Error,
            HasCurrentCamera: RuntimeProjection.CurrentCamera is not null,
            IsRunControlBusy: !_isManualControlEntryReady || _simulationSession.RunControl.IsBusy,
            IsModeTransitioning: _isModeTransitioning,
            IsSelectionEligible: Layout.SelectionCount == 1 && Navigation.IsEquipmentWorkspace
                && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen);

    private CameraCommissioningProjection CreateCameraCommissioningProjection()
    {
        var cameraDefinition = CurrentCameraDefinition;
        var fallbackCameraName = CurrentProject.Devices
            .FirstOrDefault(device => device.Kind == DeviceKind.Camera)
            ?.Name;
        return new(
            RuntimeProjection.CurrentCamera,
            cameraDefinition is not null,
            fallbackCameraName,
            cameraDefinition?.Camera?.SingleImageSource,
            CurrentProjectPath,
            _camera.SelectedCameraRecipe,
            SimulationFixedStep,
            _simulationSession.Engine.CurrentSnapshot.RunMode,
            IsRunMode,
            _isApplyingProject,
            IsValidationBusy,
            _runtimeDefinitionDirty,
            IsRunning,
            RuntimeProjection.ControlOwner,
            RuntimeProjection.AutomaticRun.IsActive,
            RuntimeProjection.CurrentSequence?.Status,
            cameraDefinition?.Camera?.NumericalInput);
    }

    private void RefreshCameraCommissioningProjection(bool invalidateCommands = true) =>
        _camera.RefreshProjection(invalidateCommands);

    private SimulationRuntimeProjectionSelection CreateRuntimeProjectionSelection()
    {
        var selectedLayout = Layout.SelectedItem;
        var selectedTreeAxisId = ProjectTree.SelectedNode is
            { Kind: global::OpenVisionLab.MachineStudio.Model.TreeNodeKind.Axis } selected
            ? selected.Id
            : null;
        var projectCameraId = CurrentProject.Devices.FirstOrDefault(device =>
            device.Kind == DeviceKind.Camera)?.Id;

        return new(
            selectedLayout?.Component?.Kind,
            selectedLayout?.BehaviorBindingId,
            selectedTreeAxisId,
            _camera.SelectedCameraId ?? projectCameraId,
            ActiveSequenceId);
    }

    private readonly object _monitorUpdateGate = new();

    internal void ApplyMonitorSnapshot(SimulationSnapshot snapshot)
    {
        // 스냅샷 하나를 적용하는 동안 이 뷰모델의 속성 알림이 수백 번 나간다. 첫 사용 안내는 알림마다 다시 판정하지 않고 적용이 끝날 때 한 번 판정한다.
        void Apply()
        {
            _camera.CoalescePresentationPropertyNotifications(() => ApplyMonitorProjection(snapshot));
            HandleRunEndFromSnapshot(snapshot);
        }
        // Without a WPF dispatcher the snapshot reader and selection handlers can run on separate threads.
        lock (_monitorUpdateGate)
        {
            if (InspectionTrials is { } trials) trials.DeferRefresh(Apply);
            else Apply();
            if (!IsDesignMode) ResumeEditingAfterFinishedRun();
        }
    }

    private void ApplyMonitorProjection(SimulationSnapshot snapshot)
    {
        if (_editResetReceipt is { } receipt && !MatchesEditReset(receipt)) ClearEditResetReceipt();
        EquipmentMaterialFlow.Update(CurrentProject, Layout.Items, IsDryRunPlaybackActive ? PresentationSnapshot : snapshot, SceneProductRunNumber);
        bool wasAutomaticRunActive = RuntimeProjection.AutomaticRun.IsActive;
        _runtimeProjectionCoordinator.Apply(
            snapshot,
            CreateRuntimeProjectionSelection());
        if (wasAutomaticRunActive != RuntimeProjection.AutomaticRun.IsActive) OnPropertyChanged(nameof(CanEditSelectedResponseLimit));
        // 실행 중 타이밍 차트: LiveTimingTrace는 부를 때마다 기록 전체를 잠금 안에서 복사하므로 250 ms에 한 번만 부른다. 실행 끝은 LastTimingTrace로 따로 반영한다.
        if (TimingChart is { FollowLatest: true } && snapshot.AutomaticRun.IsActive
            && Environment.TickCount64 - _liveTimingAppliedMs >= 250
            && _simulationSession.Engine is FixedStepSimulationEngine liveEngine && liveEngine.LiveTimingTrace is { } liveTrace)
        {
            _liveTimingAppliedMs = Environment.TickCount64;
            TimingChart?.Apply(liveTrace);
        }
        var activeSequence = IsRunMode && RuntimeProjection.CurrentSequence?.Status == SequenceExecutionStatus.Running
            ? RuntimeProjection.CurrentSequence
            : null;
        // 시안 v21 지나간 경로: 새 실행이 시작되면 흐름도 카드의 지난 표시를 지우고 그 실행 기준으로 다시 모은다(같은 실행이면 아무것도 하지 않음).
        if (((ISimulationRunRecordSource)_simulationSession.Engine).ActiveRunId is { } activeRunId) SequenceEditor.BeginVisitedTrace(activeRunId);
        SequenceEditor.ApplyRuntimeStep(activeSequence?.ActiveSequenceId ?? activeSequence?.SequenceId,
            activeSequence?.CurrentStepId, snapshot.RunMode == SimulationRunMode.Paused, activeSequence?.ElapsedInStep ?? TimeSpan.Zero);
        // 알람(Faulted)인 시퀀스의 현재 스텝을 알린다. Faulted 스냅샷도 CurrentStepId를 그대로 가진다.
        // CurrentSequence는 시퀀스 하나만 가리키므로 다른 유닛이 알람이면 놓친다. 유닛 시퀀스 전체(RecipeSequences)에서 먼저 찾는다.
        var alarmSequence = IsRunMode
            ? RuntimeProjection.RecipeSequences.FirstOrDefault(sequence => sequence.Status == SequenceExecutionStatus.Faulted && sequence.CurrentStepId is not null)
                ?? (RuntimeProjection.CurrentSequence is { Status: SequenceExecutionStatus.Faulted, CurrentStepId: not null } faulted ? faulted : null)
            : null;
        var previousAlarmTarget = Layout.AlarmDeviceId;
        Layout.SetSceneAlarm(alarmSequence?.ActiveSequenceId ?? alarmSequence?.SequenceId,
            alarmSequence?.LastError?.StepId ?? alarmSequence?.CurrentStepId);
        if (previousAlarmTarget != Layout.AlarmDeviceId) RaiseCanExecuteChanged(_openStopTarget);
        SequenceEditor.ApplyRuntimeAlarm(alarmSequence?.ActiveSequenceId ?? alarmSequence?.SequenceId,
            alarmSequence?.CurrentStepId, alarmSequence?.ElapsedInStep ?? TimeSpan.Zero);
        InspectionLink?.Refresh(Extensibility.StudioInspectionRefresh.Runtime);
        NotifyProjectAndRuntimeChanged();
    }

    // 실행이 끝난 지점(진행 중 → 끝남, 또는 알람 정지가 처음 보인 때)을 스냅샷 전이로 한 번만 잡는다. 새 실행이 시작되면 다시 열린다.
    private bool _runWasActive;
    private bool _runEndHandled;
    private bool _reconcilingTerminalSensorTimeout;
    private bool _alarmStopShown;

    // 알람 정지: 자동 실행이 시퀀스 알람으로 끝나 알람 시퀀스가 남아 있는 상태(수동 조작 제외). 상태 글자와 [정지] · 새 실행 허용이 같은 판정을 쓴다.
    private static bool IsTerminalAlarmSnapshot(SimulationSnapshot snapshot) =>
        !snapshot.AutomaticRun.IsActive && snapshot.ControlOwner != SimulationControlOwner.Manual
        && snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Faulted && sequence.LastError is not null);

    internal bool IsAlarmStopped => !IsRunning && !IsDesignMode && !_isModeTransitioning && IsTerminalAlarmSnapshot(_simulationSession.Engine.CurrentSnapshot);
    private sealed record TerminalSensorFaultEdit(MachineProjectDocument Project, long Revision, SequenceExecutionError Error,
        string RunId, long Generation, string TargetId, int TimeoutMs);
    private TerminalSensorFaultEdit? _terminalSensorFaultEdit;

    private void HandleRunEndFromSnapshot(SimulationSnapshot snapshot)
    {
        if (_disposed) return;
        var active = snapshot.AutomaticRun.IsActive || snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Running);
        var alarm = snapshot.Sequences.FirstOrDefault(sequence => sequence.Status == SequenceExecutionStatus.Faulted && sequence.LastError is not null)?.LastError;
        // 알람 종류와 관계없이 자동 실행이 알람으로 끝나면 엔진을 일시정지하고 실행 중을 푼다(시간이 멈추고 이상 조건을 바로 바꿀 수 있다).
        if (!active && IsRunning && alarm is not null && !_reconcilingTerminalSensorTimeout)
            _ = ReconcileTerminalSensorTimeoutAsync(alarm);
        var alarmStopped = IsTerminalAlarmSnapshot(snapshot);
        if (alarmStopped != _alarmStopShown)
        {
            _alarmStopShown = alarmStopped;
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(SimulationEngineStateText));
            OnPropertyChanged(nameof(CurrentRunStatusText));
            OnPropertyChanged(nameof(RunStateCaptionText));
            RaiseCanExecuteChanged(_abortSequenceCommand);
        }
        var ended = (_runWasActive && !active) || alarm is not null;
        _runWasActive = active;
        if (active && alarm is null) _runEndHandled = false;
        if (!ended || _runEndHandled) return;
        _runEndHandled = true;
        // spec5 S10-7(1677): 알람이 끝나는 순간 선택 유닛 · 스텝이 알람이 난 유닛 · 스텝으로 바뀐다(해당 유닛이 레시피에 있을 때). 화면 이동은 하지 않는다.
        if (alarm is not null) SelectAlarmUnitAndStep(alarm);
        ScheduleForcedKeptToast();
    }

    private async Task ReconcileTerminalSensorTimeoutAsync(SequenceExecutionError error)
    {
        if (!_simulationSession.RunControl.TryGetCurrentTerminalAutomaticFault(error, out var snapshot) || snapshot.ProjectId != CurrentProject.Id) return;
        _reconcilingTerminalSensorTimeout = true;
        try { await _simulationSession.RunControl.ReconcileTerminalSensorTimeoutAsync(error); }
        catch (Exception exception) { HandleCommandException(exception); }
        finally { _reconcilingTerminalSensorTimeout = false; }
    }

    private SequenceStepDefinition? FindSensorWaitTimeoutStep(SequenceExecutionError error) => error.Code == SequenceExecutionErrorCode.StepTimedOut
        && CurrentProject.Sequences.FirstOrDefault(sequence => sequence.Id == error.SequenceId)?.Steps.Find(step => step.Id == error.StepId)
            is { Action: SequenceStepAction.WaitSignal } wait
        && CurrentProject.Devices.Any(device => device.Sensor?.OutputChannelId is { Length: > 0 } channel && channel == wait.TargetId) ? wait : null;

    private bool IsSensorWaitTimeout(SequenceExecutionError error) => FindSensorWaitTimeoutStep(error) is not null;

    private void SelectAlarmUnitAndStep(SequenceExecutionError alarm)
    {
        if (!CanNavigateSequenceUnits || SequenceEditor.HasPendingStepDraft || Layout.SelectedComponentEditor?.HasPendingInspectorDraft == true) return;
        var sequence = CurrentProject.Sequences.FirstOrDefault(item => item.Id == alarm.SequenceId);
        if (sequence is null) return;
        if (sequence.UnitId is { Length: > 0 } unitId && CurrentProject.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == unitId)) Layout.ShowUnit(unitId);
        if (alarm.StepId is not null && sequence.Steps.Any(step => step.Id == alarm.StepId)) SequenceEditor.SelectStep(alarm.SequenceId, alarm.StepId);
        else SequenceEditor.SelectSequence(alarm.SequenceId);
    }

    private System.Windows.Threading.DispatcherTimer? _forcedKeptTimer;

    // spec5 S7-10(1424): 끝난 뒤 강제값이 남아 있으면 0.3 s 뒤 "강제 n건 유지 중 · 다음 실행에도 적용됩니다" 토스트 + [해제].
    private void ScheduleForcedKeptToast()
    {
        _forcedKeptTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(0.3) };
        _forcedKeptTimer.Tick -= OnForcedKeptTimerTick;
        _forcedKeptTimer.Tick += OnForcedKeptTimerTick;
        _forcedKeptTimer.Stop();
        _forcedKeptTimer.Start();
    }

    internal void OnForcedKeptTimerTick(object? sender, EventArgs e)
    {
        _forcedKeptTimer?.Stop();
        if (_disposed || DigitalIo.ForcedCount == 0) return;
        ShowToast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.RunForcedKeptNotice"), DigitalIo.ForcedCount),
            OpenVisionLanguageService.T("Equipment.Clear"), () => { if (DigitalIo.ClearAllForcesCommand.CanExecute(null)) DigitalIo.ClearAllForcesCommand.Execute(null); });
    }

    private bool CanApplyRuntimeSnapshot(SimulationSnapshot snapshot) =>
        !_disposed
        && !_sessionCloseRequested
        && !_isApplyingProject
        && IsCurrentRuntimeSnapshot(snapshot);

    private bool IsCurrentRuntimeSnapshot(SimulationSnapshot snapshot)
    {
        var current = _simulationSession.Engine.CurrentSnapshot;
        return snapshot.RuntimeGeneration == current.RuntimeGeneration
            && string.Equals(snapshot.ProjectId, current.ProjectId, StringComparison.Ordinal);
    }

    private bool CanOpenStepAxisSettings() => CanNavigateSequenceUnits && IsSceneEditable && SequenceEditor.IsStepDraftEditable
        && Navigation.IsSequenceWorkspace && !Navigation.IsModalOverlayOpen && !IsValidationBusy
        && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen && !IsEquipmentComponentLibraryDialogOpen
        && _selectionSynchronization.FindStepAxisSettingsTarget() is not null;

    private bool CanOpenRunCaptureCameraSettings(RunCaptureRecord capture) => CanNavigateSequenceUnits && IsSceneEditable
        && Navigation.IsResultsWorkspace && !Navigation.IsModalOverlayOpen && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen
        && !IsEquipmentComponentLibraryDialogOpen && Camera.SelectCameraCommand.CanExecute(capture.CameraId)
        && CurrentProject.Devices.Any(device => device.Kind == DeviceKind.Camera && device.Id == capture.CameraId);

    private void OpenRunCaptureCameraSettings(RunCaptureRecord capture)
    {
        if (!RunHistory.OpenCameraSettingsCommand.CanExecute(capture) || !TryResolvePendingPlacementDraft()) return;
        if (!RunHistory.OpenCameraSettingsCommand.CanExecute(capture) || !Navigation.OpenResultCameraSettings()) return;
        Camera.SelectCameraCommand.Execute(capture.CameraId);
    }

    // 시안 openInputCap: 카메라 설정을 연 뒤 그 실행의 이 촬영을 비전 화면에 고정 표시한다(기준 이미지 · 촬영 · 검사 비교). 목록에 없으면 최신 이미지 표시를 유지한다.
    private void OpenRunCaptureInVision(RunCaptureRecord capture, string runId)
    {
        OpenRunCaptureCameraSettings(capture);
        if (!Navigation.IsInspectionWorkspace) return;
        var option = Camera.Frames.Options.FirstOrDefault(item => item.Key is { } key && key.ScopeId == runId
            && key.CameraId == capture.CameraId && key.AcquisitionId == capture.AcquisitionId);
        if (option is not null) Camera.Frames.SelectedOption = option;
    }

    private bool CanOpenExperimentCameraInput(CameraExecutionInputItem input) =>
        Navigation.IsSimulationOverviewWorkspace && Navigation.SelectedSimulationConditionsTabIndex == ShellNavigationViewModel.SimulationAdvancedConditionsTab
        && !Navigation.IsModalOverlayOpen && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen
        && !_isApplyingProject && !_isModeTransitioning && AreSimulationObservationsCurrent
        && input.ProjectId == CurrentProject.Id && input.RuntimeGeneration == _simulationSession.Engine.CurrentSnapshot.RuntimeGeneration
        && Camera.CurrentCameraInputs.Contains(input);

    private bool CanObserveSimulationScope() => !_disposed && !_sessionCloseRequested
        && Navigation.IsSimulationOverviewWorkspace && !Navigation.IsModalOverlayOpen && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen
        && !_isApplyingProject && !_isModeTransitioning;

    private MachineUnitDefinition? FindSimulationObservationUnit(object? parameter)
    {
        if (parameter is not string id || string.IsNullOrWhiteSpace(id)) return null;
        var units = CurrentProject.Stations.SelectMany(station => station.Units).Where(unit => string.Equals(unit.Id, id, StringComparison.Ordinal)).Take(2).ToArray();
        return units.Length == 1 ? units[0] : null;
    }

    private bool CanOpenSimulationObservationStep(SimulationSequenceObservation observation) =>
        Navigation.IsSimulationOverviewWorkspace && !Navigation.IsModalOverlayOpen && !IsStationUnitEditorOpen && !IsBulkMoveEditorOpen
        && !_isApplyingProject && !_isModeTransitioning && AreSimulationObservationsCurrent && observation.CanOpenStep
        && observation.ProjectId == CurrentProject.Id && observation.Matches(_simulationSession.Engine.CurrentSnapshot)
        && CurrentProject.Sequences.Any(sequence => sequence.Id == observation.SequenceId && sequence.Steps.Any(step => step.Id == observation.StepId));

    // 2026-12-06 재생 할당 측정(refactor2): 스냅샷마다 아래 알림을 모두 보내, 화면에 묶인 글 · 표시 여부가 같은 값을 매번 다시 읽고 옮겼다.
    // 화면에 묶여 있고 코드 처리기가 따로 받지 않는 이름만 골라, 마지막으로 이 경로에서 알린 값과 같으면 알리지 않는다.
    // 같은 이름을 다른 경로에서 직접 알리면(언어 · 편집 · 모드 전환) ForgetDirectlyNotifiedSimulationBandValue가 기록을 지워 다음에 반드시 알린다.
    // 묶이지 않았거나 다른 경로에서도 스냅샷마다 알리는 이름, 목록 값은 예전처럼 늘 알린다.
    private readonly Dictionary<string, object?> _notifiedRuntimeStatusValues = new(StringComparer.Ordinal);
    private string? _raisingRuntimeStatusName;
    private static readonly object BoxedTrue = true;
    private static readonly object BoxedFalse = false;

    private void NotifyRuntimeStatusIfChanged(string name, Func<MainViewModel, object?> read)
    {
        object? value;
        // 예전에는 값을 바인딩만 읽어 읽기 예외를 바인딩이 삼켰다. 여기서 읽다가 실패하면 비교하지 않고 예전처럼 알린다.
        try { value = read(this); }
        catch (Exception)
        {
            _notifiedRuntimeStatusValues.Remove(name);
            OnPropertyChanged(name);
            return;
        }
        if (_notifiedRuntimeStatusValues.TryGetValue(name, out var notified) && (ReferenceEquals(notified, value) || Equals(notified, value))) return;
        _notifiedRuntimeStatusValues[name] = value;
        var raising = _raisingRuntimeStatusName;
        _raisingRuntimeStatusName = name;
        try { OnPropertyChanged(name); }
        finally { _raisingRuntimeStatusName = raising; }
    }

    private void NotifyProjectAndRuntimeChanged()
    {
        NotifyRuntimeStatusIfChanged(nameof(AreSimulationObservationsCurrent), static vm => vm.AreSimulationObservationsCurrent ? BoxedTrue : BoxedFalse);
        OnPropertyChanged(nameof(SimulationStatusText));
        OnPropertyChanged(nameof(SimulationSecondsStatusText)); RaiseSimulationBandChanged();
        OnPropertyChanged(nameof(ShellRunTimeStatusText));
        NotifyRuntimeStatusIfChanged(nameof(EquipmentVerdictStatusText), static vm => vm.EquipmentVerdictStatusText);
        NotifyRuntimeStatusIfChanged(nameof(IsEquipmentExternalInspectionWaiting), static vm => vm.IsEquipmentExternalInspectionWaiting ? BoxedTrue : BoxedFalse);
        OnPropertyChanged(nameof(TickStatusText));
        NotifyManualCommissioningChanged(invalidateCommands: false);
        NotifyAxisCommissioningChanged(invalidateCommands: false);
        _camera.RefreshProjection(invalidateCommands: false);
        OnPropertyChanged(nameof(CurrentSequenceName));
        OnPropertyChanged(nameof(CurrentSequenceStateText));
        OnPropertyChanged(nameof(CurrentSequenceStepText));
        OnPropertyChanged(nameof(CanAbortSequence));
        OnPropertyChanged(nameof(IsRunStopEndingAlarm));
        OnPropertyChanged(nameof(CanRetrySequence));
        OnPropertyChanged(nameof(AutomaticRunStateText));
        OnPropertyChanged(nameof(ConditionScenario));
        OnPropertyChanged(nameof(ConditionScenarioTargets));
        OnPropertyChanged(nameof(ScheduledFaultTargets));
        OnPropertyChanged(nameof(RecoverySequences));
        NotifyRuntimeStatusIfChanged(nameof(ConditionScenarioStateText), static vm => vm.ConditionScenarioStateText);
        OnPropertyChanged(nameof(ConditionScenarioProgressText));
        OnPropertyChanged(nameof(ConditionScenarioHealthText));
        OnPropertyChanged(nameof(CompletedCycleCountText));
        OnPropertyChanged(nameof(CycleStartSignalText));
        OnPropertyChanged(nameof(CycleActiveSignalText));
        OnPropertyChanged(nameof(CycleDoneSignalText));
        NotifyRuntimeStatusIfChanged(nameof(ControlOwnerText), static vm => vm.ControlOwnerText);
        NotifyRuntimeStatusIfChanged(nameof(SceneControlText), static vm => vm.SceneControlText);
        NotifyRuntimeStatusIfChanged(nameof(SelectedEquipmentStatus), static vm => vm.SelectedEquipmentStatus);
        RefreshSimulationDeviceRows(CurrentProject);
        _runEvidence?.NotifyRuntimeChanged();
        _sessionParticipants.Refresh(invalidateCommands: false);
        NotifyRuntimeStatusIfChanged(nameof(StateText), static vm => vm.StateText);
        NotifyRuntimeStatusIfChanged(nameof(SimulationSpeedText), static vm => vm.SimulationSpeedText);
        NotifyRuntimeStatusIfChanged(nameof(SimulationEngineStateText), static vm => vm.SimulationEngineStateText);
        NotifyRuntimeStatusIfChanged(nameof(CurrentRunStatusText), static vm => vm.CurrentRunStatusText);
        RaiseActiveSimulationRunChanged();
        OnPropertyChanged(nameof(RunStateCaptionText));
        UpdateResponseWaitTimer();
        NotifyRuntimeStatusIfChanged(nameof(HasRecipeExecutionStatus), static vm => vm.HasRecipeExecutionStatus ? BoxedTrue : BoxedFalse);
        NotifyRuntimeStatusIfChanged(nameof(RecipeExecutionStatusText), static vm => vm.RecipeExecutionStatusText);
        NotifyRuntimeStatusIfChanged(nameof(RunStatusText), static vm => vm.RunStatusText);
        OnPropertyChanged(nameof(RunTargetText));
        OnPropertyChanged(nameof(RunTargetSummaryText));
        _runTools?.RefreshDiagnostics();
        InvalidateCommands();
    }

    #endregion

    #region Evidence And Batch Results

    private VisionEvidenceContext CreateVisionEvidenceContext() =>
        new(
            CurrentProject.Id,
            _projectLifecycle.SerializeForEvidence(),
            BuildIdentity.Current,
            CurrentProjectPath,
            _camera.SelectedCameraId,
            _camera.SelectedCameraRecipe,
            ValidateCurrentVisionFrameSource);

    private bool ValidateCurrentVisionFrameSource(string expectedFrameHash)
    {
        var projectPath = CurrentProjectPath;
        var source = CurrentCameraDefinition?.Camera?.SingleImageSource;
        if (string.IsNullOrWhiteSpace(projectPath) || source is null)
        {
            return false;
        }

        try
        {
            var projectRoot = Path.GetDirectoryName(Path.GetFullPath(projectPath));
            if (string.IsNullOrWhiteSpace(projectRoot))
            {
                return false;
            }

            return new ProjectRelativeSingleImageSource(
                projectRoot,
                source.SourceRelativePath,
                source.Width,
                source.Height,
                source.PixelFormat).MatchesContentHash(expectedFrameHash);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidDataException)
        {
            return false;
        }
    }


    #endregion

    #region Scenario Presentation

    internal void OnScenarioBatchPresentationChanged(bool invalidateCommands)
    {
        if (_disposed)
        {
            return;
        }

        OnPropertyChanged(nameof(IsBatchRunning));
        OnPropertyChanged(nameof(CanEditSelectedResponseLimit));
        OnPropertyChanged(nameof(IsScenarioConfigurationEnabled));
        OnPropertyChanged(nameof(IsBatchCancellationRequested));
        _runTools?.RefreshDiagnostics();
        NotifyAxisCommissioningChanged(invalidateCommands: false);
        if (invalidateCommands)
        {
            InvalidateCommands();
        }
    }

    #endregion

    #region Project Identity And Persistence

    private void RefreshProjectIdentity()
    {
        Title = IsStartupChoiceVisible ? "OpenVisionLab Machine Studio" : $"OpenVisionLab Machine Studio · {ProjectDisplayName}{(HasUnsavedChanges ? " *" : string.Empty)}";
        OnPropertyChanged(nameof(RecipeIdentityText));
        OnPropertyChanged(nameof(ProjectStatusText));
        OnPropertyChanged(nameof(ProjectSaveStateText));
        OnPropertyChanged(nameof(HasSavedProjectFile));
        OnPropertyChanged(nameof(ProjectRevisionText));
        OnPropertyChanged(nameof(EquipmentFooterStatusText));
        OnPropertyChanged(nameof(SceneTitleText));
    }

    private void InvalidateManualCameraPreparation()
        => _camera.InvalidatePreparation();

    private void CancelManualCameraPreparation()
        => _camera.CancelPreparation();

    // R5D2: TryAddJudgmentBranch가 시도하는 동안 true. 이 동안 변경 알림(Rev 증가 포함)은 미뤄 두고 성공 때만 한 번 낸다(UI 스레드 동기 호출 안에서만 쓴다).
    private bool _projectChangeHeld;
    private bool _projectChangeHeldPending;

    private void MarkCameraSourceChanged()
    {
        MarkProjectChanged();
        SequenceEditor.RefreshAuthoringTargets();
        OnPropertyChanged(nameof(RunButtonTooltip));
        OnPropertyChanged(nameof(IsRunAllImageSetsVisible));
        OnPropertyChanged(nameof(RunAllImageSetsText));
        OnPropertyChanged(nameof(RunButtonText));
    }

    internal void MarkProjectChanged(bool requiresRuntimeRebuild = true)
    {
        if (_projectChangeHeld) { _projectChangeHeldPending = true; return; }
        if (CurrentProject.Qualification is not null && RecipeQualification.Effective(CurrentProject) is null)
            CurrentProject.Qualification = null;
        ScheduleLastGoodRecipeCapture();
        _sessionParticipants.InvalidatePendingCommands();
        InvalidateManualCameraPreparation();
        _projectLifecycle.MarkChanged();
        Layout.RefreshConveyorLinks();
        _runTools?.ObserveCamera(CurrentProject);
        _recipeAuthoring?.Connections.SetProjectRevision(_projectLifecycle.Revision);
        VerificationCases?.NotifyProjectRevision(_projectLifecycle.Revision);
        EquipmentMaterialFlow.Update(CurrentProject, Layout.Items, PresentationSnapshot, SceneProductRunNumber);
        SyncDeviceStepMatrixScope();
        DeviceStepMatrix.Apply(CurrentProject);
        OnPropertyChanged(nameof(ProjectRevisionText));
        OnPropertyChanged(nameof(EquipmentFooterStatusText));
        _camera.VisionEvidence.RefreshContext();
        if (requiresRuntimeRebuild)
        {
            FaultManager?.VisionConditions?.SetRunInRecipe(false);
            _runtimeDefinitionDirty = true;
            OnPropertyChanged(nameof(AreSimulationObservationsCurrent));
            RaiseCanExecuteChanged(_openSimulationObservationStepCommand);
            RaiseCanExecuteChanged(_openExperimentCameraInputCommand);
            if (!IsRunning && !HasActiveSimulationRun && RunHistory is not null && (RunHistory.HasSessionRun || _runOutcomeText.Length > 0))
            {
                ClearFinishedRunAfterRecipeEdit();
            }
        }

        NotifyAxisCommissioningChanged(invalidateCommands: false);
        RefreshProjectDirtyState();
        _projectDiagnostics.NotifyCurrentProjectChanged();
    }

    // 되돌리기 · 다시 하기 뒤 화면 Rev를 되살린 스냅샷의 값으로 맞춘다(시안 undoRedo). 저장 상태는 내용 비교라 따로 바꾸지 않는다.
    private void RestoreProjectDisplayRevision(long displayRevision)
    {
        _projectLifecycle.RestoreDisplayRevision(displayRevision);
        OnPropertyChanged(nameof(ProjectRevisionText));
        OnPropertyChanged(nameof(ProjectRevisionTooltipText));
        OnPropertyChanged(nameof(EquipmentFooterStatusText));
    }

    // 실행 뒤 편집(실제 창 재검토 C). 시안 editLocked(H:6303)는 열린 실행(실행 중 · 일시정지)과 배치 후보만 편집을 막는다.
    // 실행이 끝나면 1. 장비 배치에서 확인 없이 바로 장치를 넣을 수 있고, 끝난 실행 상태는 첫 편집 때 지워진다(H:7298 editRecipe → H:7542 restoreIdleAfterEdit).
    // 실행 제어는 실행이 끝나도 실행 모드에 머무르므로, 장비 배치에 있을 때 엔진을 초기화하지 않고 편집 모드로만 돌린다(ApplyDesignMode).
    // 끝난 실행의 장면 · 상태 줄 제품 수(엔진 스냅샷)와 머리줄 결과 글자는 그대로 남고, 첫 편집(MarkProjectChanged → ClearFinishedRunAfterRecipeEdit)이나
    // 다음 실행 시작(1사이클 · 설정대로 실행의 "초기화 후 시작")이 그 상태를 지운다. 이 동안(IsFinishedRunKeptForEditing) 실행 제어에는 실행 모드로
    // 알려, 엔진 시퀀스가 '완료'로 남아 있어도 [1사이클 실행] · [초기화]가 실행이 끝났을 때와 같은 조건으로 켜진다(GetRunControlState).
    // 자동 전환은 정상 완료로 끝난 실행에만 건다(CanAutoResumeEditing). 알람 · 사용자 정지 · 수동 조작 · 재시도 대기 · 직접 [초기화]한 뒤처럼
    // 기존 복구 흐름이 있는 실행 모드는 그대로 두고, 라이브러리 위 잠금 안내에 이유와 [초기화하고 편집]을 보인다.
    // 2. 시퀀스 편집은 지나간 경로와 알람 표시를 유지한다. 사용자가 알람 실행을 명시적으로 끝낸 뒤에는 같은 선택에서 편집한다.
    private bool _finishedRunKeptForEditing;
    private long _finishedRunKeptGeneration = -1;
    private long _autoResumeRuntimeGeneration = -1;
    // [멈춘 실행 끝내기]가 초기화와 재시도 대기를 정리한 런타임 세대.
    private long _alarmStopEndedRuntimeGeneration = -1;
    private (bool Visible, bool OpenRun, bool CanResumeSequence) _equipmentEditLockShown;
    private ICommand? _resumeSequenceEditingCommand;
    private ICommand? _resetAndReturnToEditingCommand;

    // 편집 모드이지만 끝난 실행이 엔진에 그대로 남아 있는 동안. 첫 편집 · 새 실행 · 초기화로 런타임 세대가 바뀌면 저절로 끝난다.
    private bool IsFinishedRunKeptForEditing => _finishedRunKeptForEditing && IsDesignMode
        && _simulationSession.Engine.CurrentSnapshot.RuntimeGeneration == _finishedRunKeptGeneration;

    public ICommand ResumeSequenceEditingCommand => _resumeSequenceEditingCommand ??= CreateRelayCommand(
        _ => { if (CanResumeSequenceEditing()) ResumeEditingAfterFinishedRun(resumeSequence: true); },
        _ => CanResumeSequenceEditing());

    private bool CanResumeSequenceEditing() => !_disposed && Navigation.IsSequenceWorkspace && CanAutoResumeEditing(out _);

    private void ResumeEditingAfterFinishedRun(bool resumeSequence = false)
    {
        if (!_disposed
            && (Navigation.IsEquipmentWorkspace || Navigation.IsSequenceWorkspace)
            && CanAutoResumeEditing(out var generation)
            && (resumeSequence || Navigation.IsEquipmentWorkspace || generation == _alarmStopEndedRuntimeGeneration))
        {
            // 같은 런타임에서는 한 번만 자동으로 건다.
            _autoResumeRuntimeGeneration = generation;
            _finishedRunKeptGeneration = generation;
            // [정지]로 끝낸 알람 실행은 엔진이 이미 처음 상태로 초기화되어 남겨 둘 끝난 실행이 없다. 그때는 처음 연 레시피와 같은 편집 상태로 둔다.
            _finishedRunKeptForEditing = generation != _alarmStopEndedRuntimeGeneration;
            ApplyDesignMode(true);
            // 편집 모드 전환은 실행 단추 명령의 사용 가능 알림을 내지 않으므로(InvalidateModeCommands) 실행 제어 쪽 상태가 바뀐 지금 직접 알린다.
            InvalidateCommands();
            OnPropertyChanged(nameof(RunStateCaptionText));
        }

        RefreshEquipmentEditLock();
    }

    // 실행 모드이지만 열린 실행 · 진행 중인 실행 제어 · 모드 전환 · 수동 조작 진입이 없고, 안내 연습(자체 전환 규칙을 가짐)도 열려 있지 않은 때.
    private bool IsRunModeIdle() => !_disposed && !IsDesignMode && !_isModeTransitioning && !_isApplyingProject && !_sessionCloseRequested
        && !IsStartupChoiceVisible && !IsLessonVisible && !IsEquipmentRunOpen && !IsValidationBusy && !IsDryRunPlaybackActive
        && !_simulationSession.RunControl.IsBusy && !_manualEquipment.IsStartingManualControl;

    private bool IsEquipmentRunOpen => IsEditLockedByRun || HasActiveSimulationRun || IsBatchRunning || IsConditionBatchRunning;

    // 2. 시퀀스 편집에서 실행이 끝난 뒤 실행 모드에 남은 상태(끝난 실행 장면 · 알람 표시를 유지한다. ResumeEditingAfterFinishedRun 참고).
    // 이때 재생 막대를 조작하면 재생 미리보기를 그린다. 열린 실행 · 실행 제어 처리 · 모드 전환 · 재생 기록 · 수동 조작 중에는 실제 장면을 둔다.
    private bool CanPreviewSequencePlaybackAfterRun() => !_disposed && Navigation?.IsSequenceWorkspace == true && !IsDesignMode && !_isModeTransitioning
        && !_isApplyingProject && _simulationSession is { } session && !session.RunControl.IsBusy
        && session.Engine.CurrentSnapshot.ControlOwner != SimulationControlOwner.Manual
        && !IsEquipmentRunOpen && !IsDryRunPlaybackActive
        && _manualEquipment?.IsManualControlAdmissionLocked != true && _manualEquipment?.IsStartingManualControl != true;

    // 수동 조작 뒤 초기화 영수증([편집으로 돌아가기])과 첫 사용 4단계 복귀는 자기 단추로 편집에 돌아가므로 여기서 대신 돌리거나 안내하지 않는다.
    private bool HasOwnEditingRecovery => _editResetReceipt is not null || NeedsTrialEditing;

    // 자동으로 편집 전환을 거는 상태: 이 런타임에서 실행이 막 끝났고(마지막 실행 기록이 지금 런타임 세대), 알람 · 중단 · 수동 조작 · 재시도 대기가 남지 않았으며
    // (정상 완료), 같은 런타임에서 아직 시도하지 않았다. 사용자가 직접 [초기화]한 뒤처럼 끝난 실행이 없는 실행 모드나 사용자 정지 · 알람으로 끝난 실행은
    // 기존 흐름(초기화 · 재시도 · 결과 확인)을 바꾸지 않도록 자동으로 돌리지 않고 잠금 안내로 넘긴다.
    private bool CanAutoResumeEditing(out long generation)
    {
        var snapshot = _simulationSession.Engine.CurrentSnapshot;
        generation = snapshot.RuntimeGeneration;
        return IsRunModeIdle() && !HasOwnEditingRecovery && generation != _autoResumeRuntimeGeneration
            && snapshot.ProjectId == CurrentProject.Id && snapshot.ControlOwner != SimulationControlOwner.Manual
            && !snapshot.AutomaticRun.IsActive && _conditionsModule?.HasFaults(snapshot) != true && snapshot.ResetRetrySequenceId is null
            && snapshot.Sequences.All(sequence => sequence.Status is not (SequenceExecutionStatus.Running or SequenceExecutionStatus.Faulted or SequenceExecutionStatus.Aborted))
            && _manualEquipment.IsManualControlAdmissionLocked != true
            // 알람 정지를 [정지]로 끝낸 런타임: 초기화가 끝난 실행 기록을 지우므로 기록 대신 그 세대를 본다(위 조건으로 알람 · 재시도 대기가 남지 않았음을 확인).
            && (generation == _alarmStopEndedRuntimeGeneration
                || ((ISimulationRunRecordSource)_simulationSession.Engine).LastTerminalRun is { } terminal && terminal.RuntimeGeneration == generation
                    && _conditionsModule?.HasFaults(terminal) != true
                    && terminal.Sequences.All(sequence => sequence.Status is not (SequenceExecutionStatus.Faulted or SequenceExecutionStatus.Aborted)));
    }

    // 1. 장비 배치 라이브러리 위 잠금 안내. 시안 editRecipe(H:7298)는 열린 실행 중 편집을 누르면 "실행 중에는 편집할 수 없습니다. 정지를 누르세요."를 알린다.
    // 여기서는 라이브러리 단추가 꺼져 눌러 볼 수 없으므로 같은 문구와 [정지]를 그 자리에 보인다. 실행은 없지만 시뮬레이션 상태가 남았으면
    // (알람 · 사용자 정지 · 수동 조작 · 직접 초기화한 뒤, 또는 자동 전환의 초기화가 거부됨) 그 이유와 [초기화하고 편집].
    public bool IsEquipmentEditLockVisible => !_disposed && Navigation.IsEquipmentWorkspace && !IsDesignMode && !_isModeTransitioning
        && (IsEquipmentRunOpen || (IsRunModeIdle() && !HasOwnEditingRecovery && !CanAutoResumeEditing(out _)));

    public bool IsEquipmentEditLockedByOpenRun => IsEquipmentEditLockVisible && IsEquipmentRunOpen;

    // 시뮬레이션 상태를 초기화하고 편집으로 돌아간다(편집 모드 전환과 같은 길: BeginDesignModeTransition).
    public ICommand ResetAndReturnToEditingCommand => _resetAndReturnToEditingCommand ??= CreateRelayCommand(
        _ => { if (CanResetAndReturnToEditing()) IsDesignMode = true; },
        _ => CanResetAndReturnToEditing());

    private bool CanResetAndReturnToEditing() => Navigation.IsEquipmentWorkspace && IsRunModeIdle() && !HasOwnEditingRecovery;

    private void RefreshEquipmentEditLock()
    {
        if (_disposed) return;
        var shown = (IsEquipmentEditLockVisible, IsEquipmentEditLockedByOpenRun, CanResumeSequenceEditing());
        if (shown == _equipmentEditLockShown) return;
        _equipmentEditLockShown = shown;
        OnPropertyChanged(nameof(IsEquipmentEditLockVisible));
        OnPropertyChanged(nameof(IsEquipmentEditLockedByOpenRun));
        RaiseCanExecuteChanged(_resetAndReturnToEditingCommand);
        RaiseCanExecuteChanged(_resumeSequenceEditingCommand);
    }

    // 시안 R292: 끝난 실행이 화면에 남은 상태에서 레시피를 고치면 그 상태를 지우고 장면을 실행 전으로 되돌린다. 저장된 실행 기록(Runs)은 그대로 둔다.
    private void ClearFinishedRunAfterRecipeEdit()
    {
        _finishedRunKeptForEditing = false;
        RunHistory.ForgetSessionRuns();
        SetRunOutcome(string.Empty);
        _recipeEditedAfterRun = true;
        StatusMessage = OpenVisionLanguageService.T("Shell.RecipeEditedRunCleared");
        OnPropertyChanged(nameof(RunStateCaptionText));
        OnPropertyChanged(nameof(IsRecipeEditedAfterRun));
        OnPropertyChanged(nameof(RunStateEditedTooltipText));
        _ = RebuildSceneAfterRecipeEditAsync();
    }

    private async Task RebuildSceneAfterRecipeEditAsync()
    {
        if (_disposed || IsModeTransitioning || _isApplyingProject || _isRebuildingAfterRecipeEdit || IsRunning || _simulationSession.RunControl.IsBusy)
        {
            return;
        }

        _isRebuildingAfterRecipeEdit = true;
        try
        {
            var revision = _projectLifecycle.Revision;
            var applied = await EnsureRuntimeDefinitionAppliedAsync();
            if (_disposed || !applied)
            {
                return;
            }

            // 적용하는 사이 또 고쳤으면 방금 만든 장면은 최신이 아니다.
            if (_projectLifecycle.Revision != revision)
            {
                _runtimeDefinitionDirty = true;
                OnPropertyChanged(nameof(AreSimulationObservationsCurrent));
            }

            SceneSnapshots.Publish(_simulationSession.Engine.CurrentSnapshot);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Recipe edit scene rebuild failed: " + ex);
        }
        finally
        {
            _isRebuildingAfterRecipeEdit = false;
        }
    }

    private void RefreshProjectDirtyState()
    {
        if (_projectLifecycle.RefreshDirtyState())
        {
            OnPropertyChanged(nameof(HasUnsavedChanges));
            RefreshProjectIdentity();
        }
    }

    private void AcceptCurrentProjectAsSaved()
    {
        if (_projectLifecycle.AcceptAsSaved())
        {
            OnPropertyChanged(nameof(HasUnsavedChanges));
            RefreshProjectIdentity();
        }
    }

    private void OnProjectTransitionCompleted(ProjectLifecycleTransition transition)
    {
        if (_disposed)
        {
            return;
        }

        HasProjectSaveFailure = false;
        InspectionLink?.CancelSuspendedWizard();
        _terminalSensorFaultEdit = null;

        if (_largeInspectionUndo is { } previous && !ReferenceEquals(transition.Project, previous.Template))
            _largeInspectionUndo = null;

        _newProjectPendingFirstGeneration = transition.Kind == ProjectLifecycleTransitionKind.NewProjectCreated ? transition.Project : null;
        _runTools?.ObserveDocument(transition.Project);
        Lessons?.ProjectReplaced(transition.Project, transition.Kind == ProjectLifecycleTransitionKind.ProjectOpened
            && transition.LoadResult?.IsRecoveredFromBackup != true ? transition.Path : null);
        InspectionTrials?.EndLesson();
        switch (transition.Kind)
        {
            case ProjectLifecycleTransitionKind.ProjectOpened:
                RefreshProjectIdentity();
                _camera.LoadProject(transition.Project, transition.Path);
                _runEvidence?.Restore();
                _sessionParticipants.RestoreEvidence();
                _camera.RestoreEvidence();
                Navigation.HideStartupChoice();
                if (transition.LoadResult?.IsRecoveredFromBackup == true)
                {
                    StatusMessage = OpenVisionLanguageService.T(
                        "Project.RecoveredFromBackupStatus",
                        "백업 파일(.bak)에서 프로젝트를 열었습니다. 원본 파일은 변경하지 않았습니다. 다른 이름으로 저장(Ctrl+Shift+S)하여 복구 사본을 만드세요.",
                        "Project opened from its .bak backup. The primary file was not changed. Use Save As (Ctrl+Shift+S) to create a recovery copy.");
                    _runtimeObservabilityJournal.Log(
                        "Project",
                        $"Opened from backup · source={transition.LoadResult.SourcePath} · reason={transition.LoadResult.RecoveryReason}");
                }
                else
                {
                    _runtimeObservabilityJournal.Log("Project", $"Opened {transition.Project.Name}");
                }

                RecordRecentRecipe(transition.Path, transition.Project.Name);
                break;
            case ProjectLifecycleTransitionKind.NewProjectCreated:
                RefreshProjectIdentity();
                _camera.SetProjectPath(null, isSaved: true);
                _camera.ClearEvidence();
                Navigation.EnterEquipmentAuthoring();
                _runtimeObservabilityJournal.Log("Project", "Created new project");
                break;
            case ProjectLifecycleTransitionKind.BundledSampleOpened:
                RefreshProjectIdentity();
                _camera.SetProjectPath(null, isSaved: true);
                Navigation.HideStartupChoice();
                Navigation.SelectedLeftToolTabIndex = 0;
                StatusMessage = OpenVisionLanguageService.T("Scene.ExampleOpenedStoppedStatus");
                _runtimeObservabilityJournal.Log("Project", $"Opened bundled sample · {transition.Project.Name}");
                InvalidateCommands();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(transition.Kind), transition.Kind, null);
        }

        _projectDiagnostics.NotifyProjectLoaded(transition.LoadResult);
        _projectDiagnostics.Refresh();
        VerificationCases?.Refresh();
    }

    private void OnProjectSaveCompleted(ProjectSaveLifecycleResult result)
    {
        if (_disposed)
        {
            return;
        }

        HasProjectSaveFailure = false;

        if (!result.Applied)
        {
            RefreshProjectDirtyState();
            RefreshProjectIdentity();
            _projectDiagnostics.Refresh();
            _runtimeObservabilityJournal.Log("Project", $"Save completed for a stale document revision · {result.Receipt.Revision}");
            return;
        }

        RefreshProjectIdentity();
        _camera.SetProjectPath(CurrentProjectPath, isSaved: true);
        _camera.CaptureEditor.NotifyProjectSaved();
        AcceptCurrentProjectAsSaved();
        if (Navigation.IsSimulationDevicesOpen) _executionConditions?.Refresh();
        _projectDiagnostics.NotifyProjectLoaded(null);
        _projectDiagnostics.Refresh();
        _runtimeObservabilityJournal.Log("Project", $"Saved {CurrentProject.Name}");
        RecordRecentRecipe(result.Receipt.SavedPath, CurrentProject.Name);
    }

    private void HandleProjectSaveFailure(Exception exception)
    {
        if (_disposed)
        {
            return;
        }

        StatusMessage = OpenVisionLanguageService.T(
            "Project.SaveFailedStatus",
            "프로젝트를 저장하지 못했습니다",
            "The project could not be saved");
        HasProjectSaveFailure = true;
        _runtimeObservabilityJournal.Log("Project", $"Save failed · {exception.Message}");
        _mainMessageDialogHost.ShowProjectSaveFailure(exception.Message);
    }

    internal Task<bool> TryResolveUnsavedChangesAsync() => TryResolvePendingPlacementDraft()
        ? _projectLifecycle.TryResolveUnsavedChangesAsync()
        : Task.FromResult(false);

    private void HandleProjectOpenFailure(Exception exception)
    {
        if (_disposed)
        {
            return;
        }

        StatusMessage = OpenVisionLanguageService.T(
            "Project.OpenFailedStatus",
            "프로젝트를 열지 못했습니다",
            "The project could not be opened");
        _runtimeObservabilityJournal.Log("Project", $"Open failed · {exception.Message}");
        ProjectOpenFailurePresenter(CreateProjectOpenFailureDetail(exception));
    }

    private static string CreateProjectOpenFailureDetail(Exception exception) => exception switch
    {
        ProjectDocumentLoadException
        {
            ErrorCode: ProjectDocumentLoadErrorCode.UnsupportedSchema,
            ProjectSchema: not null
        } loadException => string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T(
                "Project.OpenFailedUnsupportedSchemaDetail",
                "프로젝트 스키마 '{0}'은(는) 지원되지 않습니다. 지원되는 최신 스키마는 '{1}'입니다.",
                "Project schema '{0}' is not supported. The latest supported schema is '{1}'."),
            loadException.ProjectSchema,
            MachineProjectDocument.CurrentSchema),
        ProjectDocumentLoadException or JsonException or InvalidDataException => OpenVisionLanguageService.T(
            "Project.OpenFailedInvalidFileDetail",
            "파일 내용이 올바른 Machine Studio 프로젝트가 아닙니다.",
            "The file content is not a valid Machine Studio project."),
        FileNotFoundException or DirectoryNotFoundException => OpenVisionLanguageService.T(
            "Project.OpenFailedNotFoundDetail",
            "프로젝트 파일을 찾을 수 없습니다.",
            "The project file could not be found."),
        UnauthorizedAccessException => OpenVisionLanguageService.T(
            "Project.OpenFailedAccessDetail",
            "프로젝트 파일을 읽을 권한이 없습니다.",
            "The project file cannot be read with the current permissions."),
        OpenVisionLab.Machine.Recipes.RecipeCopyException { Error: OpenVisionLab.Machine.Recipes.RecipeCopyError.InvalidPackage }
            => OpenVisionLanguageService.T("RecipePackage.Invalid"),
        OpenVisionLab.Machine.Recipes.RecipeCopyException { Error: OpenVisionLab.Machine.Recipes.RecipeCopyError.ImportPackage }
            => OpenVisionLanguageService.T("RecipePackage.ImportError"),
        IOException => OpenVisionLanguageService.T(
            "Project.OpenFailedReadDetail",
            "프로젝트 파일을 읽는 동안 파일 시스템 오류가 발생했습니다.",
            "A file-system error occurred while reading the project file."),
        _ => throw new ArgumentOutOfRangeException(nameof(exception))
    };

    #endregion

    #region Scenario Runtime Coordination

    private void ApplyDesignMode(bool value)
    {
        if (!SetProperty(ref _isDesignMode, value, nameof(IsDesignMode)))
        {
            return;
        }

        _sessionParticipants.InvalidatePendingCommands();
        OnPropertyChanged(nameof(IsRunMode));
        OnPropertyChanged(nameof(IsSceneEditable));
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(ControlOwnerText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(SimulationSpeedText));
        OnPropertyChanged(nameof(SimulationEngineStateText));
        OnPropertyChanged(nameof(CurrentRunStatusText));
        RaiseActiveSimulationRunChanged();
        OnPropertyChanged(nameof(RunStateCaptionText));
        OnPropertyChanged(nameof(HasRecipeExecutionStatus));
        OnPropertyChanged(nameof(RecipeExecutionStatusText));
        OnPropertyChanged(nameof(RunStatusText));
        OnPropertyChanged(nameof(RunTargetText));
        OnPropertyChanged(nameof(RunTargetSummaryText));
        OnPropertyChanged(nameof(SceneControlText));
        OnPropertyChanged(nameof(LeftPanelHeaderText));
        OnPropertyChanged(nameof(RightPanelHeaderText));
        if (!value)
        {
            _recipeAuthoring?.ExitPlayback();
        }
        Layout.IsEditable = IsSceneEditable;
        if (_recipeAuthoring is not null) _recipeAuthoring.Connections.IsEditable = value;
        SequenceEditor.IsEditable = value;
        if (value)
        {
            SequenceEditor.ApplyRuntimeStep(null, null);
            SequenceEditor.ApplyRuntimeAlarm(null, null);
        }
        UpdateRunToolAvailability();
        if (_manualEquipment.HasSelectedManualEquipment)
        {
            RefreshManualEquipmentProjection(invalidateCommands: false);
        }
        if (_camera.HasVirtualCamera)
        {
            RefreshCameraCommissioningProjection(invalidateCommands: false);
        }
        NotifyModeDependentCommandsChanged();
        InvalidateModeCommands();
        DigitalIo.InvalidateCommands();
        FaultManager.InvalidateCommands();
        RuntimeDebugger.InvalidateCommands();
    }

    internal Task BeginDesignModeTransitionAsync(SimulationRuntimeIdentity? expectedRuntime = null)
    {
        _isModeTransitioning = true;
        _pendingDesignMode = true;
        var generation = ++_modeTransitionGeneration;
        _sessionParticipants.InvalidatePendingCommands();
        _simulationSession.RunControl.InvalidatePendingExecution();
        OnPropertyChanged(nameof(IsModeTransitioning));
        OnPropertyChanged(nameof(CanNavigateSequenceUnits));
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(ModeTransitionStatusText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(SimulationSpeedText));
        OnPropertyChanged(nameof(SimulationEngineStateText));
        OnPropertyChanged(nameof(CurrentRunStatusText));
        RaiseActiveSimulationRunChanged();
        OnPropertyChanged(nameof(RunStateCaptionText));
        OnPropertyChanged(nameof(HasRecipeExecutionStatus));
        OnPropertyChanged(nameof(RecipeExecutionStatusText));
        StatusMessage = GetModeTransitionStatusText();
        InvalidateCommands();
        return CompleteDesignModeTransitionAsync(generation, expectedRuntime);
    }

    private async Task CompleteDesignModeTransitionAsync(int generation, SimulationRuntimeIdentity? expectedRuntime)
    {
        var resetAccepted = false;
        var timedOut = false;
        Exception? failure = null;
        try
        {
            using var timeout = new CancellationTokenSource(RuntimeShutdownTimeout);
            resetAccepted = await _simulationSession.RunControl
                .ResetForDesignModeAsync(timeout.Token, expectedRuntime)
                .WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (_disposed || _simulationSession.RuntimeLoop.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            _simulationSession.RunControl.InvalidatePendingExecution();
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        if (_disposed || generation != _modeTransitionGeneration)
        {
            return;
        }

        _isModeTransitioning = false;
        OnPropertyChanged(nameof(IsModeTransitioning));
        OnPropertyChanged(nameof(CanNavigateSequenceUnits));
        OnPropertyChanged(nameof(IsDesignMode));
        OnPropertyChanged(nameof(IsRunMode));
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(ModeTransitionStatusText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(SimulationSpeedText));
        OnPropertyChanged(nameof(SimulationEngineStateText));
        OnPropertyChanged(nameof(CurrentRunStatusText));
        RaiseActiveSimulationRunChanged();
        OnPropertyChanged(nameof(RunStateCaptionText));
        OnPropertyChanged(nameof(HasRecipeExecutionStatus));
        OnPropertyChanged(nameof(RecipeExecutionStatusText));

        if (failure is not null)
        {
            StatusMessage = OpenVisionLanguageService.T(
                "Shell.EditResetTransitionFailed",
                "설계 모드 전환 실패: 실행 종료·초기화 중 오류가 발생했습니다.",
                "Design mode transition failed: the reset operation raised an error.");
            _runtimeObservabilityJournal.Log(
                "Simulation",
                $"Design mode transition failed · {failure.GetType().Name}: {failure.Message}");
            InvalidateCommands();
            return;
        }

        if (!resetAccepted)
        {
            StatusMessage = timedOut
                ? OpenVisionLanguageService.T(
                    "Shell.EditResetTransitionTimeout",
                    "설계 모드 전환 실패: 시뮬레이션 종료·초기화 시간이 초과되었습니다.",
                    "Design mode transition failed: simulation reset timed out.")
                : OpenVisionLanguageService.T(
                    "Shell.EditResetTransitionRejected",
                    "설계 모드 전환 실패: 시뮬레이션 종료·초기화가 거부되었습니다.",
                    "Design mode transition failed: simulation reset was rejected.");
            InvalidateCommands();
            return;
        }

        if (_pendingDesignMode)
        {
            ApplyDesignMode(true);
            StatusMessage = OpenVisionLanguageService.T(
                "Shell.EditResetTransitionCompleted",
                "실행을 끝내고 초기화했습니다. 설정을 수정한 뒤 새로 실행하세요.",
                "The run ended and was reset. Edit the settings before starting a new test.");
        }
        else
        {
            StatusMessage = OpenVisionLanguageService.T(
                "Shell.EditResetTransitionCanceled",
                "설계 모드 요청이 취소되었습니다. 실행은 종료·초기화된 상태입니다.",
                "The Design mode request was canceled. The run has ended and was reset.");
            InvalidateCommands();
        }
    }

    private string GetModeTransitionStatusText() => _pendingDesignMode
        ? OpenVisionLanguageService.T(
            "Shell.EditResetTransitionPending",
            "실행 종료·초기화 후 편집으로 전환 중",
            "Ending and resetting the run before editing")
        : OpenVisionLanguageService.T(
            "Shell.EditResetTransitionRunRequested",
            "설계 모드 요청이 취소되었습니다. 실행 종료·초기화를 완료하는 중입니다.",
            "Design mode request canceled; completing the run reset");

    #endregion

    #region Selection Synchronization And Sequence Presentation

    private void OnProjectTreeSelectionPresentationChanged(bool isAxisSelection)
    {
        if (_disposed)
        {
            return;
        }

        OnPropertyChanged(nameof(SelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionNameText));
        if (ProjectTree.SelectedNode?.Kind == TreeNodeKind.Unit)
        {
            Navigation.IsInspectorOpen = false;
        }
        if (isAxisSelection)
        {
            ApplyMonitorSnapshot(SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot);
            return;
        }

        NotifyManualCommissioningChanged(invalidateCommands: false);
        NotifyAxisCommissioningChanged(invalidateCommands: false);
        OnPropertyChanged(nameof(SelectedEquipmentStatus));
        InvalidateCommands();
    }

    private void OnLayoutSelectionPresentationChanged()
    {
        if (_disposed)
        {
            return;
        }

        // 시안 133: 장치 1개 선택은 왼쪽 목록 인라인 폼이 맡고 오른쪽 장치 라이브러리는 그대로 둔다(속성 패널은 명시 명령으로만 연다).
        OnPropertyChanged(nameof(ProjectRevisionText));
        OnPropertyChanged(nameof(EquipmentFooterStatusText));
        OnPropertyChanged(nameof(SelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionNameText));
        OnPropertyChanged(nameof(HasSelectedEquipment));
        OnPropertyChanged(nameof(SelectedEquipmentStatus));
        OnPropertyChanged(nameof(BulkMoveTitleText));
        if (Layout.SelectionCount != 1)
        {
            IsEquipmentSinglePartCheckOpen = false;
        }
        RaiseCanExecuteChanged(_openBulkMoveEditorCommand);
        RaiseCanExecuteChanged(_applyBulkMoveCommand);
        RaiseCanExecuteChanged(_openEquipmentCameraSettingsCommand);
        RaiseCanExecuteChanged(_openEquipmentPropertiesCommand);
        RaiseCanExecuteChanged(_openEquipmentDriveTabCommand);
        RaiseCanExecuteChanged(_openEquipmentSinglePartCheckCommand);
        RaiseCanExecuteChanged(_openEquipmentSequenceReferencesCommand);
        RefreshManualEquipmentProjection(SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot);
        RefreshCameraCommissioningProjection();
        NotifyManualCommissioningChanged(invalidateCommands: false);
        NotifyAxisCommissioningChanged(invalidateCommands: false);
        InvalidateCommands();
    }

    private void OnSelectionSynchronizationPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (args.PropertyName == nameof(ProjectSelectionSynchronizationWorkflow.AxisDriveTuningEditor))
        {
            OnPropertyChanged(nameof(AxisDriveTuningEditor));
            OnPropertyChanged(nameof(HasSelectedAxisDefinition));
        }
        else if (args.PropertyName == nameof(ProjectSelectionSynchronizationWorkflow.AnalogIoAuthoring))
        {
            OnPropertyChanged(nameof(AnalogIoAuthoring));
            OnPropertyChanged(nameof(HasSelectedAnalogChannel));
        }
    }

    private void OnLayoutDefinitionChanged()
    {
        if (_disposed)
        {
            return;
        }

        _recipeAuthoring?.ExitPlayback();
        _recipeAuthoring?.Connections.Load(CurrentProject, Layout.SelectedItem?.Id);
        // 좌표만 바뀌면 대상 목록은 그대로다. 자동 생성으로 바뀐 시퀀스는 이미 RefreshDefinitionPresentation에서 읽었다.
        if (Layout.IsPositionChange && !SequenceEditor.HasPendingStepDraft)
            SequenceEditor.RefreshAfterPlacementMove();
        else
            SequenceEditor.RefreshAuthoringTargets();
        Properties.Show(Layout.SelectedItem?.Component);
        OnPropertyChanged(nameof(SelectedEquipmentStatus));
        RefreshManualEquipmentProjection();
        RefreshCameraCommissioningProjection();
        StatusMessage = OpenVisionLanguageService.T("Shell.Status.LayoutChanged");
        Lessons?.LayoutApplied();
    }

    private void OnAxisDefinitionChanged()
    {
        if (_disposed)
        {
            return;
        }

        _recipeAuthoring?.ExitPlayback();
        MarkProjectChanged();
        UpdateRunToolAvailability();
        Properties.Show(AxisDriveTuningEditor is null
            ? null
            : CurrentProject.Axes.FirstOrDefault(axis =>
                string.Equals(axis.Id, AxisDriveTuningEditor.Id, StringComparison.Ordinal)));
        NotifyAxisCommissioningChanged(invalidateCommands: false);
        _sessionParticipants.NotifyDefinitionChanged(SceneSnapshots.Latest ?? _simulationSession.Engine.CurrentSnapshot);
        StatusMessage = OpenVisionLanguageService.T("Shell.Status.AxisTuningChanged");
        InvalidateCommands();
    }

    private void OnAnalogChannelDefinitionChanged()
    {
        if (_disposed)
        {
            return;
        }

        _recipeAuthoring?.ExitPlayback();
        MarkProjectChanged();
        UpdateRunToolAvailability();
        Properties.ShowNode(ProjectTree.SelectedNode);
        StatusMessage = OpenVisionLanguageService.T(
            "Io.AnalogAuthoringChangedStatus",
            "아날로그 InitialValue가 변경되었습니다. Simulation ON 전에 저장하세요.",
            "Analog InitialValue changed. Save before turning Simulation ON.");
        InvalidateCommands();
    }

    private void OnSequenceEditorPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_disposed && args.PropertyName is nameof(SequenceEditorViewModel.SelectedSequence) or nameof(SequenceEditorViewModel.SelectedStep)
            or nameof(SequenceEditorViewModel.PlayheadStepId) or nameof(SequenceEditorViewModel.CurrentRuntimeStepName)
            or nameof(SequenceEditorViewModel.ShowAllSceneNames))
            OnPropertyChanged(nameof(SequenceSceneLabels));
        if (!_disposed && args.PropertyName == nameof(SequenceEditorViewModel.SelectedSequence)) DockSequence.Refresh(SequenceEditor.SelectedSequence, SequenceEditor.Steps);
        if (!_disposed && args.PropertyName == nameof(SequenceEditorViewModel.SelectedStep)) DockSequence.SelectedStepId = SequenceEditor.SelectedStep?.Id;
        if (_disposed || _isApplyingProject) return;
        if (args.PropertyName is nameof(SequenceEditorViewModel.SelectedSequence) or nameof(SequenceEditorViewModel.SelectedStep)
            or nameof(SequenceEditorViewModel.HasPendingStepDraft)) OnPropertyChanged(nameof(CanReturnToTeachingReview));
        if (args.PropertyName is nameof(SequenceEditorViewModel.SelectedSequence) or nameof(SequenceEditorViewModel.SelectedStep)
            or nameof(SequenceEditorViewModel.SelectedStepDraft) or nameof(SequenceEditorViewModel.IsStepDraftEditable)
            or nameof(SequenceEditorViewModel.HasPendingStepDraft)) RaiseCanExecuteChanged(_openStepAxisSettingsCommand);
        if (args.PropertyName == nameof(SequenceEditorViewModel.SelectedSequence))
        {
            OnPropertyChanged(nameof(SelectedSequenceNavigationKey));
            RaiseSequenceCardsChanged();
            _layoutAuthoring?.InvalidateCommands();
        }
        if (args.PropertyName is nameof(SequenceEditorViewModel.SelectedSequence) or nameof(SequenceEditorViewModel.SelectedStep)) OnPropertyChanged(nameof(SelectedCaptureWorkStep));
        if (args.PropertyName == nameof(SequenceEditorViewModel.IsStepTestBusy))
        {
            OnPropertyChanged(nameof(CanNavigateSequenceUnits));
            RunHistory?.InvalidateCommands();
        }
        // 시안 v24(10 · 12차, 사용자 "STEP 누른다고 무조건 옆에 수정이 뜨는 게 아니라 수정 아이콘을 누르면 뜨게"):
        // 스텝을 골라도 속성 열을 열지 않는다. 고친 값은 연필 단추 · 더블클릭으로 여는 편집 칸에서 고친다.
        if (args.PropertyName == nameof(SequenceEditorViewModel.SelectedStep) && Navigation.IsSequenceWorkspace && SequenceEditor.HasSelectedStep)
            _selectionSynchronization.SelectSequenceStepTarget();
    }

    private void SelectSequenceNavigationItem(string? key, bool refreshUnitScope = false)
    {
        if (key is null || (!refreshUnitScope && key == SelectedSequenceNavigationKey)) return;
        var item = SequenceNavigationItems.FirstOrDefault(candidate => candidate.Key == key);
        if (item is null || !CanNavigateSequenceUnits || !Navigation.IsSequenceWorkspace || !TryResolvePendingPlacementDraft())
        {
            OnPropertyChanged(nameof(SelectedSequenceNavigationKey));
            return;
        }

        var sequence = CurrentProject.Sequences.FirstOrDefault(candidate => candidate.Id == item.SequenceId);
        _selectionSynchronization.ClearSelection();
        if (item.UnitId is { } unitId)
        {
            Layout.ShowUnit(unitId);
            Properties.Show(CurrentProject.Stations.SelectMany(station => station.Units).First(unit => unit.Id == unitId));
        }
        else
        {
            Layout.ShowOverview();
            Properties.Show(sequence);
        }
        SequenceEditor.SelectedSequence = sequence;
        Navigation.IsInspectorOpen = true;
        IsBulkMoveEditorOpen = false;
        OnPropertyChanged(nameof(SelectedSequenceNavigationKey));
        OnPropertyChanged(nameof(SelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionStatusText));
        OnPropertyChanged(nameof(EquipmentSelectionNameText));
    }

    private void OnSequenceDefinitionChanged(
        object? sender,
        SequenceEditorChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        _recipeAuthoring?.ExitPlayback();
        MarkProjectChanged();
        UpdateRunToolAvailability();
        SequenceEditor.RefreshGenerationState(); // 스텝을 고치면 칩이 "자동 생성 켜짐 · 고친 값 유지"로 바뀐다.
        DockSequence.Refresh(SequenceEditor.SelectedSequence, SequenceEditor.Steps);
        if (args.StructureChanged)
        {
            ProjectTree.LoadProject(CurrentProject);
        }
        _recipeAuthoring?.Connections.RefreshDefinitionPreservingProcessBlockPlan(Layout.SelectedItem?.Id);
        Layout.RefreshSequenceReferences();
        Camera.NotifyPresentationChanged();
        OnPropertyChanged(nameof(SequenceNavigationItems)); OnPropertyChanged(nameof(SequencePipelineBadgeText)); RaiseSequenceCardsChanged();
        OnPropertyChanged(nameof(SelectedSequenceNavigationKey));
        RuntimeDebugger.LoadProject(CurrentProject, resetSession: false);

        if (!_isApplyingProject && Navigation.IsSequenceWorkspace) _selectionSynchronization.SelectSequenceStepTarget();
        StatusMessage = OpenVisionLanguageService.T("Shell.Status.SequenceChanged");
        OnPropertyChanged(nameof(RunTargetText));
        OnPropertyChanged(nameof(RunTargetSummaryText));
        OnPropertyChanged(nameof(HasEmbeddedSequence));
        OnPropertyChanged(nameof(CurrentSequenceName));
        OnPropertyChanged(nameof(CurrentSequenceStepText));
        InvalidateCommands();
    }

    private string ResolveSequenceName(string? sequenceId)
    {
        if (sequenceId is null)
        {
            return HasEmbeddedSequence
                ? LocalizeSequenceName(CurrentProject.Sequences[0])
                : OpenVisionLanguageService.T(
                    "Shell.NoSequenceConfigured",
                    "시퀀스가 설정되지 않았습니다",
                    "No sequence configured");
        }

        var sequence = CurrentProject.Sequences.FirstOrDefault(item => item.Id == sequenceId);
        return sequence is null ? sequenceId : LocalizeSequenceName(sequence);
    }

    private string ResolveStepName(string? sequenceId, string? stepId)
    {
        if (stepId is null)
        {
        return RuntimeProjection.CurrentSequence?.Status == SequenceExecutionStatus.Completed
                ? OpenVisionLanguageService.T("Sequence.Complete", "완료", "Complete")
                : OpenVisionLanguageService.T("Shell.Unavailable");
        }

        var sequence = CurrentProject.Sequences.FirstOrDefault(item => item.Id == sequenceId);
        var step = sequence?.Steps.FirstOrDefault(item => item.Id == stepId);
        return step is null || sequence is null
            ? stepId
            : OpenVisionLanguageService.TUserText(
                "sequence",
                $"{sequence.Id}.step.{step.Id}.name",
                step.Name);
    }

    private static string LocalizeSequenceName(SequenceDefinition sequence) =>
        OpenVisionLanguageService.TUserText("sequence", $"{sequence.Id}.name", sequence.Name);

    #endregion

    #region Integration Context

    private void RefreshIntegrationContext() => InspectionLink?.Refresh(Extensibility.StudioInspectionRefresh.Source);

    #endregion

    #region Integration And Camera

    private ManualCameraTriggerRequestInput CreateManualCameraTriggerRequestInput()
    {
        var cameraDefinition = CurrentCameraDefinition?.Camera;
        var sourceDefinition = cameraDefinition?.SingleImageSource;
        return new(
            CanTriggerCamera,
            _projectLifecycle.SessionId,
            _projectLifecycle.Revision,
            CurrentProject.Id,
            CurrentProject.Name,
            CurrentProjectPath,
            _projectLifecycle.SerializeForEvidence(),
            BuildIdentity.Current,
            SimulationFixedStep,
            _simulationSession.Engine.CurrentSnapshot,
            RuntimeProjection.CurrentCamera,
            _camera.SelectedCameraRecipe,
            cameraDefinition,
            sourceDefinition,
            CurrentProject.Simulation.Seed,
            WaitsForExternalInspection);
    }

    #endregion

    #region Axis Commissioning

    private bool CanNavigateRuntimeError(object? parameter) => !_disposed && !IsRunning && !IsModeTransitioning
        && parameter is RuntimeSequenceErrorLocation location && location.ProjectId == CurrentProject.Id
        && CurrentProject.Sequences.Any(sequence => sequence.Id == location.Error.SequenceId
            && (location.Error.StepId is null || sequence.Steps.Any(step => step.Id == location.Error.StepId)));

    private ICommand? _openStopTarget;
    public ICommand OpenStopTargetCommand => _openStopTarget ??= CreateRelayCommand(parameter =>
    {
        if (RuntimeDebugger.LastSequenceError is not { } location || !CanNavigateRuntimeError(location) ||
            Layout.AlarmDeviceId is not { } id ||
            SceneFlowReview.FaultDevice(CurrentProject, Layout.Definition, location.Error.SequenceId, location.Error.StepId) != id)
            return;
        if (parameter is "device")
        {
            if (NavigateVerificationDevice(id) && OpenEquipmentPropertiesCommand.CanExecute(null))
            {
                OpenEquipmentPropertiesCommand.Execute(null);
                CheckDeviceLocationRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        else TryNavigateRuntimeError(location, fromCurrentAlarmBand: true);
    }, _ => Layout.AlarmDeviceId is not null && CanNavigateRuntimeError(RuntimeDebugger.LastSequenceError));

    private void NavigateRuntimeError(object? parameter) => TryNavigateRuntimeError(parameter);

    private bool TryNavigateRuntimeError(object? parameter, bool fromCurrentAlarmBand = false)
    {
        if (!CanNavigateRuntimeError(parameter) || parameter is not RuntimeSequenceErrorLocation location
            || !TryResolvePendingPlacementDraft() || !CanNavigateRuntimeError(location)) return false;
        if (fromCurrentAlarmBand && !IsDesignMode && CanEditCurrentTerminalSensorFault(location)
            && CurrentTerminalSensorTimeoutFix(location.Error) is not null
            && FindSensorWaitTimeoutStep(location.Error) is { } wait
            && _simulationSession.Engine is ISimulationRunRecordSource { LastTerminalRun: { } terminal })
        {
            _terminalSensorFaultEdit = new(CurrentProject, _projectLifecycle.Revision, location.Error, terminal.RunId,
                terminal.RuntimeGeneration, wait.TargetId, wait.TimeoutMs);
            ApplyDesignMode(true);
        }
        var part = string.IsNullOrEmpty(location.TargetId) ? null : Layout.Items.FirstOrDefault(item =>
            item.Id == location.TargetId || item.BehaviorBindingId == location.TargetId);
        if (part is not null)
        {
            _selectionSynchronization.ClearSelection();
            if (string.IsNullOrEmpty(part.UnitId)) Layout.ShowOverview();
            else Layout.ShowUnit(part.UnitId);
            Layout.Select(part.Id);
        }
        Navigation.SelectSimulationTab(1);
        SequenceEditor.SelectSequence(location.Error.SequenceId);
        if (location.Error.StepId is not null) SequenceEditor.SelectStep(location.Error.SequenceId, location.Error.StepId);
        else SequenceEditor.SelectedStep = null;
        Navigation.IsInspectorOpen = true;
        StatusMessage = location.DisplayText;
        return true;
    }

    private bool CanEditCurrentTerminalSensorFault(RuntimeSequenceErrorLocation location) =>
        !_disposed && !_sessionCloseRequested && !_isApplyingProject && !_runtimeDefinitionDirty && !IsRunning && !IsModeTransitioning
        && !IsValidationBusy && !IsBatchRunning && !IsConditionBatchRunning && !IsDryRunPlaybackActive
        && !_manualEquipment.IsManualControlAdmissionLocked && !Navigation.IsModalOverlayOpen && !_simulationSession.RunControl.IsBusy
        && RuntimeDebugger.LastSequenceError == location && IsSensorWaitTimeout(location.Error)
        && _simulationSession.RunControl.TryGetCurrentTerminalAutomaticFault(location.Error, out var snapshot)
        && snapshot.ProjectId == CurrentProject.Id && snapshot.RunMode == SimulationRunMode.Paused;

    private RunCheckFix? CurrentTerminalSensorTimeoutFix(SequenceExecutionError error) =>
        RunAlarmItemBuilder.FromExecutionError(CurrentProject, error).Fixes.FirstOrDefault(fix => fix.Code == "SetTimeout"
            && fix.Target.SequenceId == error.SequenceId && fix.Target.Id == error.StepId && fix.Target.Field == "TimeoutMs");

    internal bool TryApplyCurrentAlarmFix(RunCheckFix fix)
    {
        if (fix.Code != "SetTimeout" || _terminalSensorFaultEdit is not { } grant
            || fix.Target.SequenceId != grant.Error.SequenceId || fix.Target.Id != grant.Error.StepId) return TryApplyRunCheckFix(fix);

        if (!ReferenceEquals(CurrentProject, grant.Project) || grant.Revision != _projectLifecycle.Revision
            || RuntimeDebugger.LastSequenceError is not { } location || location.Error != grant.Error || !CanEditCurrentTerminalSensorFault(location)
            || _simulationSession.Engine is not ISimulationRunRecordSource { LastTerminalRun: { } terminal }
            || terminal.RunId != grant.RunId || terminal.RuntimeGeneration != grant.Generation
            || FindSensorWaitTimeoutStep(grant.Error) is not { } wait || wait.TargetId != grant.TargetId || wait.TimeoutMs != grant.TimeoutMs
            || CurrentTerminalSensorTimeoutFix(grant.Error) is not { } current || current.Target != fix.Target || current.Value != fix.Value) return false;

        if (!TryApplyRunCheckFix(fix)) return false;
        _terminalSensorFaultEdit = null;
        return true;
    }

    #endregion

    #region Runtime Workspace

    private void OnSimulationWorkspacePropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName == nameof(SimulationWorkspaceViewModel.ScheduledFaultKind))
        {
            OnPropertyChanged(nameof(ScheduledFaultTargets));
            SimulationWorkspace.EnsureScheduledFaultTarget(
                ScheduledFaultTargets.Select(target => target.Id));
        }
        if (!_isApplyingProject && !_runtimeProjectionCoordinator.IsApplyingProjection && e.PropertyName is
            nameof(SimulationWorkspaceViewModel.SelectedScenarioProfile) or
            nameof(SimulationWorkspaceViewModel.ScenarioSeed) or
            nameof(SimulationWorkspaceViewModel.ScenarioDurationCycles) or
            nameof(SimulationWorkspaceViewModel.ScenarioTargetId) or
            nameof(SimulationWorkspaceViewModel.BatchRepetitionCount) or
            nameof(SimulationWorkspaceViewModel.IsScheduledFaultEnabled) or
            nameof(SimulationWorkspaceViewModel.ScheduledFaultKind) or
            nameof(SimulationWorkspaceViewModel.ScheduledFaultTargetId) or
            nameof(SimulationWorkspaceViewModel.ScheduledFaultForcedValue) or
            nameof(SimulationWorkspaceViewModel.ScheduledFaultInjectTick) or
            nameof(SimulationWorkspaceViewModel.ScheduledFaultHoldTicks) or
            nameof(SimulationWorkspaceViewModel.RestartSequenceAfterFault) or
            nameof(SimulationWorkspaceViewModel.RecoverySequenceId) or
            nameof(SimulationWorkspaceViewModel.RequireAutomaticCycleCompleted) or
            nameof(SimulationWorkspaceViewModel.MinimumCompletedCycles) or
            nameof(SimulationWorkspaceViewModel.RequireNoActiveFaults) or
            nameof(SimulationWorkspaceViewModel.RequireFinalEquipmentState) or
            nameof(SimulationWorkspaceViewModel.FinalEquipmentTargetId) or
            nameof(SimulationWorkspaceViewModel.FinalEquipmentExpectedState))
        {
            SimulationWorkspace.SaveProjectScenario(CurrentProject.Simulation);
            MarkProjectChanged(requiresRuntimeRebuild: false);
        }
        _runEvidence?.Refresh();
        InvalidateCommands();
    }

    #endregion

    #region Sequence Review

    private void OnProcessPlanReviewPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (args.PropertyName == nameof(IProcessPlanReview.HasReturnContext))
        {
            OnPropertyChanged(nameof(HasProcessPlanReturnContext));
        }
        else if (args.PropertyName == nameof(IProcessPlanReview.ReturnStepId))
        {
            OnPropertyChanged(nameof(ProcessPlanReturnStepId));
        }
        else if (args.PropertyName == nameof(IProcessPlanReview.ReviewPositionText))
        {
            OnPropertyChanged(nameof(ProcessPlanReviewPositionText));
        }
    }

    #endregion

    #region Recipe Connection Authoring

    private void OnDryRunPlaybackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        OnPropertyChanged(nameof(IsDryRunPlaybackActive));
        OnPropertyChanged(nameof(AreSimulationObservationsCurrent));
        OnPropertyChanged(nameof(SimulationObservationUnavailableText));
        RaiseCanExecuteChanged(_openSimulationObservationStepCommand);
        OnPropertyChanged(nameof(IsSceneEditable));
        OnPropertyChanged(nameof(SceneSnapshotSource));
        EquipmentMaterialFlow.Update(CurrentProject, Layout.Items, PresentationSnapshot, SceneProductRunNumber);
        RefreshManualEquipmentProjection();
        RefreshCameraCommissioningProjection();
        OnPropertyChanged(nameof(SelectedEquipmentStatus));
        if (e.PropertyName is nameof(IDryRunPlayback.IsActive)
            or "CurrentStep")
        {
            InvalidateCommands();
        }
    }

    #endregion

    #region Commissioning Presentation

    // 축 시운전 화면은 시운전 모듈이 그린다(1-c1). 셸은 고른 것 · 실행 상태가 바뀌었다고 창구로 알리기만 한다.
    private void NotifyAxisCommissioningChanged(
        bool invalidateCommands = true,
        bool modeOnly = false)
    {
        _studioHost?.RaiseRuntimeProjectionChanged();
        if (invalidateCommands)
        {
            InvalidateCommands();
        }
    }

    private void OnSessionParticipantChanged(bool invalidateCommands)
    {
        if (_disposed)
        {
            return;
        }

        // 검증은 시작할 때의 레시피로 돈다. 끝날 때까지 편집을 막아 결과가 지금 레시피와 어긋나지 않게 한다.
        if (_sessionParticipantsBusyShown != _sessionParticipants.IsBusy)
        {
            _sessionParticipantsBusyShown = _sessionParticipants.IsBusy;
            OnPropertyChanged(nameof(IsSceneEditable));
            Layout.IsEditable = IsSceneEditable;
            if (_recipeAuthoring is not null) _recipeAuthoring.Connections.IsEditable = IsSceneEditable;
            SequenceEditor.IsEditable = IsSceneEditable;
        }

        OnPropertyChanged(nameof(IsScenarioConfigurationEnabled));
        _runEvidence?.Refresh();
        NotifyAxisCommissioningChanged(invalidateCommands: false);
        if (invalidateCommands)
        {
            InvalidateCommands();
        }
    }

    private void NotifyCameraCommissioningChanged(bool invalidateCommands = true)
    {
        _camera.RefreshProjection(invalidateCommands: false);
        _runEvidence?.Refresh();
        RefreshIntegrationContext();
        if (invalidateCommands)
        {
            InvalidateCommands();
        }
    }

    private void NotifyManualCommissioningChanged(bool invalidateCommands = true)
    {
        RefreshManualEquipmentProjection(invalidateCommands: false);
        OnPropertyChanged(nameof(HasSelectedAxisStage));
        OnPropertyChanged(nameof(HasSelectedManualEquipment));
        OnPropertyChanged(nameof(ShowNoInspectorManualCommand));
        OnPropertyChanged(nameof(CanStartManualEquipmentControl));
        if (invalidateCommands)
        {
            InvalidateCommands();
        }
    }

    #endregion

    #region Command Availability Presentation

    private void NotifyModeDependentCommandsChanged()
    {
        Navigation.InvalidateCommands();
        if (HasSelectedAxisDefinition || HasSelectedAxisStage)
        {
            NotifyAxisCommissioningChanged(invalidateCommands: false, modeOnly: true);
        }
        _runEvidence?.Refresh();
    }

    internal void UpdateRunToolAvailability()
    {
        var isEnabled = IsRunMode && !_isApplyingProject && !_runtimeDefinitionDirty;
        DigitalIo.SetEnabled(isEnabled, invalidateCommands: false);
        // 설비 이상은 실행 전(편집 모드 포함)에도 켜지고 실행 중(IsRunning)에만 잠긴다. 일시정지는 IsRunning=false라 막지 않는다.
        FaultManager.SetLive(isEnabled);
        FaultManager.SetEnabled(!IsRunning && !_isApplyingProject, invalidateCommands: false);
        RuntimeDebugger.SetEnabled(isEnabled, invalidateCommands: false);
        RaiseCanExecuteChanged(_openRuntimeDebuggerCommand);
    }

    #endregion

    #region Virtual Camera Workflow

    private static bool IsUnitDevice(LayoutItem item, string unitId) => item.Component is not null && item.Component.Kind != LayoutComponentKind.Workpiece && item.UnitId == unitId;

    /// <summary>시퀀스 3D 장면(보일 때만)에서 유닛 장치들을 고르고 SequenceUnitFocusRequested로 뷰에 가운데 맞추기를 요청한다. 장면이 꺼져 있으면 화면을 바꾸지 않는다.</summary>
    public event EventHandler? SequenceUnitFocusRequested;

    private void FocusSequenceUnitDevices(SequenceUnitNavigationItem? item)
    {
        if (item?.UnitId is not { } unitId || !Navigation.IsSequenceWorkspace || !SequenceEditor.IsProcessSceneVisible) return;
        SelectSequenceNavigationItem(item.Key);
        if (SelectedSequenceNavigationKey != item.Key) return;
        var ids = Layout.Items.Where(device => IsUnitDevice(device, unitId)).Select(device => device.Id).ToArray();
        if (ids.Length == 0) return;
        Layout.SelectMany(ids);
        SequenceUnitFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    // 장치 × 스텝 표의 번호 버튼: 유닛의 첫 시퀀스에서 번호(1부터) 위치의 스텝을 시퀀스 편집 작업대에서 선택(DeviceStepMatrixBuilder와 같은 시퀀스 규칙).
    private void SelectDeviceStepMatrixStep(string unitId, int stepNumber)
    {
        var sequence = CurrentProject.Sequences.FirstOrDefault(s => s.UnitId == unitId);
        if (sequence is null || stepNumber < 1 || stepNumber > sequence.Steps.Count) return;
        NavigateVerificationStep(sequence.Id, sequence.Steps[stepNumber - 1].Id);
    }

    private (string SequenceId, string StepId)? FindRecordedRunFault(MachineRunRecord record)
    {
        if (!CanNavigateSequenceUnits || record.Outcome != "Faulted" || record.RecipeId != CurrentProject.Id
            || !CanEditExecutionConditions || IsValidationBusy || HasPendingPropertyInput || SequenceEditor.HasPendingStepDraft
            || RunHistory.HasUnfinishedChange || string.IsNullOrWhiteSpace(record.FaultSequenceId)
            || string.IsNullOrWhiteSpace(record.FaultStepId)) return null;

        var current = (_simulationSession.Engine as ISimulationRunRecordSource)?.LastTerminalRun;
        if (current?.RunId != record.Id && (record.ProjectPath is not { Length: > 0 }
            || !string.Equals(record.ProjectPath, CurrentProjectPath, StringComparison.OrdinalIgnoreCase))) return null;

        // A regenerated sequence can reuse a step ID for a different operation or device.
        (string? Unit, SequenceStepAction Action, string Target)? Identity(MachineProjectDocument project)
        {
            if (project.Sequences.Where(s => s.Id == record.FaultSequenceId).Take(2).ToArray() is not [var sequence]
                || sequence.Steps.Where(s => s.Id == record.FaultStepId).Take(2).ToArray() is not [var step])
                return null;
            if (step.Action is SequenceStepAction.WaitSignal or SequenceStepAction.SetSignal
                && project.Channels.Count(channel => channel.Id == step.TargetId) != 1) return null;
            return (sequence.UnitId, step.Action, step.TargetId);
        }

        return ProcessGoalDisplay.RecordedRecipe(record) is { } saved && saved.Id == record.RecipeId
            && Identity(saved) is { } expected && Identity(CurrentProject) == expected
            ? (record.FaultSequenceId, record.FaultStepId) : null;
    }

    // 실행 중 편집을 막을 때 띄우는 안내. 설정의 "실행 중 편집 안내"가 꺼져 있으면 막기만 하고 안내는 띄우지 않는다.
    private void ShowEditLockedHint()
    {
        if (Settings.ConfirmEditWhileRun) ShowToast(OpenVisionLanguageService.T("Shell.EditLockedToast"));
    }

    private void OnVerificationCasesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IVerificationCases.TotalCount)) OnPropertyChanged(nameof(SimulationSummaryValidationCountText));
        if (e.PropertyName is nameof(IVerificationCases.TotalCount) or nameof(IVerificationCases.PassedCount) or nameof(IVerificationCases.HasRunCase)) OnPropertyChanged(nameof(SimulationSummaryValidationStateText));
        if (e.PropertyName == nameof(IVerificationCases.AttentionCount)) { OnPropertyChanged(nameof(VerificationAttentionText)); OnPropertyChanged(nameof(HasVerificationAttention)); RaiseCanExecuteChanged(_openVerificationAttentionCommand); }
    }

    internal bool CanApplyVerificationRepair => !_disposed && !_sessionCloseRequested && IsSceneEditable && !IsEditLockedByRun
        && !IsModeTransitioning && !_isApplyingProject && !IsBatchRunning && !IsValidationBusy
        && !HasPendingPropertyInput && !SequenceEditor.HasPendingStepDraft;

    internal string? LastInspectionWaitCameraId => RunHistory?.Runs.FirstOrDefault()?.Record.InspectionWaits?.FirstOrDefault()
        is { End: RunInspectionWaitEnd.UserStop or RunInspectionWaitEnd.Limit } wait ? wait.CameraId : null;

    // [타이밍 차트에서 보기]: 그 TC의 기록을 선택(실패 시각에 시간 커서)한 뒤 도크를 연다. 기록이 없으면 아무것도 바꾸지 않는다.
    internal void ShowVerificationTimingChart(string caseId)
    {
        if (_disposed || TimingChart?.SelectRecord(caseId) != true) return;
        ShowTimingChartDock();
    }

    // 하단 도크를 타이밍 차트 탭으로 바꾼다. 이미 그 탭이 펼쳐져 있으면 탭 명령이 접어 버리므로 누르지 않는다.
    private void ShowTimingChartDock()
    {
        if (_disposed) return;
        var navigation = Navigation;
        if (navigation.IsEvidenceExpanded && navigation.IsEquipmentTimingChartTabActive) return;
        navigation.SelectEquipmentEvidenceTabCommand.Execute(ShellNavigationViewModel.TimingChartEquipmentEvidenceTabIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private readonly IdPreviewHost _idPreviewHost;

    // ID 미리보기의 "쓰는 곳" 항목: 스텝은 기존 스텝 이동을 그대로 쓰고, 검증 항목은 검증 작업대를 열어 그 항목을 선택한다.
    private void OpenIdPreviewEntry(IdPreviewEntry entry)
    {
        if (_disposed) return;
        if (entry.Kind == IdPreviewEntryKind.Step)
        {
            if (entry.SequenceId is not null) NavigateVerificationStep(entry.SequenceId, entry.Id);
            return;
        }
        if (VerificationCases?.PreviewCases().Any(candidate => candidate.Id == entry.Id) != true || !Navigation.OpenManualCommissioningCommand.CanExecute(null) || !TryResolvePendingPlacementDraft()) return;
        Navigation.OpenManualCommissioningCommand.Execute(null);
        VerificationCases.SelectCase(entry.Id);
    }

    private void OpenVerificationAttention()
    {
        if (_disposed || VerificationCases is not { HasAttentionCase: true } cases || !TryResolvePendingPlacementDraft()) return;
        Navigation.OpenSimulationConditions(ShellNavigationViewModel.SimulationVerificationCasesTab);
        if (!Navigation.IsSimulationOverviewWorkspace) return;
        cases.SelectFirstAttention();
    }

    // 검증 항목 [원인 수정 →]: 2단계 시퀀스 편집 작업대에서 스텝 선택(NavigateRuntimeError와 같은 전환).
    internal bool NavigateVerificationStep(string sequenceId, string stepId)
    {
        if (_disposed || !CurrentProject.Sequences.Any(sequence => sequence.Id == sequenceId && sequence.Steps.Any(step => step.Id == stepId))
            || !TryResolvePendingPlacementDraft()) return false;
        Navigation.SelectSimulationTab(1);
        SequenceEditor.SelectStep(sequenceId, stepId);
        Navigation.IsInspectorOpen = true;
        return true;
    }

    // 검증 실패 원인 카드의 [OFF 대기 추가…]: 앞 스텝으로 이동한 뒤 기존 "여기에 스텝 추가" 창(RequestStepInsertForTargetCommand)을 연다.
    // 앞 스텝의 대상 신호가 그 센서라 창에는 센서 장치가 미리 골라진다. 문서는 사용자가 창에서 동작을 눌러 적용할 때만 바뀐다(기존 삽입 경로의 실행 취소).
    // 시퀀스 작업대가 막 나타나는 중이면 창 구독이 아직 없을 수 있어 레이아웃이 끝난 뒤 요청한다.
    internal bool OpenVerificationOffWaitInsert(string sequenceId, string anchorStepId)
    {
        if (!NavigateVerificationStep(sequenceId, anchorStepId)) return false;
        void Request()
        {
            if (_disposed || SequenceEditor.SelectedStep is not { } anchor || anchor.Id != anchorStepId) return;
            if (SequenceEditor.RequestStepInsertForTargetCommand.CanExecute(anchor))
                SequenceEditor.RequestStepInsertForTargetCommand.Execute(anchor);
        }
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, Request);
        else
            Request();
        return true;
    }

    internal event EventHandler? CheckDeviceLocationRequested;

    internal bool NavigateVerificationDevice(string targetId) => NavigateVerificationDevice(targetId, locate: false);

    private bool NavigateVerificationDevice(string targetId, bool locate)
    {
        if (_disposed || string.IsNullOrWhiteSpace(targetId)) return false;
        if (locate && (!IsSceneEditable || IsEditLockedByRun || IsModeTransitioning || _isApplyingProject
            || IsStationUnitEditorOpen || IsBulkMoveEditorOpen || IsEquipmentSlotsPanelOpen)) return false;
        if (Layout.Items.Where(item => item.Id == targetId || item.BehaviorBindingId == targetId).Take(2).ToArray() is not [var part]
            || string.IsNullOrWhiteSpace(part.Id) || (locate && !HasUniqueCheckComponent(CurrentProject, targetId))
            || !TryResolvePendingPlacementDraft() || !Layout.Items.Contains(part)) return false;
        Navigation.IsEquipmentWorkspace = true;
        if (!Navigation.IsEquipmentWorkspace) return false;
        _selectionSynchronization.ClearSelection();
        if (string.IsNullOrEmpty(part.UnitId)) Layout.ShowOverview();
        else Layout.ShowUnit(part.UnitId);
        Layout.Select(part.Id, singleDevice: locate);
        if (Layout.SelectedItem != part) return false;
        if (!locate) return true;
        if (Layout.SelectedComponentEditor?.Id != part.Id || !OpenEquipmentPropertiesCommand.CanExecute(null)) return false;
        OpenEquipmentPropertiesCommand.Execute(null);
        CheckDeviceLocationRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>시안 v24 [문제 목록]의 한 줄: 3. 비전 설정으로 가서 그 카메라를 고르고 [이미지·판정 조정]을 연다. 단계 이동은 다른 이동과 같은 확인을 거친다.</summary>
    /// <summary>
    /// 시안 v24 E17 문제 목록 행: 1. 장비 배치에서 그 카메라를 고르고(미적용 확인 S06, 시점은 그대로) 원인 칸을 보이게 한다.
    /// 장비 속성 열에 그 칸이 없으면 예전처럼 3. 비전 설정 [이미지·판정 조정]으로 간다.
    /// </summary>
    public ICommand GoToCameraProblemCommand => _goToCameraProblemCommand ??= CreateRelayCommand(parameter =>
    {
        if (ProblemOf(parameter) is not { } problem) return;
        if (TrySelectCameraInEquipment(problem.CameraId) && Layout.SelectedComponentEditor?.SettingsFields.Any(field => field.Id == problem.FieldId) == true)
        {
            EquipmentFieldRevealRequested?.Invoke(this, new EquipmentFieldRevealEventArgs(problem.CameraId, problem.FieldId));
            return;
        }
        GoToCameraProblemInVision(problem.CameraId);
    }, parameter => !_disposed && ProblemOf(parameter) is not null);
    private ICommand? _goToCameraProblemCommand;

    /// <summary>
    /// 시안 v24 E18 · E19 고치기 단추: 그 카메라를 1. 장비 배치에서 고르고 제안 값을 장비 속성 초안에 넣은 뒤 그 칸을 강조한다. 바로 적용하지 않는다([변경 적용]은 사용자).
    /// 칸이 아직 없으면 값은 넣지 않고 3. 비전 설정으로 이동만 한다.
    /// </summary>
    public ICommand ApplyCameraProblemFixCommand => _applyCameraProblemFixCommand ??= CreateRelayCommand(parameter =>
    {
        if (parameter is not CameraProblemFix { Values.Count: > 0 } fix) return;
        if (TrySelectCameraInEquipment(fix.CameraId) && Layout.SelectedComponentEditor is { } editor
            && fix.Values.Keys.All(id => editor.SettingsFields.Any(field => field.Id == id && !field.IsToggle)))
        {
            foreach (var (id, value) in fix.Values) editor.SetDraftField(id, value);
            EquipmentFieldRevealRequested?.Invoke(this, new EquipmentFieldRevealEventArgs(fix.CameraId, fix.FocusFieldId));
            return;
        }
        GoToCameraProblemInVision(fix.CameraId);
    }, parameter => !_disposed && !IsModeTransitioning && parameter is CameraProblemFix { Values.Count: > 0 });
    private ICommand? _applyCameraProblemFixCommand;

    /// <summary>시안 v24 E17 [장면에서 보기]: 문제 목록에서 시점을 옮기는 유일한 길. 카메라를 고르고 그 유닛 보기로 옮긴다.</summary>
    public ICommand ShowCameraProblemInSceneCommand => _showCameraProblemInSceneCommand ??= CreateRelayCommand(parameter =>
    {
        if (ProblemOf(parameter) is not { } problem || CameraLayoutPart(problem.CameraId) is not { } part || !TryResolvePendingPlacementDraft()) return;
        Navigation.IsEquipmentWorkspace = true;
        if (!Navigation.IsEquipmentWorkspace) return;
        _selectionSynchronization.ClearSelection();
        if (string.IsNullOrEmpty(part.UnitId)) Layout.ShowOverview();
        else Layout.ShowUnit(part.UnitId);
        Layout.Select(part.Id);
    }, parameter => !_disposed && !IsModeTransitioning && ProblemOf(parameter) is { } problem && CameraLayoutPart(problem.CameraId) is not null);
    private ICommand? _showCameraProblemInSceneCommand;

    /// <summary>문제 목록 행 · 고치기 단추가 장비 속성 열에 "이 칸을 보여 달라"고 요청한다. 장비 속성 열 뷰가 구독한다.</summary>
    public event EventHandler<EquipmentFieldRevealEventArgs>? EquipmentFieldRevealRequested;

    /// <summary>[문제 목록]을 열 때 부른다. 행 상태는 지금 장비 속성 초안과 비교한다(초안은 고른 장치 하나에만 있다).</summary>
    public void RefreshProblemListRows()
    {
        Camera.RefreshProblemListRows(PendingEquipmentSettingsDraft);
        // 시퀀스 연결 문제(끝나지 않는 순환 · 실행되지 않는 스텝)도 같은 목록에 올린다. 목록을 열 때 레시피에서 다시 계산한다.
        SequenceProblemRows = SequenceProblemRow.Build(CurrentProject);
        OnPropertyChanged(nameof(SequenceProblemRows));
        OnPropertyChanged(nameof(HasSequenceProblemRows));
        OnPropertyChanged(nameof(HasAnyProblemListRows));
        OnPropertyChanged(nameof(ProblemListCount));
    }

    /// <summary>[문제 목록]의 시퀀스 행. RefreshProblemListRows가 채운다.</summary>
    public IReadOnlyList<SequenceProblemRow> SequenceProblemRows { get; private set; } = [];
    public bool HasSequenceProblemRows => SequenceProblemRows.Count > 0;
    /// <summary>알람 띠가 없는 판에서 마지막 실행이 멈춘 이유. 띠가 있으면 빈 글이다.</summary>
    public string RunAlarmProblemText => !_hasAlarmBand && RuntimeAlarmBand.IsVisible ? RuntimeAlarmBand.TitleText : string.Empty;
    public bool HasRunAlarmProblem => RunAlarmProblemText.Length > 0;
    private readonly bool _hasAlarmBand;
    public bool HasAnyProblemListRows => HasRunAlarmProblem || Camera.HasProblemListRows || HasSequenceProblemRows;

    /// <summary>[문제 목록] 머리의 건수: 카메라 문제(적용된 설정 기준) + 시퀀스 행.</summary>
    public int ProblemListCount => Camera.ProjectProblemCount + SequenceProblemRows.Count + (HasRunAlarmProblem ? 1 : 0);

    /// <summary>[문제 목록]의 시퀀스 행을 누르면 그 스텝을 연다(준비 점검 [스텝으로]와 같은 이동).</summary>
    public ICommand GoToSequenceProblemCommand => _goToSequenceProblemCommand ??= CreateRelayCommand(parameter =>
    {
        if (parameter is SequenceProblemRow row) NavigateVerificationStep(row.SequenceId, row.StepId);
    }, parameter => parameter is SequenceProblemRow);
    private ICommand? _goToSequenceProblemCommand;

    private IReadOnlyDictionary<string, string>? PendingEquipmentSettingsDraft(string deviceId) =>
        Layout.SelectedComponentEditor is { HasPendingSettingsDraft: true } editor && editor.BehaviorBindingId == deviceId
            ? editor.SettingsFields.Where(field => !field.IsToggle && field.Value != field.Baseline).ToDictionary(field => field.Id, field => field.Value, StringComparer.Ordinal)
            : null;

    private static CameraSetupProblem? ProblemOf(object? parameter) => parameter switch
    {
        CameraProblemRow row => row.Problem,
        CameraSetupProblem problem => problem,
        _ => null,
    };

    private LayoutItem? CameraLayoutPart(string cameraId) =>
        Layout.Items.FirstOrDefault(item => item.Component?.Kind == LayoutComponentKind.Camera && item.BehaviorBindingId == cameraId);

    /// <summary>1. 장비 배치에서 그 카메라를 고른다. 이미 고른 카메라면 초안을 그대로 둔다(고치기가 같은 초안에 더한다). 시점은 바꾸지 않는다.</summary>
    private bool TrySelectCameraInEquipment(string cameraId)
    {
        if (CameraLayoutPart(cameraId) is not { } part) return false;
        if (Layout.SelectedComponentEditor?.BehaviorBindingId != cameraId && !TryResolvePendingPlacementDraft()) return false;
        Navigation.IsEquipmentWorkspace = true;
        if (!Navigation.IsEquipmentWorkspace) return false;
        if (Layout.SelectedItem?.Id != part.Id)
        {
            _selectionSynchronization.ClearSelection();
            Layout.Select(part.Id);
        }
        return Layout.SelectedComponentEditor?.BehaviorBindingId == cameraId;
    }

    private void GoToCameraProblemInVision(string cameraId)
    {
        Navigation.IsInspectionWorkspace = true;
        if (!Navigation.IsInspectionWorkspace) return;
        if (Camera.SelectCameraCommand.CanExecute(cameraId)) Camera.SelectCameraCommand.Execute(cameraId);
        Navigation.OpenInspectionImageJudgeCommand.Execute(null);
    }

    /// <summary>시안 v24(10차) 편집 칸의 대상 장치 줄 [1. 장비 배치에서 보기]: 1단계로 가서 그 스텝 대상 부품을 고른다.</summary>
    public ICommand ShowStepTargetInEquipmentCommand => _showStepTargetInEquipmentCommand ??= CreateRelayCommand(_ => ShowStepTargetInEquipment(),
        _ => !_disposed && !IsModeTransitioning && SequenceEditor.SelectedStep is { } step && _selectionSynchronization.FindSequenceStepSceneItemId(step) is not null);
    private ICommand? _showStepTargetInEquipmentCommand;
    internal event EventHandler? EquipmentStepTargetLocated;

    private void ShowStepTargetInEquipment()
    {
        if (SequenceEditor.SelectedStep is not { } step || _selectionSynchronization.FindSequenceStepSceneItemId(step) is not { } itemId
            || Layout.Items.FirstOrDefault(item => item.Id == itemId) is not { } part || !TryResolvePendingPlacementDraft()
            || SequenceEditor.SelectedStep is not { } current || current.Id != step.Id
            || _selectionSynchronization.FindSequenceStepSceneItemId(current) != itemId || !Layout.Items.Contains(part)) return;
        Navigation.IsEquipmentWorkspace = true;
        if (!Navigation.IsEquipmentWorkspace) return;
        _selectionSynchronization.ClearSelection();
        if (string.IsNullOrEmpty(part.UnitId)) Layout.ShowOverview();
        else Layout.ShowUnit(part.UnitId);
        Layout.Select(part.Id);
        if (Layout.SelectedItem == part) EquipmentStepTargetLocated?.Invoke(this, EventArgs.Empty);
    }

    private void ShowCameraEquipmentLocation()
    {
        var part = Layout.Items.FirstOrDefault(item => item.Component?.Kind == LayoutComponentKind.Camera && item.BehaviorBindingId == _camera.SelectedCameraId);
        if (part is null || !TryResolvePendingPlacementDraft()) return;
        Navigation.IsEquipmentWorkspace = true;
        if (!Navigation.IsEquipmentWorkspace) return;
        _selectionSynchronization.ClearSelection();
        if (string.IsNullOrEmpty(part.UnitId)) Layout.ShowOverview();
        else Layout.ShowUnit(part.UnitId);
        Layout.Select(part.Id);
    }


    // 알람 띠의 [연동 설정 열기]: 그 카메라를 고르고 검사 설정의 "검사 프로그램 연동" 탭(OpenInspectionStatusCommand)을 연다.
    internal void OpenCameraIntegrationSettings(string cameraId) => TryOpenCameraIntegrationSettings(cameraId);

    // 검증 TC의 [원인 수정 →]이 이동 성공 여부로 알림을 가리도록 bool을 돌려준다. 작업대 전환이 막히면(편집 잠금 등) false.
    internal bool TryOpenCameraIntegrationSettings(string cameraId)
    {
        _camera.SelectedCameraId = cameraId;
        Navigation.IsInspectionWorkspace = true;
        if (!Navigation.IsInspectionWorkspace) return false;
        Navigation.OpenInspectionStatusCommand.Execute(null);
        InspectionLink?.FocusResponseLimit();
        return true;
    }

    // R5E9c · R5E9m: 영상 위 판정 글자의 기준 요청. 이 카메라가 가장 최근 실행에서 보낸 마지막 요청이며, 타임아웃으로 끝난 요청(요청 자체는 결과 대기 상태로 남음)은 처리 오류로 본다.
    private VisionChipRequest? LiveVerdictRequestFor(string cameraId) => InspectionLink?.LatestRequestOfRun(cameraId);

    internal void RefreshVirtualCameraWorkflowPresentation(string cameraId)
    {
        ApplyProjectPresentation(CurrentProject);
        RuntimeDebugger.LoadProject(CurrentProject, resetSession: false);
        _layoutAuthoring.Reset();
        _camera.SelectedCameraId = cameraId;
    }

    #endregion

    #region Runtime Command And Logging

    private async Task<SimulationCommandResult> DispatchRuntimeDebuggerCommandAsync(
        SimulationCommand command)
        => await _simulationCommandPresentationDispatcher.DispatchRuntimeDebuggerAsync(
            command,
            () => ApplyMonitorSnapshot(_simulationSession.Engine.CurrentSnapshot));

    internal void AppendLog(TimeSpan time, string category, string message)
    {
        _runtimeObservabilityJournal.Append(time, category, message);
        _runTools?.RefreshDiagnostics();
    }

    #endregion

    #region Localization

    private static string FormatSignal(bool? value) => value switch
    {
        true => OpenVisionLanguageService.T("Shell.SignalOn"),
        false => OpenVisionLanguageService.T("Shell.SignalOff"),
        null => OpenVisionLanguageService.T("Shell.NotConfigured")
    };

    private static string LocalizeRuntimeState(string state) =>
        OpenVisionLanguageService.T($"Equipment.State.{state}", state, state);

    private bool _dragHintShown;

    private void OnInspectionWorkspaceReveal(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ShellNavigationViewModel.SelectedWorkspaceIndex) || !Navigation.IsInspectionWorkspace)
            return;

        var snapshot = _simulationSession.Engine.CurrentSnapshot;
        if (!CanApplyRuntimeSnapshot(snapshot) || snapshot.ProjectId != CurrentProject.Id)
            return;

        _camera.Frames.RefreshForInspectionReveal(CurrentProject.Id, CurrentProjectPath, _camera.SelectedCameraId,
            _projectLifecycle.SessionId, _projectLifecycle.Revision, snapshot,
            () => ((ISimulationRunRecordSource)_simulationSession.Engine).ActiveCaptures,
            () => RunHistory?.Runs.Select(run => run.Record).ToArray() ?? []);
    }

    private void OnShellNavigationPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (args.PropertyName is nameof(ShellNavigationViewModel.IsSimulationDevicesOpen) or nameof(ShellNavigationViewModel.IsSimulationOverviewWorkspace)
            && Navigation.IsSimulationOverviewWorkspace && Navigation.IsSimulationDevicesOpen)
        {
            ExecutionConditions.Refresh(refreshDeviceList: true, refreshAssets: true);
            (RunTests as IRunTests)?.Refresh();
        }

        if (args.PropertyName == nameof(ShellNavigationViewModel.IsExperimentWorkspace) && !Navigation.IsExperimentWorkspace && !Navigation.IsResultsWorkspace)
            DeviceStepMatrix.ShowMatrixCommand.Execute(null);
        if (args.PropertyName is nameof(ShellNavigationViewModel.IsEquipmentWorkspace) or nameof(ShellNavigationViewModel.IsSceneFullscreen))
            OnPropertyChanged(nameof(ShowLineFormPick));
        // 실행 뒤 편집: 끝난 실행을 남긴 채 1. 장비 배치로 오면 편집으로 돌린다(ResumeEditingAfterFinishedRun). 잠금 안내도 탭에 따라 다시 정한다.
        if (args.PropertyName is nameof(ShellNavigationViewModel.IsEquipmentWorkspace) or nameof(ShellNavigationViewModel.IsSequenceWorkspace))
            ResumeEditingAfterFinishedRun();
        // 스텝에서 이미 고른 축을 열면 선택 변경 없이도 수동 조작 가능 여부가 바뀐다.
        if (args.PropertyName == nameof(ShellNavigationViewModel.IsEquipmentWorkspace) && _isManualControlEntryReady && HasSelectedAxisStage)
            NotifyAxisCommissioningChanged(invalidateCommands: false);
        if (!_isApplyingProject && args.PropertyName == nameof(ShellNavigationViewModel.IsSequenceWorkspace) && Navigation.IsSequenceWorkspace)
            _selectionSynchronization.EnterSequenceWorkspace();
        if (args.PropertyName == nameof(ShellNavigationViewModel.IsSequenceWorkspace) && !Navigation.IsSequenceWorkspace)
        {
            SequenceEditor.LeaveStepTrialScene();
            // 드래그 안내는 시퀀스 편집 카드에 대한 말이라, 그 화면을 떠나면 남은 시간과 상관없이 닫는다(Q-01: 비전 설정 · 결과 화면 단추를 덮었다).
            // 다른 토스트는 그대로 둔다. 띄울 때의 문구로 비교해 언어를 바꾼 뒤에도 같은 토스트를 알아본다.
            if (_sequenceDragHintText is { Length: > 0 } && _toastText == _sequenceDragHintText)
                ClearToast();
        }
        // 시안: 2단계에 처음 들어갈 때 스텝 카드가 있으면 한 번만 드래그 안내 토스트. shortcut: 시안은 localStorage로 실행 간 기억, 여기는 실행 중 한 번.
        if (!_isApplyingProject && !_dragHintShown && args.PropertyName == nameof(ShellNavigationViewModel.IsSequenceWorkspace) && Navigation.IsSequenceWorkspace && DockSequence.StepCount > 0)
        {
            _dragHintShown = true;
            _sequenceDragHintText = OpenVisionLanguageService.Tr("카드의 빈 자리를 끌어 순서를 바꿀 수 있습니다 · Ctrl+클릭으로 여러 장 선택");
            ShowToast(_sequenceDragHintText);
        }
        // 프로젝트 불러오기 직후에는 MarkProjectChanged가 안 불릴 수 있어 증거 탭을 열 때도 장치 × 스텝 표를 다시 만든다.
        if (args.PropertyName is nameof(ShellNavigationViewModel.SelectedEquipmentEvidenceTabIndex) or nameof(ShellNavigationViewModel.IsEvidenceExpanded)) DeviceStepMatrix.Apply(CurrentProject);
        if (args.PropertyName == nameof(ShellNavigationViewModel.IsSequenceWorkspace)) { RaiseCanExecuteChanged(_openEquipmentSequenceReferencesCommand); RaiseSequenceCardsChanged(); }
        if (args.PropertyName is nameof(ShellNavigationViewModel.IsSequenceWorkspace) or nameof(ShellNavigationViewModel.IsModalOverlayOpen)) RaiseCanExecuteChanged(_openStepAxisSettingsCommand);
        if (args.PropertyName is nameof(ShellNavigationViewModel.IsResultsWorkspace) or nameof(ShellNavigationViewModel.IsModalOverlayOpen)) RunHistory?.InvalidateCommands();
        if (args.PropertyName == nameof(ShellNavigationViewModel.IsModalOverlayOpen))
        {
            RaiseCanExecuteChanged(_checkSimulationReadinessCommand);
            RaiseCanExecuteChanged(_openFixedHeightInspectionTemplateCommand);
        }
        if (args.PropertyName is nameof(ShellNavigationViewModel.IsExperimentWorkspace) or nameof(ShellNavigationViewModel.IsModalOverlayOpen)) RaiseCanExecuteChanged(_openExperimentCameraInputCommand);
        if (args.PropertyName == nameof(ShellNavigationViewModel.IsExperimentFaultConditionMode)) RaiseCanExecuteChanged(_addEquipmentLayoutComponentFromMenuCommand);
        if (args.PropertyName is nameof(ShellNavigationViewModel.IsSimulationOverviewWorkspace) or nameof(ShellNavigationViewModel.IsModalOverlayOpen))
        {
            RaiseCanExecuteChanged(_openExecutionConditionsHistoryCommand);
            RaiseCanExecuteChanged(_openSimulationObservationStepCommand);
            RaiseCanExecuteChanged(_observeSimulationUnitCommand);
            RaiseCanExecuteChanged(_observeWholeSimulationCommand);
        }
        if (args.PropertyName == nameof(ShellNavigationViewModel.IsSimulationOverviewWorkspace))
        {
            OnPropertyChanged(nameof(RunButtonCommand));
            OnPropertyChanged(nameof(RunModeOptionCommand));
            OnPropertyChanged(nameof(SimulationTrailUnitText));
            OnPropertyChanged(nameof(SimulationProgressTitleText));
        }
        if (args.PropertyName is nameof(ShellNavigationViewModel.IsInspectionWorkspace) or nameof(ShellNavigationViewModel.IsModalOverlayOpen))
        {
            RaiseCanExecuteChanged(_openCameraAcquisitionStepCommand);
            RaiseCanExecuteChanged(_openCaptureWorkStepEditorCommand);
        }
        if (args.PropertyName == nameof(ShellNavigationViewModel.SelectedInspectionSettingsTabIndex)) OnPropertyChanged(nameof(SelectedCaptureWorkStep));

        if (args.PropertyName is nameof(ShellNavigationViewModel.SelectedWorkspaceIndex)
            or nameof(ShellNavigationViewModel.IsEquipmentWorkspace)
            or nameof(ShellNavigationViewModel.IsSimulationWorkspace))
        {
            if (!Navigation.IsEquipmentWorkspace)
            {
                Layout.EndLineAlignment();
                IsEquipmentComponentLibraryDialogOpen = false;
            }

            if (!Navigation.IsEquipmentWorkspace && !Navigation.IsSimulationWorkspace)
            {
                IsStationUnitEditorOpen = false;
                IsBulkMoveEditorOpen = false;
                IsEquipmentSinglePartCheckOpen = false;
            }

            RaiseCanExecuteChanged(_openStationUnitEditorCommand);
            RaiseCanExecuteChanged(_addStationUnitCommand);
            RaiseCanExecuteChanged(_removeEquipmentUnitCommand);
            RaiseCanExecuteChanged(_removeSelectedStationCommand);
            RaiseCanExecuteChanged(_openBulkMoveEditorCommand);
            RaiseCanExecuteChanged(_applyBulkMoveCommand);
            RaiseCanExecuteChanged(_openEquipmentCameraSettingsCommand);
        RaiseCanExecuteChanged(_openEquipmentPropertiesCommand);
            RaiseCanExecuteChanged(_openEquipmentDriveTabCommand);
            RaiseCanExecuteChanged(_openEquipmentSinglePartCheckCommand);
            RaiseCanExecuteChanged(_openEquipmentSequenceReferencesCommand);
            RaiseCanExecuteChanged(_addEquipmentLayoutComponentCommand);
            RaiseCanExecuteChanged(_addEquipmentLayoutComponentFromMenuCommand);
            RaiseCanExecuteChanged(_addTrayJigCommand);
            RaiseCanExecuteChanged(_openEquipmentCustomTypeFromPaletteCommand);
            RaiseCanExecuteChanged(_openEquipmentComponentLibraryDialogCommand);
        }

        if (args.PropertyName == nameof(ShellNavigationViewModel.IsInspectorOpen)
            && !Navigation.IsInspectorOpen)
        {
            IsEquipmentSinglePartCheckOpen = false;
        }

        switch (args.PropertyName)
        {
            case nameof(ShellNavigationViewModel.IsCompactLayout):
                OnPropertyChanged(nameof(IsCompactLayout));
                break;
            case nameof(ShellNavigationViewModel.SelectedDocumentTabIndex):
                OnPropertyChanged(nameof(SelectedDocumentTabIndex));
                break;
            case nameof(ShellNavigationViewModel.SelectedLeftToolTabIndex):
                OnPropertyChanged(nameof(SelectedLeftToolTabIndex));
                break;
            case nameof(ShellNavigationViewModel.IsStartupChoiceVisible):
                OnPropertyChanged(nameof(IsStartupChoiceVisible));
                // 레시피를 실행한 뒤 시작 화면으로 돌아오면 저장 목록의 실행 기록 수가 낡지 않게 다시 센다.
                if (Navigation.IsStartupChoiceVisible) RefreshRecentRecipes();
                RefreshProjectIdentity();
                InvalidateCommands();
                break;
            case nameof(ShellNavigationViewModel.SelectedLanguageOption):
                OnPropertyChanged(nameof(SelectedLanguageOption));
                break;
        }
    }

    private void OnCameraPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (string.IsNullOrEmpty(args.PropertyName))
        {
            return;
        }

        OnPropertyChanged(args.PropertyName);
        if (args.PropertyName == nameof(CameraCommissioningViewModel.SelectedCameraId))
        {
            if (_camera.IsRaisingPresentationNotifications) _cameraSelectionNotifiedInPresentation = true;
            ApplySelectedCameraFollowUps();
        }
        if (args.PropertyName is nameof(CameraCommissioningViewModel.CurrentCameraInputs) or nameof(CameraCommissioningViewModel.SelectedExecutionInput)) RaiseCanExecuteChanged(_openExperimentCameraInputCommand);
        if (args.PropertyName == nameof(CameraCommissioningViewModel.CaptureGridCorrection)) Layout.SelectedComponentEditor?.NotifyCaptureGridCorrectionChanged();
        if (args.PropertyName == nameof(CameraCommissioningViewModel.CurrentAcquisitionSteps)) RaiseCanExecuteChanged(_openCameraAcquisitionStepCommand);
        if (args.PropertyName == nameof(CameraCommissioningViewModel.CurrentCaptureWorkSteps))
        {
            OnPropertyChanged(nameof(SelectedCaptureWorkStep));
            RaiseCanExecuteChanged(_openCaptureWorkStepEditorCommand);
        }
        // 카메라 표시 속성 목록(130여 개)을 알리는 동안에는 이름마다 하지 않고 목록 알림이 끝날 때 한 번 한다(OnCameraPresentationNotificationsRaised).
        if (!_camera.IsRaisingPresentationNotifications) RefreshAfterCameraChange();
    }

    // 선택 카메라 알림에 딸린 갱신(응답 제한 칸 · 위치 명령 · 검사 패킷 · 실험 입력 · 촬영 스텝 명령 · 설정 탭 되돌림).
    private void ApplySelectedCameraFollowUps()
    {
        NotifySelectedResponseLimit();
        RaiseCanExecuteChanged(_showCameraEquipmentLocationCommand);
        InspectionLink?.Refresh(Extensibility.StudioInspectionRefresh.SelectedCamera);
        RaiseCanExecuteChanged(_openExperimentCameraInputCommand);
        RaiseCanExecuteChanged(_openCameraAcquisitionStepCommand);
        if (Navigation.SelectedInspectionSettingsTabIndex == 4
            && SequenceEditor.SelectedStep is { } step && step.TargetId != Camera.SelectedCameraId)
            Navigation.SelectedInspectionSettingsTabIndex = 0;
        OnPropertyChanged(nameof(SelectedCaptureWorkStep));
        RaiseCanExecuteChanged(_openCaptureWorkStepEditorCommand);
    }

    private bool _cameraSelectionNotifiedInPresentation;

    private void OnCameraPresentationNotificationsRaised(object? sender, EventArgs args)
    {
        if (_disposed) return;
        // 카메라 표시 속성 목록은 이제 값이 바뀐 이름만 알린다(스냅샷 적용 중). 예전에는 목록 알림마다 SelectedCameraId도 알려
        // 선택 카메라에 딸린 갱신이 목록 알림마다 한 번 돌았다. 그 이름을 건너뛴 묶음에서도 같은 갱신을 한 번 해 동작을 유지한다.
        if (!_cameraSelectionNotifiedInPresentation) ApplySelectedCameraFollowUps();
        _cameraSelectionNotifiedInPresentation = false;
        RefreshAfterCameraChange();
    }

    private void RefreshAfterCameraChange()
    {
        _runEvidence?.Refresh();
        _runTools?.RefreshDiagnostics();
    }

    private void OnBottomAlertStateChanged(object? sender, EventArgs args)
    {
        if (_disposed || args is PropertyChangedEventArgs propertyArgs
            && !string.IsNullOrEmpty(propertyArgs.PropertyName)
            && propertyArgs.PropertyName is not (nameof(ISimulationReadiness.ReadinessPassed) or nameof(ISimulationReadiness.IsReadinessStale)))
        {
            return;
        }

        OnPropertyChanged(nameof(HasBottomReadinessAlert));
        OnPropertyChanged(nameof(BottomAlarmCount));
    }

    private void OnCaptureFrameSelectionChanged(object? sender, EventArgs e) => InspectionLink?.Refresh(Extensibility.StudioInspectionRefresh.DisplayedCapture);

    private void OnRunCaptureCatalogChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (!_disposed && _runtimeProjectionCoordinator is not null) _camera.RefreshProjection(invalidateCommands: false);
        if (!_disposed)
        {
            RaiseSimulationBandChanged();
            RaiseCanExecuteChanged(_returnToEditingForRoiCommand);
        }
        Lessons?.RunRecorded();
        InspectionTrials?.RunRecorded();
    }


    private void OnManualEquipmentPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (string.IsNullOrEmpty(args.PropertyName))
        {
            return;
        }

        OnPropertyChanged(args.PropertyName);
        if (args.PropertyName is nameof(ManualEquipmentCommissioningViewModel.IsStartingManualControl)
            or nameof(ManualEquipmentCommissioningViewModel.IsManualControlAdmissionLocked))
        {
            OnPropertyChanged(nameof(IsSceneEditable));
            Layout.IsEditable = IsSceneEditable;
            if (_recipeAuthoring is not null) _recipeAuthoring.Connections.IsEditable = IsSceneEditable;
            SequenceEditor.IsEditable = IsSceneEditable;
            InvalidateCommands();
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        // 실행 단추 글은 뷰모델 속성이라 언어 전환 때 직접 다시 읽게 한다.
        RaiseRunModeChanged();
        // 저장 목록 둘째 줄("실행 기록 N개")은 항목을 만들 때 글을 정하므로 다시 만든다.
        RefreshRecentRecipes();
        DockSequence.Refresh(SequenceEditor.SelectedSequence, SequenceEditor.Steps);
        OnPropertyChanged(nameof(EquipmentPaletteCardGroups));
        DeviceStepMatrix.ApplyArchive(RunHistory.Selected?.Record ?? RunHistory.Runs.FirstOrDefault()?.Record);

        _recipeAuthoring?.ExitPlayback();

        foreach (var propertyName in LocalizedPropertyNames)
        {
            OnPropertyChanged(propertyName);
        }

        Properties.RefreshLocalization();
        if (Navigation.IsSimulationDevicesOpen) _executionConditions?.RefreshLocalization();
        _manualEquipment.RefreshLocalization();
        _camera.RefreshLocalization();
        ImageTools?.RefreshLocalization();
        Lessons?.RefreshLocalization();
        InspectionTrials?.RefreshLocalization();
        AxisDriveTuningEditor?.RefreshLocalization();
        _sessionParticipants.RefreshLocalization();
        _runEvidence?.RefreshLocalization();
        RecipeGallery?.RefreshLocalization();
        _recipeAuthoring?.Connections.RefreshLocalization();
        Layout.RefreshLocalization();
        _layoutAuthoring.ArrayPlacement.RefreshLocalization();
        MaterialFlowSettings.RefreshLocalization();
        RunHistory.RefreshLocalization();
        EquipmentMaterialFlow.Update(CurrentProject, Layout.Items, PresentationSnapshot, SceneProductRunNumber);
        OnPropertyChanged(nameof(ProjectRevisionText));
        OnPropertyChanged(nameof(EquipmentFooterStatusText));
        InspectionLink?.RefreshLocalization();
        DigitalIo.RefreshLocalization();
        AnalogIoAuthoring?.RefreshLocalization();
        FaultManager.RefreshLocalization();
        VerificationCases?.RefreshLocalization();
        RuntimeDebugger.RefreshLocalization();
        SequenceEditor.RefreshLocalization();
        _projectDiagnostics.RefreshLocalization();
        _runTools?.RefreshDiagnostics();
        // 장치 목록 줄은 상태 글을 스냅샷이 올 때 만들어 두므로(시뮬레이션 시작 전에도 같다) 지금 상태로 다시 만들고, 채널 코드 도움말은 다시 읽게 한다.
        if (CurrentProject is not null && SimulationDeviceRows.Count > 0)
        {
            RefreshSimulationDeviceRows(CurrentProject);
            foreach (var row in SimulationDeviceRows) row.RaiseAllPropertiesChanged();
        }

        if (_toastResourceKey is { } resourceKey)
            ToastText = OpenVisionLanguageService.T(resourceKey);
        RaiseAllLocalizedBindings();
    }

    // 위의 목록은 속성마다 이름을 적어 알리므로, 새로 생긴 글 속성이 빠지면 영어로 바꾼 뒤에도 한국어가 남는다.
    // 속성을 읽을 때마다 현재 언어 글을 만드는 화면 뷰모델은 이름 없는 알림 한 번으로 바인딩을 모두 다시 읽게 한다.
    // 목록 항목 객체(검증 항목 · 종류 칩 등)가 만들어 둔 글은 이 알림으로 바뀌지 않아 각 목록의 RefreshLocalization이 다시 만든다.
    private void RaiseAllLocalizedBindings()
    {
        RaiseAllPropertiesChanged();
        ViewModelBase?[] screens =
        [
            Navigation, Layout, Verification as ViewModelBase, SequenceEditor, SequencePlayback, DockSequence, RunHistory, RunResultSummary,
            EquipmentMaterialFlow, MaterialFlowSettings, DeviceStepMatrix, RuntimeDebugger, RuntimeAlarmBand, ExternalTriggerBand as ViewModelBase,
            FaultManager as ViewModelBase, Properties, DigitalIo, ProjectTree, RecipeConnections as ViewModelBase, DryRunPlayback as ViewModelBase, UnitSettings, ConditionBatch as ViewModelBase,
            _projectDiagnostics, SupportDiagnostics as ViewModelBase
        ];
        foreach (var screen in screens) screen?.RaiseAllPropertiesChanged();
    }

    #endregion

    #region Command Infrastructure

    internal AsyncRelayCommand CreateAsyncCommand(
        Func<object?, Task> execute,
        Predicate<object?>? canExecute = null)
    {
        return new(
            execute,
            parameter => !_disposed
                && !_sessionCloseRequested
                && (canExecute?.Invoke(parameter) ?? true),
            HandleCommandException,
            useCommandManagerRequery: false);
    }

    internal RelayCommand CreateRelayCommand(
        Action<object?> execute,
        Predicate<object?>? canExecute = null)
    {
        return new(
            execute,
            parameter => !_disposed
                && !_sessionCloseRequested
                && (canExecute?.Invoke(parameter) ?? true),
            useCommandManagerRequery: false);
    }

    internal void InvalidateCommands(bool includeCommandManager = true)
    {
        RaiseCanExecuteChanged(_openStopTarget);
        RaiseCanExecuteChanged(_openFixedHeightInspectionTemplateCommand);
        RaiseCanExecuteChanged(_toggleLargeInspectionSampleCommand);
        Navigation.InvalidateCommands();
        MaterialFlowSettings?.InvalidateCommands();
        RunHistory?.InvalidateCommands();
        RaiseCanExecuteChanged(_returnToEditingAfterManualResetCommand);
        RaiseCanExecuteChanged(_returnToEditingForRoiCommand);
        RaiseCanExecuteChanged(_newProjectCommand);
        RaiseCanExecuteChanged(_startWithBasicUnitCommand);
        RaiseCanExecuteChanged(_openCameraAcquisitionStepCommand);
        RaiseCanExecuteChanged(_openCaptureWorkStepEditorCommand);
        RaiseCanExecuteChanged(_openExperimentCameraInputCommand);
        RaiseCanExecuteChanged(_openSimulationObservationStepCommand);
        RaiseCanExecuteChanged(_observeSimulationUnitCommand);
        RaiseCanExecuteChanged(_observeWholeSimulationCommand);
        RaiseCanExecuteChanged(_openStepAxisSettingsCommand);
        RaiseCanExecuteChanged(_confirmNewProjectNameCommand);
        RaiseCanExecuteChanged(_cancelNewProjectNameCommand);
        RaiseCanExecuteChanged(_openProjectCommand);
        RaiseCanExecuteChanged(_openRecoveryProjectCommand);
        RaiseCanExecuteChanged(_returnToStartScreenCommand);
        RaiseCanExecuteChanged(_saveProjectCommand);
        RaiseCanExecuteChanged(_saveProjectAsCommand);
        RaiseCanExecuteChanged(_openStationUnitEditorCommand);
        RaiseCanExecuteChanged(_addStationUnitCommand);
        RaiseCanExecuteChanged(_cancelStationUnitEditorCommand);
        RaiseCanExecuteChanged(_removeEquipmentUnitCommand);
        RaiseCanExecuteChanged(_removeSelectedStationCommand);
        RaiseCanExecuteChanged(_openBulkMoveEditorCommand);
        RaiseCanExecuteChanged(_applyBulkMoveCommand);
        RaiseCanExecuteChanged(_cancelBulkMoveCommand);
        RaiseCanExecuteChanged(_openEquipmentCameraSettingsCommand);
        RaiseCanExecuteChanged(_correctCameraGridAxisCommand);
        RaiseCanExecuteChanged(_openEquipmentPropertiesCommand);
        RaiseCanExecuteChanged(_openEquipmentDriveTabCommand);
        RaiseCanExecuteChanged(_openEquipmentSinglePartCheckCommand);
        RaiseCanExecuteChanged(_openEquipmentSequenceReferencesCommand);
        RaiseCanExecuteChanged(_addEquipmentLayoutComponentCommand);
        RaiseCanExecuteChanged(_addEquipmentLayoutComponentFromMenuCommand);
        RaiseCanExecuteChanged(_addTrayJigCommand);
        RaiseCanExecuteChanged(_openEquipmentCustomTypeFromPaletteCommand);
        RaiseCanExecuteChanged(_openEquipmentComponentLibraryDialogCommand);
        RaiseAddEquipmentComponentFromLibraryCanExecute();
        RaiseCanExecuteChanged(_openStationUnitEditorFromLibraryCommand);
        RaiseCanExecuteChanged(_showEquipmentOverviewCommand);
        RaiseCanExecuteChanged(_showEquipmentUnitCommand);
        RaiseCanExecuteChanged(_showCameraEquipmentLocationCommand);
        RaiseCanExecuteChanged(_checkSimulationReadinessCommand);
        RaiseCanExecuteChanged(_setSimulationSpeedCommand);
        RaiseCanExecuteChanged(_runModeOptionCommand);
        RaiseCanExecuteChanged(_runContinuousSimulationCommand);
        RaiseCanExecuteChanged(_runCommand);
        RefreshRunStartCommands();
        RaiseCanExecuteChanged(_recordCycleTimingCommand);
        RaiseCanExecuteChanged(_navigateRuntimeErrorCommand);
        RaiseCanExecuteChanged(_stepOnceCommand);
        RaiseCanExecuteChanged(_pauseCommand);
        RaiseCanExecuteChanged(_abortSequenceCommand);
        OnPropertyChanged(nameof(IsRunStopEndingAlarm));
        RaiseCanExecuteChanged(_retrySequenceCommand);
        RaiseCanExecuteChanged(_stepCommand);
        RaiseCanExecuteChanged(_resetCommand);
        _sessionParticipants.RefreshCommands();
        _runEvidence?.InvalidateCommands();
        RaiseCanExecuteChanged(_cycleStartCommand);
        _manualEquipment.InvalidateCommands();
        _camera.InvalidateCommands();
        _layoutAuthoring.InvalidateCommands();
        _recipeAuthoring?.InvalidateCommands();
        RuntimeDebugger.InvalidateCommands();
        _projectDiagnostics.InvalidateCommands();

        if (includeCommandManager)
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // 일반 갱신과 모드 전환 모두 같은 실행 명령을 다시 평가한다.
    private void RefreshRunStartCommands()
    {
        RaiseCanExecuteChanged(_runOneCycleCommand);
        RaiseCanExecuteChanged(_runOneCycleOptionCommand);
        RaiseCanExecuteChanged(_runAsConfiguredCommand);
        RaiseCanExecuteChanged(_runAllImageSetsCommand);
        RaiseCanExecuteChanged(_runWithExecutionConditionsCommand);
        RaiseCanExecuteChanged(_runWithoutExecutionConditionsCommand);
        RaiseCanExecuteChanged(_runWithLocalBaselineCommand);
    }

    private void InvalidateModeCommands()
    {
        MaterialFlowSettings.InvalidateCommands();
        RaiseCanExecuteChanged(_openStationUnitEditorCommand);
        RaiseCanExecuteChanged(_addStationUnitCommand);
        RaiseCanExecuteChanged(_removeEquipmentUnitCommand);
        RaiseCanExecuteChanged(_removeSelectedStationCommand);
        RaiseCanExecuteChanged(_openBulkMoveEditorCommand);
        RaiseCanExecuteChanged(_applyBulkMoveCommand);
        RaiseCanExecuteChanged(_openEquipmentCameraSettingsCommand);
        RaiseCanExecuteChanged(_correctCameraGridAxisCommand);
        RaiseCanExecuteChanged(_openEquipmentPropertiesCommand);
        RaiseCanExecuteChanged(_openEquipmentDriveTabCommand);
        RaiseCanExecuteChanged(_openEquipmentSinglePartCheckCommand);
        RaiseCanExecuteChanged(_openEquipmentSequenceReferencesCommand);
        RaiseCanExecuteChanged(_addEquipmentLayoutComponentCommand);
        RaiseCanExecuteChanged(_addEquipmentLayoutComponentFromMenuCommand);
        RaiseCanExecuteChanged(_addTrayJigCommand);
        RaiseCanExecuteChanged(_openEquipmentCustomTypeFromPaletteCommand);
        RaiseCanExecuteChanged(_openEquipmentComponentLibraryDialogCommand);
        RaiseAddEquipmentComponentFromLibraryCanExecute();
        RaiseCanExecuteChanged(_openStationUnitEditorFromLibraryCommand);
        RaiseCanExecuteChanged(_showCameraEquipmentLocationCommand);
        RaiseCanExecuteChanged(_checkSimulationReadinessCommand);
        RaiseCanExecuteChanged(_setSimulationSpeedCommand);
        RaiseCanExecuteChanged(_runModeOptionCommand);
        RaiseCanExecuteChanged(_runContinuousSimulationCommand);
        RaiseCanExecuteChanged(_runCommand);
        RefreshRunStartCommands();
        RaiseCanExecuteChanged(_pauseCommand);
        RaiseCanExecuteChanged(_abortSequenceCommand);
        OnPropertyChanged(nameof(IsRunStopEndingAlarm));
        RaiseCanExecuteChanged(_retrySequenceCommand);
        RaiseCanExecuteChanged(_stepCommand);
        RaiseCanExecuteChanged(_resetCommand);
        _sessionParticipants.RefreshCommands();
        _runEvidence?.InvalidateCommands();
        RaiseCanExecuteChanged(_cycleStartCommand);
        if (_manualEquipment.HasSelectedManualEquipment)
        {
            _manualEquipment.InvalidateCommands();
        }
        if (_camera.HasVirtualCamera)
        {
            _camera.InvalidateCommands();
        }
        if (HasSelectedAxisDefinition || HasSelectedAxisStage)
        {
        }
        _layoutAuthoring.InvalidateCommands();
        _recipeAuthoring?.ProcessPlanReview.InvalidateCommands();
    }

    internal static void RaiseCanExecuteChanged(ICommand? command)
    {
        switch (command)
        {
            case AsyncRelayCommand asyncCommand:
                asyncCommand.RaiseCanExecuteChanged();
                break;
            case RelayCommand relayCommand:
                relayCommand.RaiseCanExecuteChanged();
                break;
        }
    }

    // R233: 레시피가 바뀐 뒤 UI가 유휴(Background)가 될 때까지 예외 없이 지나갔으면 그 시점의 레시피를 사본으로 둔다. 예약은 한 건으로 합친다.
    private void ScheduleLastGoodRecipeCapture()
    {
        if (_disposed || _lastGoodRecipeCaptureScheduled) return;
        _lastGoodRecipeCaptureScheduled = true;
        try { _ = _uiDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, CaptureLastGoodRecipe); }
        catch (Exception ex) { _lastGoodRecipeCaptureScheduled = false; System.Diagnostics.Trace.TraceError("LastGoodRecipe schedule failed: " + ex); }
    }

    private void CaptureLastGoodRecipe()
    {
        _lastGoodRecipeCaptureScheduled = false;
        // 내부 오류가 보이는 동안이나 프로젝트를 바꾸는 중에는 사본을 덮어쓰지 않는다(오류 상태를 정상으로 기록하지 않기 위해).
        if (_disposed || _isApplyingProject || InternalError.IsVisible) return;
        try { _lastGoodRecipeJson = _lastGoodRecipeStore.Serialize(CurrentProject); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("LastGoodRecipe capture failed: " + ex); }
    }

    // 사본으로 레시피를 바꾼다(프로젝트 불러오기와 같은 ApplyProjectAsync 길). 시작할 수 없으면 false. 실행 중에는 되돌리지 않는다.
    // 일반 실행 취소 목록은 배치 편집(레이아웃 · 시퀀스)만 담아 레시피 전체 교체를 되돌릴 수 없어 "내부 오류 복구" 기록은 남기지 않는다.
    internal bool TryRestoreLastGoodRecipe()
    {
        if (_disposed || _sessionCloseRequested || _isApplyingProject || IsRunning || _lastGoodRecipeJson is not { } json) return false;
        MachineProjectDocument recipe;
        try { recipe = _lastGoodRecipeStore.Load(json); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("LastGoodRecipe load failed: " + ex); return false; }
        if (recipe.Id != CurrentProject.Id) return false;
        _ = RestoreLastGoodRecipeAsync(recipe);
        return true;
    }

    private async Task RestoreLastGoodRecipeAsync(MachineProjectDocument recipe)
    {
        // 불러온 레시피를 저장된 상태로 받아들이지 않고 고친 상태로 남긴다(실행 기록 초안 적용과 같다).
        _isApplyingHistoricalDraft = true;
        try
        {
            if (!await ApplyProjectAsync(recipe))
            {
                ShowToast(OpenVisionLanguageService.T("InternalError.RestoreFailed"));
                return;
            }

            MarkProjectChanged(requiresRuntimeRebuild: false);
            InternalError.Clear();
            RuntimeAlarmBand.ClearInternalError();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("LastGoodRecipe restore failed: " + ex);
            ShowToast(OpenVisionLanguageService.T("InternalError.RestoreFailed"));
        }
        finally { _isApplyingHistoricalDraft = false; }
    }

    // 실행 루프가 예외로 끝났을 때: 기존 기록(HandleCommandException) 뒤에 실행을 멈추고 내부 오류 패널과 알람 띠를 띄운다. 각 단계의 새 예외는 UI 스레드로 새지 않게 막는다.
    internal void HandleRuntimeLoopException(Exception exception)
    {
        StudioLog.Write("ERROR", "Runtime loop · " + exception);
        try { HandleCommandException(exception); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Runtime loop exception logging failed: " + ex); }
        if (_disposed || _sessionCloseRequested || _simulationSession.IsShutdownRequested) return;
        try { _ = StopRunAfterInternalErrorAsync(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Runtime loop stop failed: " + ex); }
        try { InternalError.Report(exception, runStopped: true); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Internal error panel failed: " + ex); }
        try
        {
            var target = new OpenVisionLab.Machine.Simulation.Readiness.RunCheckTarget(OpenVisionLab.Machine.Simulation.Readiness.RunCheckTargetKind.Project, null);
            OpenVisionLab.Machine.Simulation.Readiness.RunCheckFix[] fixes = _lastGoodRecipeJson is null ? [] :
                [new(OpenVisionLab.Machine.Simulation.Readiness.RunCheckFixKind.RestoreLastGood, "RestoreLastGood", [], target)];
            RuntimeAlarmBand.ShowInternalError(new OpenVisionLab.Machine.Simulation.Readiness.RunCheckItem(
                "Alarm.InternalError", ProjectDocumentDiagnosticSeverity.Error, [exception.Message], target, fixes, exception.ToString()));
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Internal error alarm band failed: " + ex); }
    }

    // 루프가 이미 죽었을 수 있어 정지 요청이 실패해도 삼키고 넘어간다. 정지가 가능한 상태(실행 중 · 시퀀스 진행 중)에서만 요청한다.
    private async Task StopRunAfterInternalErrorAsync()
    {
        try
        {
            var control = _simulationSession.RunControl;
            if (control.CanPause()) await control.PauseAsync(userRequest: false);
            else if (control.CanAbortSequence()) await control.AbortSequenceAsync();
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Run stop after internal error failed: " + ex); }

        // 정상 경로가 승인 정책 · IsBusy 등으로 거절돼 엔진이 계속 돌면, 정책을 건너뛰고 엔진에 직접 일시정지를 보낸다. 신호는 엔진 스냅샷 RunMode(UI의 IsRunning은 거절 때 어긋날 수 있다).
        try
        {
            if (_disposed || _sessionCloseRequested || _simulationSession.IsShutdownRequested) return;
            // 엔진이 자유 실행(RealTime · FastForward) 중일 때만 보낸다. 정상 정지가 성공해 이미 멈춘 상태에서는 보내지 않아 "Forced pause … rejected" 저널이 남지 않는다.
            if (_simulationSession.Engine.CurrentSnapshot.RunMode is not (SimulationRunMode.RealTime or SimulationRunMode.FastForward)) return;
            var command = new PauseCommand { IsUserRequest = false };
            var result = await _simulationSession.Engine.EnqueueCommandAsync(command);
            if (_disposed) return;
            if (!result.IsAccepted)
            {
                _runtimeObservabilityJournal.Log("Simulation", $"Forced pause after internal error rejected · {result.ErrorCode}: {result.Detail}");
                return;
            }

            IsRunning = false;
            StatusMessage = OpenVisionLanguageService.T("Shell.Status.Paused");
            _runtimeObservabilityJournal.Log("Simulation", $"Forced pause after internal error · {ShortCommandId(command)}");
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Forced run stop after internal error failed: " + ex); }
    }

    internal void HandleCommandException(Exception exception)
    {
        if (_disposed || _sessionCloseRequested || _simulationSession.IsShutdownRequested)
        {
            return;
        }

        StatusMessage = OpenVisionLanguageService.T("Shell.Status.CommandFailed");
        var snapshot = _simulationSession.Engine.CurrentSnapshot;
        var detail = $"{exception.GetType().Name}: {exception.Message}";
        _runtimeObservabilityJournal.Append(
            snapshot.SimulationTime,
            "Error",
            detail,
            snapshot.TickIndex,
            new SimulationOperationalDiagnostic(
                DateTimeOffset.UtcNow,
                SimulationOperationalDiagnosticKind.RuntimeMessage,
                SimulationLogSeverity.Alarm,
                "MachineStudio",
                "CommandFailed",
                detail,
                snapshot.TickIndex,
                snapshot.SimulationTime,
                "Error",
                Operation: nameof(HandleCommandException),
                ExceptionType: exception.GetType().FullName,
                ExceptionMessage: exception.Message,
                ProjectId: CurrentProject.Id,
                SessionId: _projectLifecycle.SessionId,
                RuntimeGeneration: snapshot.RuntimeGeneration,
                ExceptionDetail: exception.ToString()));
        _runTools?.RefreshDiagnostics();
    }

    internal static string ShortCommandId(SimulationCommand command) =>
        ShortCommandId(command.CommandId);

    private static string ShortCommandId(string commandId) =>
        $"CMD-{commandId[..8].ToUpperInvariant()}";

    private static string ShortHash(string hash) =>
        hash.Length <= 12 ? hash : hash[..12];

    #endregion

    #region Shutdown And Dispose

    internal Task<RuntimeShutdownResult> ShutdownAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        _sessionParticipants.InvalidatePendingCommands();
        return _simulationSession.ShutdownAsync(timeout ?? RuntimeShutdownTimeout, cancellationToken);
    }

    internal async Task<SimulationSessionCloseResult> RequestCloseAsync(TimeSpan? timeout = null)
    {
        var duration = timeout ?? RuntimeShutdownTimeout;
        var result = await _simulationSession.RequestCloseAsync(duration);
        if (!result.IsApproved) return result;
        try
        {
            await RunHistory.RecordingCompletion.WaitAsync(duration);
            if (RunHistory.HasPendingSaves) return new(SimulationSessionCloseOutcome.ShutdownIncomplete, result.Shutdown);
            return result;
        }
        catch (Exception exception)
        {
            return new(SimulationSessionCloseOutcome.ShutdownIncomplete, result.Shutdown, exception);
        }
    }

    async Task<bool> IShellCloseHost.RequestCloseAsync()
    {
        var result = await RequestCloseAsync().ConfigureAwait(true);
        if (!result.IsApproved)
        {
            PresentCloseResult(result);
        }

        return result.IsApproved;
    }

    internal void PresentCloseResult(SimulationSessionCloseResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (_disposed
            || result.IsApproved
            || result.Outcome == SimulationSessionCloseOutcome.UnsavedChangesRejected)
        {
            return;
        }

        var status = result.Outcome switch
        {
            SimulationSessionCloseOutcome.ShutdownIncomplete => OpenVisionLanguageService.T(
                "Shell.ShutdownIncomplete",
                "실행 증거가 완결되지 않아 종료를 취소했습니다.",
                "Close was cancelled because runtime evidence is incomplete."),
            SimulationSessionCloseOutcome.ShutdownTimedOut => OpenVisionLanguageService.T(
                "Shell.ShutdownTimedOut",
                "실행 종료 시간이 초과되어 창을 닫지 않았습니다.",
                "Close was cancelled because runtime shutdown timed out."),
            SimulationSessionCloseOutcome.ShutdownFaulted => OpenVisionLanguageService.T(
                "Shell.ShutdownFaulted",
                "실행 종료 중 오류가 발생해 창을 닫지 않았습니다.",
                "Close was cancelled because runtime shutdown failed."),
            _ => OpenVisionLanguageService.T(
                "Shell.CloseFailed",
                "종료를 완료하지 못했습니다.",
                "The session could not be closed.")
        };
        StatusMessage = status;
        var detail = result.Shutdown?.Stage is { } stage
            ? $"{status} · stage={stage}"
            : result.Exception is { } exception
                ? $"{status} · {exception.Message}"
                : status;
        _runtimeObservabilityJournal.Log("Runtime", detail);
    }

    internal void PresentCloseFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (_disposed)
        {
            return;
        }

        StatusMessage = OpenVisionLanguageService.T(
            "Shell.CloseFailed",
            "종료를 완료하지 못했습니다.",
            "The session could not be closed.");
        _runtimeObservabilityJournal.Log("Runtime", $"Close failed · {exception.Message}");
    }

    void IShellCloseHost.PresentCloseFailure(Exception exception) => PresentCloseFailure(exception);

    private void SetSessionCloseAdmission(bool isRequested)
    {
        if (_sessionCloseRequested == isRequested)
        {
            return;
        }

        _sessionCloseRequested = isRequested;
        InspectionLink?.SetCloseRequested(isRequested);
        _manualEquipment.SetSessionCloseAdmission(isRequested);
        _camera.SetSessionCloseAdmission(isRequested);
        if (isRequested)
        {
            _sessionParticipants.InvalidatePendingCommands();
            _runEvidence?.CancelBatch();
            _sessionParticipants.Cancel();
        }

        OnPropertyChanged(nameof(IsSessionCloseRequested));
        OnPropertyChanged(nameof(CanNavigateSequenceUnits));
        InvalidateCommands();
    }


    private void DisposeShellResources()
    {
        _toastTimer?.Stop();
        _forcedKeptTimer?.Stop();
        _responseWaitTimer?.Stop();
        RunHistory.Runs.CollectionChanged -= OnRunCaptureCatalogChanged;
        RunHistory.PropertyChanged -= OnRunHistorySessionRunChanged;
        _camera.Frames.SelectionChanged -= OnCaptureFrameSelectionChanged;
        DisposeLessons();
        StopInspectionTrials();
        RunResultSummary.Dispose();
        RunHistory.Dispose();
        _manualEquipment.Dispose();
        ImageTools?.ResetDocument();
        _camera.RoiPreview.PropertyChanged -= OnRoiPreviewPropertyChanged;
        _camera.Dispose();
        _selectionSynchronization.Dispose();
        _recipeAuthoring?.Dispose();
        DigitalIo.Dispose();
        FaultManager.PropertyChanged -= OnFaultEditingAvailabilityChanged;
        FaultManager.Dispose();
        RuntimeDebugger.Dispose();
        if (RecipeGallery is { } gallery)
        {
            gallery.PropertyChanged -= OnRecipeGalleryPropertyChanged;
            gallery.Dispose();
        }
        _layoutAuthoring.Dispose();
        Layout.Dispose();
        SequencePlayback.Dispose();
        SequenceEditor.Dispose();
        _runEvidence?.Dispose();
        DisposeInspectionLink();
        _projectDiagnostics.Dispose();
        _timingChart?.Dispose(); // 모듈 차트의 언어 변경 구독을 푼다(만든 적이 없으면 만들지 않는다).
    }

    private void DetachShellEventHandlers()
    {
        _shellNavigation.PropertyChanged -= OnShellNavigationPropertyChanged;
        _shellNavigation.PropertyChanged -= OnInspectionWorkspaceReveal;
        _shellNavigation.LanguageChanged -= OnLanguageChanged;
        _shellNavigation.Dispose();
        _manualEquipment.PropertyChanged -= OnManualEquipmentPropertyChanged;
        _camera.PropertyChanged -= OnCameraPropertyChanged;
        _camera.PresentationNotificationsRaised -= OnCameraPresentationNotificationsRaised;
        _selectionSynchronization.ClearEditors();
        _selectionSynchronization.PropertyChanged -= OnSelectionSynchronizationPropertyChanged;
        Layout.PropertyChanged -= OnEquipmentLibraryLayoutPropertyChanged;
        Layout.PropertyChanged -= OnLayoutSelectionChangedForDeviceRows;
        Layout.Items.CollectionChanged -= OnLayoutItemsChangedForDeviceRows;
        PropertyChanged -= OnLineFormInputChanged;
        SimulationWorkspace.PropertyChanged -= OnSimulationWorkspacePropertyChanged;
        RuntimeDebugger.Alarms.CollectionChanged -= OnBottomAlertStateChanged;
        DigitalIo.Signals.CollectionChanged -= OnSceneIoTagSignalsChanged;
        UnsubscribeSceneIoTagSignals();
        if (_recipeAuthoring is { } authoring)
        {
            authoring.Connections.DryRun.PropertyChanged -= OnBottomAlertStateChanged;
            authoring.DetachEventHandlers();
            authoring.ProcessPlanReview.PropertyChanged -= OnProcessPlanReviewPropertyChanged;
            authoring.Playback.PropertyChanged -= OnDryRunPlaybackPropertyChanged;
        }
        SequenceEditor.PropertyChanged -= OnSequenceEditorPropertyChanged;
        SequenceEditor.DefinitionChanged -= OnSequenceDefinitionChanged;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (ReferenceEquals(IdPreviewHost.Current, _idPreviewHost)) IdPreviewHost.Current = null;
        InspectionLink?.CancelSuspendedWizard();
        EquipmentObservation.Close();
        _conveyorTransfer.Cancel();
        _runTools?.Dispose();
        Layout.IsEditable = false;
        _sessionParticipants.InvalidatePendingCommands();
        _captureGeneration?.Dispose();
        DetachShellEventHandlers();
        _simulationSession.BeginDispose(RuntimeShutdownTimeout, _disposeShellResourcesCallback);
    }

    #endregion
}
