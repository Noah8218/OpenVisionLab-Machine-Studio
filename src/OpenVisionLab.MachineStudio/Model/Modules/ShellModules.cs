using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Verification;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.MachineStudio.ViewModel.Simulation;

namespace OpenVisionLab.MachineStudio;

/// <summary>
/// 본체 화면 안의 빈 자리를 채우는 모듈. 모듈은 앱 본체를 직접 참조하고, 본체는 이 파일의 자리만 안다.
/// </summary>
internal interface IShellViews
{
    /// <summary>자리 이름에 맞는 새 화면. 모르는 이름이면 null.</summary>
    FrameworkElement? CreateView(string slot);
}

/// <summary>모듈 화면 하나가 들어가는 자리. 맡은 모듈이 없으면 자리를 차지하지 않는다. DataContext는 놓인 곳의 것을 물려받는다.</summary>
public class ModuleSlot : ContentControl
{
    private string _slot = string.Empty;

    public ModuleSlot()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    public string Slot
    {
        get => _slot;
        set
        {
            _slot = value;
            Content = MachineModules.Current.GetAll<IShellViews>().Select(views => views.CreateView(value)).FirstOrDefault(view => view is not null);
            if (Content is null) SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
        }
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // 채울 모듈이 없으면 화면 상태 바인딩이 자리를 다시 펼치지 못하게 한다.
        if (e.Property == VisibilityProperty && Content is null && _slot.Length > 0 && e.NewValue is Visibility.Visible)
            SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
    }
}

/// <summary>맡은 모듈이 올라오지 않았으면 그 요소를 숨긴다. 값은 모듈 ID의 끝 이름이다(openvisionlab.verification → verification).</summary>
public static class ModuleGate
{
    public static readonly DependencyProperty ModuleProperty = DependencyProperty.RegisterAttached("Module", typeof(string), typeof(ModuleGate), new PropertyMetadata(null, OnModuleChanged));

    public static string? GetModule(DependencyObject element) => (string?)element.GetValue(ModuleProperty);
    public static void SetModule(DependencyObject element, string? value) => element.SetValue(ModuleProperty, value);

    internal static bool IsLoaded(string name) => name switch
    {
        "sequenceediting" => MachineModules.Current.Has<ISequenceEditingShellModule>(),
        "conditions" => MachineModules.Current.Has<IConditionsShellModule>(),
        "history" => MachineModules.Current.Has<IHistoryShellModule>(),
        "diagnostics" => MachineModules.Current.Has<IDiagnosticsShellModule>(),
        "verification" => MachineModules.Current.Has<IVerificationShellModule>(),
        "authoring" => MachineModules.Current.Has<IAuthoringShellModule>(),
        _ => MachineModules.Current.Loaded.Any(module => module.Id == "openvisionlab." + name)
    };

    /// <summary>값의 모듈이 올라왔으면 그 요소를 숨긴다. 모듈이 없는 판에서만 보이는 대체 요소에 쓴다.</summary>
    public static readonly DependencyProperty WithoutProperty = DependencyProperty.RegisterAttached("Without", typeof(string), typeof(ModuleGate), new PropertyMetadata(null, OnWithoutChanged));

    public static string? GetWithout(DependencyObject element) => (string?)element.GetValue(WithoutProperty);
    public static void SetWithout(DependencyObject element, string? value) => element.SetValue(WithoutProperty, value);

    private static void OnWithoutChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement element || e.NewValue is not string name || !IsLoaded(name)) return;
        Hide();
        element.Initialized += (_, _) => Hide();
        element.Loaded += (_, _) => Hide();

        void Hide() => element.Visibility = Visibility.Collapsed;
    }

    private static void OnModuleChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement element || e.NewValue is not string name || IsLoaded(name)) return;
        Hide();
        // XAML에서 뒤에 적은 Visibility 바인딩이 숨김을 덮어쓰지 않게 한 번 더 정한다.
        element.Initialized += (_, _) => Hide();
        element.Loaded += (_, _) => Hide();

        void Hide() => element.Visibility = Visibility.Collapsed;
    }
}

/// <summary>레시피 연결 · 드라이런 · 검증 케이스를 만드는 모듈.</summary>
internal interface IVerificationShellModule
{
    IRecipeAuthoring CreateRecipeAuthoring(MainViewModel main);
    IVerificationCases CreateVerification(MainViewModel main);
    IRunEvidence CreateRunEvidence(MainViewModel main);
    IRunTools CreateRunTools(MainViewModel main);
}

/// <summary>시나리오 일괄 실행 · 명령 기록 · 통합 증거. 종료할 때 본체는 CancelBatch → ObserveBatchAsync로 작업이 끝났는지 확인한 뒤 Dispose한다.</summary>
internal interface IRunEvidence : IDisposable
{
    bool IsBatchRunning { get; }
    bool IsBatchCancellationRequested { get; }
    bool IsScenarioConfigurationEnabled { get; }
    Task? BatchTask { get; }
    Task<SimulationScenarioBatchParticipantResult> ObserveBatchAsync(TimeSpan timeout);
    void CancelBatch();
    void InvalidatePendingExecution();
    void Reset();
    void Restore();
    void PersistForProjectPath(string path);
    void NotifyRuntimeChanged();
    void Refresh();
    void InvalidateCommands();
    void RefreshLocalization();
}

/// <summary>조건별 일괄 실행 · 과제 측정 · I/O 태그 CSV · 지원 진단. object 속성은 화면 바인딩용이다.</summary>
internal interface IRunTools : IDisposable
{
    object ConditionBatch { get; }
    object TaskTimer { get; }
    object IoTagCsv { get; }
    object SupportDiagnostics { get; }
    string ConditionBatchStatusText { get; }
    bool IsConditionBatchRunning { get; }
    void StopConditionBatch();
    void RefreshDiagnostics();
    /// <summary>측정 중이면 이번 실행의 표식을, 아니면 null을 돌려준다.</summary>
    object? BeginTimedRun(MachineProjectDocument document);
    void MarkTimedRunStarted(object run, MachineProjectDocument document, string? runId, long generation);
    void MarkTimedRunCompleted(object run, MachineProjectDocument document, SimulationRunTerminal? terminal, bool completed);
    Task<bool> MeasureRecipeCreationAsync(Func<Task<bool>> create);
    void ObserveDocument(MachineProjectDocument document);
    void ObserveCamera(MachineProjectDocument document);
    /// <summary>본체 창에 대화상자와 마우스 관찰을 붙인다. 돌려준 값을 Dispose하면 뗀다.</summary>
    IDisposable AttachWindow(Window window, Func<double> scale);
}

internal interface IRecipeAuthoring : IDisposable
{
    IRecipeConnections Connections { get; }
    IDryRunPlayback Playback { get; }
    IProcessPlanReview ProcessPlanReview { get; }
    void ExitPlayback();
    void ResetPresentation();
    void InvalidateCommands();
    void DetachEventHandlers();
}

internal interface IRecipeConnections
{
    ISimulationReadiness DryRun { get; }
    bool IsEditable { get; set; }
    void Load(MachineProjectDocument project, string? selectedComponentId);
    void SetProjectRevision(long revision);
    void RefreshDefinitionPreservingProcessBlockPlan(string? selectedComponentId);
    void SynchronizeSelection(string? componentId);
    void RefreshLocalization();
}

internal interface ISimulationReadiness : INotifyPropertyChanged
{
    bool? ReadinessPassed { get; }
    bool IsReadinessStale { get; }
    string ReadinessStatusText { get; }
    string ReadinessDetailText { get; }
    ICommand ValidateSimulationReadinessCommand { get; }
}

internal interface IDryRunPlayback : INotifyPropertyChanged
{
    bool IsActive { get; }
    SceneSnapshotStore PlaybackSnapshots { get; }
}

internal interface IProcessPlanReview : INotifyPropertyChanged
{
    bool HasReturnContext { get; }
    string? ReturnStepId { get; }
    string ReviewPositionText { get; }
    ICommand ReturnToProcessPlanCommand { get; }
    ICommand PreviousStepCommand { get; }
    ICommand NextStepCommand { get; }
    void InvalidateCommands();
}

internal sealed record RetestCase(VerificationCase Case, string Title, string Expected, string Status);

internal interface IVerificationCases : INotifyPropertyChanged
{
    IReadOnlyList<RetestCase> RetestCases();
    Task<bool> RunRetestAsync(IReadOnlyList<string> ids, CancellationToken token);
    int TotalCount { get; }
    int PassedCount { get; }
    int AttentionCount { get; }
    bool HasRunCase { get; }
    Func<bool>? AutoOpenCauseCard { get; set; }
    void Refresh();
    void RefreshLocalization();
    void NotifyProjectRevision(long revision);
    IReadOnlyList<IdPreviewCase> PreviewCases();
    bool SelectCase(string id);
    bool HasAttentionCase { get; }
    void SelectFirstAttention();
}

internal enum StepDraftKind { BlockTemplate, SensorCommand }

internal enum UnitTool { CloneUnit, SaveBlueprint, BlueprintLibrary, FloorZone, SceneLayers, DeviceCatalog, ProcessTemplate }

/// <summary>장비 · 시퀀스 작성 도구를 만드는 모듈.</summary>
internal interface IAuthoringShellModule
{
    IAuthoringTools Create(MainViewModel main);
    /// <summary>스텝 묶음 · 연결 초안 창. 삽입은 창이 편집 1건으로 넣는다.</summary>
    void OpenStepDraft(StepDraftKind kind, Window? owner, SequenceEditorViewModel editor, SequenceStepEditorItem? anchor, SequenceInsertBranchPath path);
}

internal interface IAuthoringTools
{
    object ClickRecorder { get; }
    object GhostDraft { get; }
    /// <summary>적용하지 않은 클릭 기록이 있으면 안내하고 거짓. 레시피를 바꾸는 동작은 거짓이면 멈춘다.</summary>
    bool TryResolvePendingRecording();
    /// <summary>기록 중이면 장면에서 고른 장치를 기록하고 참.</summary>
    bool TryConsumeSceneClick(LayoutComponentDefinition part);
    void CancelRecording();
    /// <summary>기록 중이면 검토 창을 열고 참.</summary>
    bool TryReviewRecording(Window? owner);
    void OpenUnitTool(UnitTool tool, Window? owner);
    void ShowLatencyDemo(ContentControl host);
}

/// <summary>실행 기록 화면 모델을 만드는 함수. 인자는 RunHistoryViewModel 생성자와 같다.</summary>
internal delegate RunHistoryViewModel RunHistoryFactory(IRunRecordStore store, Func<MachineProjectDocument> project, Func<bool> canApply, Func<Action, Task> dispatch,
    Func<MachineRunRecord, IReadOnlyList<RunInspectionRecord>> inspections, Action<string> reportFailure, Action<RunCaptureRecord> openCameraSettings, Predicate<RunCaptureRecord> canOpenCameraSettings);

/// <summary>실행 기록에 비교 · 재실행 · 보관 장면을 더하는 모듈. 없으면 본체의 RunHistoryViewModel과 SessionResultsView를 쓴다.</summary>
internal interface IHistoryShellModule
{
    RunHistoryFactory Factory(MainViewModel main);
    /// <summary>만든 화면 모델을 본체 실행 · 화면 이동에 잇는다. 첫 기록이 들어오기 전에 부른다.</summary>
    void Connect(MainViewModel main);
}

/// <summary>이번 실행에만 쓰는 카메라 입력(저장 이미지 또는 기록된 시편 순서). 레시피 문서는 바꾸지 않는다.</summary>
internal interface IRunInputOverride
{
    string RunLabel { get; }
    string? MethodText => null;
    bool LocksFeedCount => false;
    int CameraCount { get; }
    object? ExecutionOptions { get; }
    MachineProjectDocument CreateRuntimeProject(MachineProjectDocument project);
}

/// <summary>결과 작업 공간 가운데 화면. 증거 탭 "RunEvidenceTabs"와 촬영 목록 "RunCaptureThumbnails"를 이름으로 찾을 수 있다.</summary>
internal interface IRunResultsView
{
    /// <summary>앱 시작 중에는 내용이 아직 없을 수 있다. 이름으로 찾기 전에 부른다.</summary>
    void EnsureContent();
    void FocusProductTrace();
}

internal static class ShellViews
{
    internal static FrameworkElement? Create(string slot) => MachineModules.Current.GetAll<IShellViews>().Select(views => views.CreateView(slot)).FirstOrDefault(view => view is not null);
}

/// <summary>설비 이상 · 실행 조건 · 촬영 조건 화면을 만드는 모듈. 없으면 본체의 기본 형식(이상 · 조건 없음)을 쓴다.</summary>
internal interface IConditionsShellModule
{
    IFaultManager CreateFaults(Func<Machine.Simulation.Commands.SimulationCommand, bool, Task<Machine.Simulation.Commands.SimulationCommandResult>> dispatch, Func<MachineProjectDocument> project, Func<long> revision);
    IExecutionConditionsEditor CreateExecutionConditions(
        MachineLayoutViewModel layout,
        Func<MachineProjectDocument> project,
        Func<long> revision,
        Func<MachineProjectDocument, long, bool, (Machine.Simulation.Engine.SimulationRuntimeConfiguration? Configuration, string Error)> compile,
        Func<bool> canEdit,
        StudioUiPreferenceStore preferences,
        Action applied);
    IRunTests CreateRunTests(MainViewModel main);
    bool HasFaults(Machine.Simulation.Snapshots.SimulationSnapshot snapshot);
    bool HasFaults(SimulationRunTerminal terminal);
    IReadOnlySet<string> GetFaultedDigitalInputs(Machine.Simulation.Snapshots.SimulationSnapshot snapshot);
    bool IsCylinderTravelBlocked(Machine.Simulation.Snapshots.SimulationSnapshot snapshot, string componentId);
    IEnumerable<(string Key, string Target, string State, string RecoveryKey)> GetFaultAlarms(Machine.Simulation.Snapshots.SimulationSnapshot snapshot, MachineProjectDocument? project);
    string? GetEquipmentFaultState(Machine.Simulation.Snapshots.SimulationSnapshot snapshot, LayoutItem item, MachineProjectDocument project);
    IConditionScenarioPresentation DescribeScenario(Machine.Simulation.Snapshots.SimulationSnapshot? snapshot);
    IReadOnlyList<SimulationScenarioTargetOption> GetScheduledFaultTargets(Machine.Simulation.Snapshots.SimulationSnapshot snapshot, SimulationWorkspaceViewModel workspace);
    /// <summary>촬영 조건 편집(실험 · 데이터 › 촬영 조건). 적용은 applyChange 안에서 레시피에 쓰고 definitionChanged를 부른다.</summary>
    ICaptureConditions CreateCaptureConditions(Func<MachineProjectDocument> project, Func<bool> canEdit, Func<Action, bool> applyChange, Action definitionChanged);
}

/// <summary>촬영 조건 편집 화면 모델. 조건 모듈이 없으면 없다(공개판에는 촬영 조건 편집이 없다).</summary>
internal interface ICaptureConditions : INotifyPropertyChanged
{
    /// <summary>지금 새 조건을 더할 수 있는지(편집 가능 상태).</summary>
    bool CanAdd { get; }
    /// <summary>마지막 적용 · 거부 결과 문구. 바뀌면 이미지 세트에서 시작한 조건 입력을 끝낸다.</summary>
    string StatusText { get; }
    void InvalidateCommands();
    void RefreshLocalization();
    void ReloadIfSourceChanged();
    bool AddConditionFromDefinition(CaptureConditionDefinition definition);
}

internal interface IMaterialHandlingShellModule
{
    MaterialPositionSettingsViewModel CreatePositionDraft(MachineLayoutDefinition layout, LayoutComponentDefinition component,
        IReadOnlyList<MachineUnitDefinition> units, MachineProjectDocument project);
    IReadOnlyList<EquipmentUnitSlotItem> DescribePositions(Machine.Simulation.Snapshots.SimulationSnapshot snapshot, int? runNumber);
    IReadOnlyList<(double X, double Y, double Width)> DescribeBufferMarkers(LayoutComponentDefinition? component, double rotation, double width);
}

internal interface IMaterialSlotEditorView
{
    void OpenReceivingTargets(MaterialPositionSettingsViewModel position);
}

internal interface IRunTests
{
    void Refresh();
}

/// <summary>실험 · 데이터 화면. 이미지 세트에서 촬영 조건을 더할 때 본체가 이 화면으로 옮겨 온다.</summary>
internal interface IExperimentWorkspace
{
    void EnsureContent();
    void AddConditionWhenReady(ICaptureConditions owner, MachineProjectDocument project, Func<bool> isCurrent, Action onAdded);
    void BeginImageSetConditionEntry();
    void EndImageSetConditionEntry();
}

/// <summary>하단 패널(사건 · 알람 · 스텝 표 · 라이브 I/O)과 알람 띠를 만드는 모듈. 없으면 하단 패널 자체가 없다.</summary>
/// <summary>외부 트리거 대기 띠. 셸은 편집 잠금 · 실행 상태가 바뀔 때 다시 계산을 요청만 한다.</summary>
internal interface IExternalTriggerBand
{
    void Refresh();
}

internal interface IDiagnosticsShellModule
{
    RuntimeAlarmBandViewModel CreateAlarmBand(MainViewModel main, ICommand navigateToCause);
    DeviceStepMatrixViewModel CreateDeviceStepMatrix();
    /// <summary>외부 트리거 대기 띠(자리 shell.external-trigger). send는 라이브 I/O 강제, setAutoTrigger는 셸의 자동 트리거 설정(레시피 수정 1건)이다.</summary>
    IExternalTriggerBand CreateExternalTriggerBand(MainViewModel main, Func<Machine.Simulation.Commands.SimulationCommand, Task> send, Func<bool> isEditLocked, Func<bool, bool> setAutoTrigger);
}

internal interface IJournalView
{
    bool IsInline { get; set; }
    void EnsureContent();
    /// <summary>내용이 있으면 바로, 없으면 만든 직후에 실행한다.</summary>
    void WhenContentCreated(Action action);
    object? FindName(string name);
}

/// <summary>하단 패널 자리. 진단 모듈이 없으면 늘 접혀 있다. 배치(행 · 폭 · 여백)는 셸이 이 요소에 정한다.</summary>
public sealed class JournalHost : ModuleSlot
{
    private bool _isInline;

    public JournalHost() => Slot = "diagnostics.journal";

    internal IJournalView? View => Content as IJournalView;

    public bool IsInline
    {
        get => _isInline;
        set { _isInline = value; if (View is { } view) view.IsInline = value; }
    }

    internal void EnsureContent() => View?.EnsureContent();
    internal void WhenContentCreated(Action action) => View?.WhenContentCreated(action);
    /// <summary>패널 화면 안의 요소를 이름으로 찾는다. 만들기 전이거나 모듈이 없으면 null.</summary>
    internal object? FindPart(string name) => View?.FindName(name);
}

/// <summary>시퀀스 보기 · 스텝 직접 편집 모듈. 없으면 2. 시퀀스 편집 단계, 1단계 [스텝] 목록, 스텝 넣기 창이 없다. 자동 생성은 본체가 한다.</summary>
internal interface ISequenceEditingShellModule
{
    void ShowStepTemplateDialog(FrameworkElement source);
    /// <summary>열린 스텝 넣기 창이 있으면 앞으로 가져오고 true.</summary>
    bool ActivateOpenStepInsert();
    void OpenStepInsert(Window owner, SequenceStepInsertPopupViewModel model);
    void OpenStepInsertPosition(Window owner, StepInsertPositionViewModel model);
    bool OpenStepMenu(Window owner, SequenceStepEditorItem step);
    void ShowStepProperties(Window owner, SequenceEditorViewModel editor, SequenceStepEditorItem step, bool focusName);
    View.Sequence.ISequenceEditCard CreateEditCard();
    /// <summary>2. 시퀀스 편집 도킹 칸(표 · 3D · 트랙). flow는 장면 문서의 흐름도 자리 안 화면이다.</summary>
    (FrameworkElement Table, FrameworkElement Tracks) CreateDockParts(FrameworkElement flow, FrameworkElement scene);
    /// <summary>2. 시퀀스 편집의 3D 미니맵 담당. 셸 창마다 하나.</summary>
    ISequenceMinimap CreateMinimap(View.Shell.ShellWindow shell);
}

/// <summary>2. 시퀀스 편집 작업 공간 화면(자리 sequence.workspace). 도킹 셸이 3D 표면과 흐름도를 떼어 칸으로 만든다.</summary>
internal interface ISequenceWorkspaceView
{
    Grid Root { get; }
    FrameworkElement Surface { get; }
    FrameworkElement Splitter { get; }
    FrameworkElement? Flow { get; }
}

/// <summary>3D 칸을 흐름도 위 미니맵으로 접고 펴는 담당. 셸은 단계 전환 · 기본 배치 · 칸 보임 변화만 알린다.</summary>
internal interface ISequenceMinimap
{
    bool IsActive { get; }
    void Enter();
    void Exit(bool showPane, bool remember = true);
    /// <summary>단계 전환 · 배치 복원 뒤 저장한 미니맵 상태를 다시 건다.</summary>
    void ApplyPreference();
    void QueuePlacement();
    void OnPaneShown(string paneId, bool visible);
}
