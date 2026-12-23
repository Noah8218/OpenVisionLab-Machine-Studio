using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Devices;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal enum PlacementDecision { Cancel, Next, Apply }

internal sealed record PlacementReview(string Title, string Message, int Count);

/// <summary>
/// Owns layout editing commands, history, clipboard, and scene request routing.
/// MachineLayoutViewModel owns the selected items and gestures; the shell supplies
/// project/session facts and refreshes the other workspaces after an edit.
/// 시퀀스 자동 생성 명령을 기록 확정 경로로 연결한다.
/// </summary>
public sealed class LayoutAuthoringWorkspace : IDisposable
{
    private readonly MachineLayoutViewModel _layout;
    private readonly Action<string>? _onComponentAdded;
    private readonly Func<bool> _isSceneEditable;
    private readonly Func<bool> _isApplyingProject;
    private readonly Func<bool>? _isSequenceRunLocked;
    private readonly Func<bool>? _isCameraExitEditBlocked;
    private readonly Func<bool> _canExecuteSessionCommand;
    private readonly Func<bool> _resolvePendingPlacementDraft;
    private readonly Func<MachineProjectDocument> _projectProvider;
    private readonly Func<string?, UnitSequenceGenerationOutcome>? _generateSequences;
    private readonly Func<string?>? _sequenceGenerationUnitIdProvider;
    private readonly Func<UnitSequenceGenerationPreview, bool> _confirmSequenceGeneration;
    private readonly Func<string?, UnitSequenceGenerationPreview?> _previewSequences;
    private readonly Action<string> _setStatusMessage;
    private readonly Action<string, string?, Action?>? _showActionNotice;
    private readonly LayoutAuthoringHistoryViewModel _history;
    private readonly LayoutAuthoringMutationWorkflow _mutations;
    private readonly LayoutSelectionCommandWorkflow _selectionCommands;
    private readonly SceneViewportInteractionWorkflow _sceneInteraction;
    private bool _reviewingAlignment;
    private RelayCommand? _addLayoutComponentCommand;
    private RelayCommand? _addCameraNgExitCommand;
    private RelayCommand? _deleteLayoutComponentCommand;
    private RelayCommand? _sceneSelectionRequestedCommand;
    private RelayCommand? _sceneMoveRequestedCommand;
    private RelayCommand? _sceneMarqueeSelectionRequestedCommand;
    private RelayCommand? _sceneTransformRequestedCommand;
    private RelayCommand? _sceneLibraryComponentDropRequestedCommand;
    private RelayCommand? _nudgeLayoutComponentCommand;
    private RelayCommand? _alignLayoutSelectionCommand;
    private RelayCommand? _changeLayoutLayerOrderCommand;
    private RelayCommand? _generateUnitSequenceCommand;
    private RelayCommand? _turnOffSequenceGenerationCommand;
    private RelayCommand? _createLayoutGroupCommand;
    private RelayCommand? _ungroupLayoutSelectionCommand;

    internal LayoutAuthoringWorkspace(
        MachineLayoutViewModel layout,
        Func<MachineProjectDocument> projectProvider,
        Func<string?> selectedUnitIdProvider,
        Func<bool> isSceneEditable,
        Func<bool> isApplyingProject,
        Func<bool> canExecuteSessionCommand,
        Action markProjectChanged,
        Action updateRunToolAvailability,
        Action<string?> refreshDefinitionPresentation,
        Action notifyHostCommandsChanged,
        Action<string> setStatusMessage,
        Action<string, string> log,
        Action onDefinitionChanged,
        Func<IReadOnlyList<LayoutComponentDefinition>, IReadOnlyList<LayoutComponentRemovalImpact>, bool> confirmRemoval,
        Func<bool>? resolvePendingPlacementDraft = null,
        Action<string>? onComponentAdded = null,
        Func<string?, UnitSequenceGenerationOutcome>? generateSequences = null,
        Func<string?>? sequenceGenerationUnitIdProvider = null,
        Func<UnitSequenceGenerationPreview, bool>? confirmSequenceGeneration = null,
        Func<string?, UnitSequenceGenerationPreview?>? previewSequences = null,
        Func<bool>? isEditLocked = null,
        Action? notifyEditLocked = null,
        Action<string, string?, Action?>? showActionNotice = null,
        Func<TouchedSequencePrompt, TouchedSequenceChoice>? chooseTouchedSequence = null,
        Func<bool>? isSimulationViewLocked = null,
        Action? notifySimulationViewLocked = null,
        Action<string, string, DeviceStepMatrixTarget?>? showStepTableNotice = null,
        Action<string, string>? openStep = null,
        Func<ConveyorSnapCandidate, bool>? confirmConveyorSnap = null,
        Func<bool>? isSequenceRunLocked = null,
        Action<string, string, Action, DeviceStepMatrixTarget?>? showRepairAndStepTableNotice = null,
        Func<long>? projectRevision = null,
        Func<long>? displayRevision = null, Action<long>? restoreDisplayRevision = null,
        Action<string, string, Action, string, Action>? showCameraMountNotice = null,
        Func<bool>? isCameraExitEditBlocked = null)
    {
        _onComponentAdded = onComponentAdded;
        layout.StatusNotice = setStatusMessage;
        _confirmSequenceGeneration = confirmSequenceGeneration ?? (_ => false);
        _setStatusMessage = setStatusMessage;
        _showActionNotice = showActionNotice;
        _projectProvider = projectProvider ?? throw new ArgumentNullException(nameof(projectProvider));
        _previewSequences = previewSequences ?? (unitId => UnitSequenceGenerationWorkflow.Preview(_projectProvider(), unitId));
        _generateSequences = generateSequences;
        _sequenceGenerationUnitIdProvider = sequenceGenerationUnitIdProvider;
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _isSceneEditable = isSceneEditable ?? throw new ArgumentNullException(nameof(isSceneEditable));
        _isApplyingProject = isApplyingProject ?? throw new ArgumentNullException(nameof(isApplyingProject));
        _isSequenceRunLocked = isSequenceRunLocked;
        _isCameraExitEditBlocked = isCameraExitEditBlocked;
        _canExecuteSessionCommand = canExecuteSessionCommand ?? throw new ArgumentNullException(nameof(canExecuteSessionCommand));
        _resolvePendingPlacementDraft = resolvePendingPlacementDraft ?? (() => true);
        _history = new LayoutAuthoringHistoryViewModel(
            layout,
            projectProvider,
            isSceneEditable,
            isApplyingProject,
            markProjectChanged,
            updateRunToolAvailability,
            refreshDefinitionPresentation,
            notifyHostCommandsChanged,
            setStatusMessage,
            log,
            onDefinitionChanged,
            _resolvePendingPlacementDraft,
            generateSequences,
            showActionNotice,
            // R5J1 [컨베이어 넣기] · [배출 위치 넣기]와 R5V11 [카메라 넣기]는 라이브러리 클릭과 같은 벨트 기준 자리에 넣는다.
            kind => { if (_resolvePendingPlacementDraft()) _mutations!.TryAdd(true, kind, libraryAutoPlace: true); },
            chooseTouchedSequence ?? (_ => TouchedSequenceChoice.Close),
            fix =>
            {
                // 저절로 다시 만들지 않은 유닛: 사용자가 누르면 바뀌는 스텝을 보이는 확인 창을 거쳐 다시 만든다.
                if (fix.Kind == UnitGuidanceFixKind.ConfirmRegenerate) ConfirmAndGenerateUnitSequence(fix.UnitId);
                else if (fix.Kind == UnitGuidanceFixKind.NgExit) TryAddNgExit(fix.UnitId);
                else if (_resolvePendingPlacementDraft()) _mutations!.TryAddGuidanceFix(fix);
            },
            showStepTableNotice,
            showRepairAndStepTableNotice,
            unitId => _mutations!.TryAdd(true, LayoutComponentKind.Camera, cameraInputKind: NumericalCameraInputKind.Image2D,
                presetId: "camera2d", libraryAutoPlace: true, unitId: unitId),
            projectRevision, displayRevision, restoreDisplayRevision);
        ArrayPlacement = new LayoutArrayPlacementViewModel(_history,
            () => CanApplyDefinitionChange && _isSequenceRunLocked?.Invoke() != true && _layout.CanApplyBatchSettings
                && _layout.SelectionCount == 1 && !_layout.HasLockedSelection && _layout.SelectedItem?.Component is not null,
            () => _layout.SelectedComponentEditor?.HasPendingInspectorDraft == true || _isCameraExitEditBlocked?.Invoke() == true);
        _mutations = new LayoutAuthoringMutationWorkflow(
            layout,
            new LayoutComponentAuthoringService(),
            _history,
            projectProvider,
            selectedUnitIdProvider,
            isSceneEditable,
            isApplyingProject,
            markProjectChanged,
            updateRunToolAvailability,
            refreshDefinitionPresentation,
            setStatusMessage,
            log,
            confirmRemoval,
            showActionNotice,
            openStep) { ShowCameraMountNotice = showCameraMountNotice };
        _selectionCommands = new LayoutSelectionCommandWorkflow(layout, setStatusMessage);
        _sceneInteraction = new SceneViewportInteractionWorkflow(layout, (kind, x, y) => _mutations.TryAdd(kind, x, y, libraryAutoPlace: true, cardDefaultName: true), setStatusMessage, isEditLocked, notifyEditLocked, showActionNotice, isSimulationViewLocked, notifySimulationViewLocked, confirmConveyorSnap);
        // R485: 속성 편집기가 새로 만들어질 때마다 토스트와 다른 부품의 화면 항목 찾기를 이어 준다.
        _editorWiring = (_, e) =>
        {
            if (e.PropertyName == nameof(MachineLayoutViewModel.SelectedItem)) ArrayPlacement.IsExpanded = false;
            if (e.PropertyName is nameof(MachineLayoutViewModel.SelectionCount) or nameof(MachineLayoutViewModel.HasLockedSelection)
                or nameof(MachineLayoutViewModel.IsEditable) or nameof(MachineLayoutViewModel.HasSelectedRowDraft)) ArrayPlacement.Refresh();
            if (e.PropertyName == nameof(MachineLayoutViewModel.SelectedComponentEditor)) WireEditor(showActionNotice);
            if (e.PropertyName == nameof(MachineLayoutViewModel.AutoConnectDefaultSteps)) _layout.SelectedComponentEditor?.RefreshCameraExits();
            if (e.PropertyName == nameof(MachineLayoutViewModel.HasLockedSelection))
            {
                _deleteLayoutComponentCommand?.RaiseCanExecuteChanged();
                _nudgeLayoutComponentCommand?.RaiseCanExecuteChanged();
                _alignLayoutSelectionCommand?.RaiseCanExecuteChanged();
            }
        };
        layout.PropertyChanged += _editorWiring;
        WireEditor(showActionNotice);
    }

    public ICommand AddLayoutComponentCommand => _addLayoutComponentCommand ??=
        CreateCommand(parameter => AddLayoutComponent(parameter, libraryAutoPlace: false), _ => CanEdit);

    public ICommand AddCameraNgExitCommand => _addCameraNgExitCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is not LayoutComponentEditorViewModel editor || !CanAddCameraNgExit(editor)) return;
        editor.RefreshCameraExits();
        if (editor.CameraExits?.CanSeparate == true && TryAddNgExit(editor.UnitId))
            _layout.Select(editor.Id, singleDevice: true);
    }, CanAddCameraNgExit);

    private bool CanAddCameraNgExit(object? parameter) =>
        parameter is LayoutComponentEditorViewModel { CameraExits.CanSeparate: true, HasPendingInspectorDraft: false } editor
        && ReferenceEquals(editor, _layout.SelectedComponentEditor) && _layout.SelectionCount == 1 && !_layout.HasLockedSelection
        && CanApplyDefinitionChange && _isSequenceRunLocked?.Invoke() != true && _isCameraExitEditBlocked?.Invoke() != true;

    internal void AddComponentFromEquipmentMenu(object? parameter, string? feedConveyorId)
    {
        if (AddLayoutComponentCommand.CanExecute(parameter))
            AddLayoutComponent(parameter, libraryAutoPlace: true, feedConveyorId, equipmentMenu: true, cardDefaultName: true);
    }

    public ICommand DeleteLayoutComponentCommand => _deleteLayoutComponentCommand ??=
        CreateCommand(
            _ => { if (!_layout.HasLockedSelection) _mutations.TryRemoveSelected(); },
            _ => CanEdit && !_layout.HasLockedSelection && _layout.HasSelection && _layout.SelectedItems.All(item => item.Component is not null));

    internal bool TryRemoveUnusedExit(string id) => CanEdit && _resolvePendingPlacementDraft() && _mutations.TryRemoveUnusedExit(id);

    public ICommand SceneSelectionRequestedCommand => _sceneSelectionRequestedCommand ??=
        CreateCommand(_sceneInteraction.HandleSelection);

    public ICommand SceneMoveRequestedCommand => _sceneMoveRequestedCommand ??= new RelayCommand(
        parameter =>
        {
            // Pointer drags use the edit gate in HandleMove before they can modify the layout.
            if (parameter is SceneMoveRequest { Action: not SceneViewportMoveAction.MoveBy } || _resolvePendingPlacementDraft())
                _sceneInteraction.HandleMove(parameter);
        },
        _ => _canExecuteSessionCommand(),
        useCommandManagerRequery: false);

    public ICommand SceneMarqueeSelectionRequestedCommand => _sceneMarqueeSelectionRequestedCommand ??=
        CreateCommand(_sceneInteraction.HandleMarqueeSelection);

    public ICommand SceneTransformRequestedCommand => _sceneTransformRequestedCommand ??=
        CreateCommand(_sceneInteraction.HandleTransform);

    public ICommand SceneLibraryComponentDropRequestedCommand => _sceneLibraryComponentDropRequestedCommand ??=
        CreateCommand(_sceneInteraction.HandleLibraryComponentDrop);

    public ICommand NudgeLayoutComponentCommand => _nudgeLayoutComponentCommand ??=
        CreateCommand(_selectionCommands.Nudge, _ => CanEdit && !_layout.HasLockedSelection && _layout.SelectedItem?.Component is not null);

    public ICommand AlignLayoutSelectionCommand => _alignLayoutSelectionCommand ??=
        CreateCommand(_selectionCommands.Align, _ => CanEdit && !_layout.HasLockedSelection && _layout.HasMultipleSelection);

    public ICommand ChangeLayoutLayerOrderCommand => _changeLayoutLayerOrderCommand ??=
        CreateCommand(
            _selectionCommands.ChangeLayerOrder,
            parameter => CanEdit &&
                parameter is string value &&
                Enum.TryParse(value, out LayoutLayerOrder order) &&
                _layout.CanChangeSelectionLayerOrder(order));

    public ICommand GenerateUnitSequenceCommand => _generateUnitSequenceCommand ??=
        CreateCommand(
            _ => ConfirmAndGenerateUnitSequence(_sequenceGenerationUnitIdProvider?.Invoke()),
            _ => CanEdit && _generateSequences is not null && _sequenceGenerationUnitIdProvider?.Invoke() is not null);

    public ICommand TurnOffSequenceGenerationCommand => _turnOffSequenceGenerationCommand ??=
        CreateCommand(
            _ => TryTurnOffSequenceGeneration(_sequenceGenerationUnitIdProvider?.Invoke()),
            _ => CanEdit && FindSequenceGeneration(_sequenceGenerationUnitIdProvider?.Invoke())?.Enabled == true);

    // 배치 그룹(UI 연결은 다음 묶음). 만들기 명령의 매개변수는 그룹 이름(비면 "그룹 n").
    public ICommand CreateLayoutGroupCommand => _createLayoutGroupCommand ??=
        CreateCommand(parameter => _mutations.TryCreateGroup(parameter as string), _ => CanEdit && _layout.CanCreateGroup);

    public ICommand UngroupLayoutSelectionCommand => _ungroupLayoutSelectionCommand ??=
        CreateCommand(_ => _mutations.TryUngroupSelected(), _ => CanEdit && _layout.CanUngroup);

    public bool TryCreateLayoutGroup(string? name = null) =>
        _canExecuteSessionCommand() && _resolvePendingPlacementDraft() && _mutations.TryCreateGroup(name);

    public bool TryUngroupLayoutSelection() =>
        _canExecuteSessionCommand() && _resolvePendingPlacementDraft() && _mutations.TryUngroupSelected();

    public bool TryRenameLayoutGroup(string groupId, string? name) =>
        _canExecuteSessionCommand() && _resolvePendingPlacementDraft() && _mutations.TryRenameGroup(groupId, name);

    // History retains its existing editable/project-application admission policy.
    internal IReadOnlyList<string> EditNames(bool redo) => _history.EditNames(redo);
    public ICommand UndoLayoutEditCommand => _history.UndoCommand;
    public ICommand RedoLayoutEditCommand => _history.RedoCommand;
    public ICommand UndoLayoutEditKeyCommand => _history.UndoKeyCommand;
    public ICommand RedoLayoutEditKeyCommand => _history.RedoKeyCommand;
    public ICommand CopyLayoutSelectionCommand => _history.CopyCommand;
    public ICommand DuplicateLayoutSelectionCommand => _history.DuplicateCommand;
    public LayoutArrayPlacementViewModel ArrayPlacement { get; }
    public ICommand PasteLayoutSelectionCommand => _history.PasteCommand;

    private bool CanEdit => _isSceneEditable() && !_isApplyingProject();

    /// <summary>모듈 편집 창구(IStudioEditing.CanEdit)가 묻는 값: TryApplyDefinitionChange가 받아 줄 상태인지.</summary>
    internal bool CanApplyDefinitionChange => CanEdit && _canExecuteSessionCommand();

    internal event Action<string>? ExplicitSequenceGenerated;

    public bool TryAddComponent(LayoutComponentKind kind, double? worldX = null, double? worldY = null, NumericalCameraInputKind? cameraInputKind = null, string? presetId = null, string? name = null, bool libraryAutoPlace = false, StepInsertPosition? stepPosition = null, Action<string>? onAdded = null) =>
        _resolvePendingPlacementDraft() && _mutations.TryAdd(kind, worldX, worldY, cameraInputKind, onAdded: onAdded, presetId: presetId, name: name, libraryAutoPlace: libraryAutoPlace, stepPosition: stepPosition);

    internal bool TryAddEquipmentPaletteComponent(LayoutComponentKind kind, double? worldX, double? worldY,
        NumericalCameraInputKind? cameraInputKind, string? presetId, string? name, Action<string>? onAdded, LayoutComponentDefinition? inspectionBelt = null) =>
        _resolvePendingPlacementDraft() && _mutations.TryAdd(true, kind, worldX, worldY, cameraInputKind, onAdded: onAdded,
            presetId: presetId, name: name, libraryAutoPlace: true, paletteQuickAdd: true,
            unitId: inspectionBelt?.UnitId, inspectionBelt: inspectionBelt);

    internal bool TryRunAsOneEdit(Action change) => _history.TryCommitBundle(change);

    internal bool TryConnectConveyors(ConveyorHandoffPlan plan)
    {
        var project = _projectProvider();
        var receiver = project.Stations.SelectMany(s => s.Units).FirstOrDefault(u => u.Id == plan.ReceiverId);
        return receiver is not null && _canExecuteSessionCommand() && plan.IsCurrent(project) &&
            _history.TryCommitSequenceEdit(() => plan.Apply(project), OpenVisionLanguageService.T("Layout.Handoff.Link"), receiver);
    }

    internal bool TryCommitSequenceEdit(Action change) => TryCommitSequenceEdit(change, null);

    internal bool TryCommitSequenceEdit(Action change, string? name) =>
        _canExecuteSessionCommand() && _history.TryCommitSequenceEdit(change, name);
    private UnitGoalEditorViewModel? _goalEditor;

    /// <summary>선택한 유닛의 검증 목표 편집(spec5 R5D0b). 반영은 TryApplyDefinitionChange 한 건이라 실행 취소 한 번으로 되돌린다.</summary>
    public UnitGoalEditorViewModel GoalEditor => _goalEditor ??= new(_layout, () => _projectProvider(), () => _layout.ActiveUnitId, TryApplyDefinitionChange);

    // 메서드 그룹으로 Func/Action 대리자에 넘기는 호출부(GoalEditor 등)가 있어 선택 매개변수 대신 오버로드로 둔다.
    internal bool TryApplyDefinitionChange(Action change) => TryApplyDefinitionChange(change, includeStations: false);

    internal bool TryApplyCameraGridDirection(CameraCaptureGridCorrection correction, Func<UnitSequenceGenerationOutcome>? generate, out bool definitionRefreshed)
    {
        definitionRefreshed = false;
        if (!CanEdit || !_canExecuteSessionCommand() ||
            _layout.Definition?.Components.FirstOrDefault(part => part.Id == correction.AxisComponentId) is not { } axis) return false;

        var before = _history.CaptureCurrentState(refresh: true);
        var sequenceBefore = _history.CaptureSequences();
        axis.Transform.RotationDegrees = correction.CorrectedRotation;
        if (generate is null) _history.CommitWithoutGeneration(before, sequenceBefore);
        else _history.Commit(before, sequenceBefore, generate);
        definitionRefreshed = _history.LastGenerationOutcome is { ChangedUnitIds.Count: > 0 };
        return true;
    }

    internal Func<Action>? PrepareCameraRestore
    {
        set => _history.PrepareCameraRestore = value;
    }

    internal bool TryApplyCameraSetting(Action change)
    {
        if (!CanEdit || !_canExecuteSessionCommand()) return false;
        var before = _history.CaptureCurrentState(refresh: true);
        var sequences = _history.CaptureSequences();
        change();
        _history.CommitWithoutGeneration(before, sequences);
        return true;
    }

    /// <summary>includeStations가 true이면 스테이션 · 유닛 목록까지 되돌리기 상태에 담는다(유닛 추가용).</summary>
    internal bool TryApplyDefinitionChange(Action change, bool includeStations, Func<string?>? noticeAfterCommit = null, Func<bool>? confirm = null, bool includeInputs = false)
    {
        if (!CanEdit || !_canExecuteSessionCommand()) return false;
        if (confirm is not null && !confirm()) return false;
        var before = _history.CaptureCurrentState(refresh: true, includeStations);
        var sequenceBefore = _history.CaptureSequences(); // change()가 시퀀스 생성 상태를 바꿔도 실행 취소가 변경 전 상태로 돌아가게 한다.
        var automaticRunBefore = LayoutEditHistory.CaptureAutomaticRun(_projectProvider());
        var inputs = includeInputs ? InspectionInputMembership.Capture(_projectProvider()) : null;
        change();
        if (inputs is not null && !inputs.Matches(_projectProvider())) before = before with { Inputs = inputs };
        // change()가 자동 실행 정의를 바꿨으면(실행 전 점검의 [시퀀스를 자동 실행으로 정하기]) 변경 전 정의를 담아 실행 취소가 되돌린다. CommitCore가 변경 후 정의를 채운다.
        if (LayoutEditHistory.CaptureAutomaticRun(_projectProvider()) != automaticRunBefore) before = before with { AutomaticRunJson = automaticRunBefore };
        _history.Commit(before, sequenceBefore, noticeAfterCommit: noticeAfterCommit);
        return true;
    }

    /// <summary>
    /// 유닛 청사진 복제 · 바닥 구역처럼 스테이션 · 유닛 목록과 시퀀스를 통째로 더하거나 옮기는 변경을 기록 한 건으로 확정한다.
    /// 시퀀스 자동 생성을 돌리지 않으므로 복제한 스텝이 다시 만들어지지 않고 원본과 같은 순서로 남는다.
    /// </summary>
    internal bool TryApplyStationChangeWithoutGeneration(Action change, string? name = null)
    {
        if (!CanEdit || !_canExecuteSessionCommand()) return false;
        var before = _history.CaptureCurrentState(refresh: true, includeStations: true);
        var sequenceBefore = _history.CaptureSequences();
        var automaticRunBefore = LayoutEditHistory.CaptureAutomaticRun(_projectProvider());
        change();
        if (LayoutEditHistory.CaptureAutomaticRun(_projectProvider()) != automaticRunBefore) before = before with { AutomaticRunJson = automaticRunBefore };
        _history.CommitWithoutGeneration(before, sequenceBefore, editName: name);
        return true;
    }

    // 확인 창에 보이는 지울 스텝은 복사본 계산 결과다. 계산하지 못하면 가짜 숫자 대신 생성을 멈춘다(총괄 결정 ⑦).
    private void ConfirmAndGenerateUnitSequence(string? unitId)
    {
        if (string.IsNullOrEmpty(unitId)) return;
        if (!CanEdit || !_canExecuteSessionCommand())
        {
            if (_isSequenceRunLocked?.Invoke() == true) GenerationNotice("Seq.GenBlockedRunning");
            return;
        }
        var project = _projectProvider();
        var active = project.Layouts.FirstOrDefault(layout => layout.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        if (active?.Components.Any(part => part.UnitId == unitId && part.Kind != LayoutComponentKind.MachineFrame) != true)
        {
            GenerationNotice("Seq.GenNoDevices");
            return;
        }
        SequenceValueReview? review = null;
        if (project.Sequences.Any(sequence => sequence.UnitId == unitId && sequence.Steps.Count > 0))
        {
            var preview = _previewSequences(unitId);
            if (preview is null) { GenerationNotice("Seq.GenPreviewFailed"); return; }
            if (preview.RejectionNotice is { } reason)
            {
                _setStatusMessage(reason);
                _showActionNotice?.Invoke(reason, null, null);
                return;
            }
            if (!_confirmSequenceGeneration(preview)) return;
            review = preview.ValueReview;
        }
        bool skipped = false;
        UnitSequenceGenerationOutcome ApplyChoices(UnitSequenceGenerationOutcome result)
        {
            if (review is { HasSelection: true })
            {
                if (!result.ExplicitGenerationSucceeded || !review.TryApply(project)) skipped = true;
                else if (!result.ChangedUnitIds.Contains(unitId))
                    result = result with { ChangedUnitIds = [.. result.ChangedUnitIds, unitId] };
            }
            return CompleteConfirmedGeneration?.Invoke(result) ?? result;
        }
        if (!TryGenerateUnitSequenceCore(unitId, ApplyChoices, review)) return;
        if (skipped) GenerationNotice("Seq.GenChoicesSkipped");
        if (_history.LastGenerationOutcome is not { } outcome || !outcome.ChangedUnitIds.Contains(unitId)) return;
        ExplicitSequenceGenerated?.Invoke(unitId);
        if (!skipped && outcome is { UnusedHeadline: null, GuidanceFix: null, ClippedUnitId: null }
            && !outcome.PlacementNotices.Any(notice => notice.UnitId == unitId)
            && !outcome.Notices.Any(notice => notice.Contains(OpenVisionLanguageService.T("Layout.Library.C3TableNoBranch"), StringComparison.Ordinal)))
            GenerationNotice("Seq.GenCompleted");
    }

    internal string? FindPlacementNotice(string componentId) =>
        _history.LastGenerationOutcome?.PlacementNotices.FirstOrDefault(notice => notice.ComponentId == componentId)?.Text;

    private void GenerationNotice(string key)
    {
        var text = OpenVisionLanguageService.T(key);
        _setStatusMessage(text);
        _showActionNotice?.Invoke(text, null, null);
    }

    internal static string FormatSequenceGenerationConfirm(UnitSequenceGenerationPreview preview)
    {
        var removed = preview.RemovedStepNames;
        string text;
        if (removed.Count == 0)
            text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(
                preview.DuplicateStepCount > 0 ? "Seq.GenConfirmDuplicateOnly" : "Seq.GenConfirmNoRemoval"), preview.UnitNames);
        else
        {
            const int shownLimit = 5;
            var shown = string.Join(", ", removed.Take(shownLimit));
            if (removed.Count > shownLimit)
                shown += " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5A0.More"), removed.Count - shownLimit);
            text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.GenConfirm"), preview.UnitNames, removed.Count, shown);
        }
        if (preview.DuplicateStepCount > 0)
        {
            text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.GenRemoveDuplicates"), preview.DuplicateStepCount);
            if (preview.DuplicateStepNames.Count > 0) text += " " + ShownStepNames(preview.DuplicateStepNames);
        }
        // 직접 넣거나 연결을 바꾼 스텝 가운데 남지만 연결이 바뀌는 스텝(번호 · 이름).
        if (preview.RelinkedManualStepNames.Count > 0)
            text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.GenRelinkManual"),
                preview.RelinkedManualStepNames.Count, ShownStepNames(preview.RelinkedManualStepNames));
        if (preview.UnchangedCount + preview.AddedCount + preview.ChangedStepNames.Count > 0)
        {
            text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.GenerationSummary"),
                preview.UnchangedCount, preview.AddedCount, preview.ChangedStepNames.Count, removed.Count + preview.DuplicateStepCount);
            if (preview.AddedStepNames.Count > 0)
                text += Environment.NewLine + "+ " + ShownStepNames(preview.AddedStepNames);
            if (preview.ChangedStepNames.Count > 0)
                text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.ChangedItems"),
                    ShownStepNames(preview.ChangedStepNames));
        }
        if (preview.RouteChanges.Count > 0)
        {
            text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.RouteChanges"), preview.RouteChanges.Count);
            foreach (var route in preview.RouteChanges.Take(5)) text += Environment.NewLine + route;
            if (preview.RouteChanges.Count > 5)
                text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5A0.More"), preview.RouteChanges.Count - 5);
        }
        if (preview.RetainedRobotSteps > 0)
            text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.GenRetainRobot"), preview.RetainedRobotSteps);
        if (preview.AddedNgBox) text += Environment.NewLine + OpenVisionLanguageService.T("Seq.GenAddNgBox");
        if (preview.TableWithoutNgBranch) text += Environment.NewLine + OpenVisionLanguageService.T("Layout.Library.C3TableNoBranch");
        return text;
    }

    private static string ShownStepNames(IReadOnlyList<string> names)
    {
        const int shownLimit = 5;
        var shown = string.Join(", ", names.Take(shownLimit));
        return names.Count > shownLimit ? shown + " " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5A0.More"), names.Count - shownLimit) : shown;
    }

    // spec5:1093 · 1470 R454: 장치 이름 · 유닛 · 이유를 적은 본문, 단추 설명 목록, 아래 문장(시안 L21688~21689). 단추 구성은 MainMessageDialogHost에서 정한다.
    internal static string BuildTouchedSequenceMessage(TouchedSequencePrompt prompt)
    {
        string T(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);
        var names = string.Join(", ", prompt.Names);
        var reasons = string.Join(" ", prompt.Units.Select(unit => T(unit.EditedByHand ? "R454.Body.UnitHand" : "R454.Body.UnitDiffers", unit.UnitName)));
        var text = OpenVisionLab.Localization.KoreanJosa.Resolve(T("R454.Body", names, reasons)) + "\n\n" + T("R454.List.Regenerate") + "\n" + T("R454.List.Append2", names, prompt.AnchorNames is { Count: > 0 } ? string.Join(", ", prompt.AnchorNames.Distinct()) : T("R454.Anchor"));
        if (prompt.AppendCount is { } count)
            text += "\n" + T("Layout.Palette.Touched.AppendCount", count);
        if (prompt.GenerationPreview is { } preview)
            text += "\n" + (preview.RejectionNotice ?? T("Layout.Palette.Touched.RebuildCount", preview.RemovedStepNames.Count, preview.DuplicateStepCount));
        return text + "\n\n" + T("R454.Footer");
    }

    internal static string BuildRegenerateConfirmMessage(TouchedSequencePrompt prompt)
    {
        string T(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);
        var text = T("Layout.Duplicate.Touched.RegenerateConfirm.Body", string.Join(", ", prompt.Units.Select(unit => unit.UnitName).Distinct()));
        if (prompt.GenerationPreview is { } preview)
            text += "\n\n" + (preview.RejectionNotice ?? T("Layout.Palette.Touched.RebuildCount", preview.RemovedStepNames.Count, preview.DuplicateStepCount));
        return text + "\n\n" + T("Layout.Duplicate.Touched.RegenerateConfirm.Undo");
    }

    /// <summary>
    /// 생성 결과를 확정하기 직전의 마무리(MainViewModel이 새 레시피의 첫 유닛 시퀀스를 자동 실행으로 정하는 데 쓴다).
    /// [시퀀스 자동 생성] · 단추로 다시 만들기(TryGenerateUnitSequence) · 라이브러리와 라인 형태 추가(CommitPaletteGeneration)가 같은 마무리를 쓴다.
    /// </summary>
    internal Func<UnitSequenceGenerationOutcome, UnitSequenceGenerationOutcome>? CompleteConfirmedGeneration
    {
        get => _history.CompleteGeneration;
        set => _history.CompleteGeneration = value;
    }

    internal bool TryGenerateUnitSequence(string? unitId) => TryGenerateUnitSequenceCore(unitId, CompleteConfirmedGeneration);

    private bool TryGenerateUnitSequenceCore(string? unitId,
        Func<UnitSequenceGenerationOutcome, UnitSequenceGenerationOutcome>? afterConfirmedGeneration, SequenceValueReview? review = null)
    {
        if (string.IsNullOrEmpty(unitId) || !CanEdit || !_canExecuteSessionCommand()) return false;
        if (!_resolvePendingPlacementDraft()) return false;
        if (review is not null && !review.IsCurrent(_projectProvider()))
        {
            GenerationNotice("Seq.GenReviewStale");
            return false;
        }
        return _history.TryCommitSequenceGeneration(unitId, afterConfirmedGeneration);
    }

    // 결과 창의 [NG 배출 위치 넣기]용: 시퀀스 생성 알림의 고칠 단추(R5ZM0)와 같은 경로다.
    internal bool TryAddNgExit(string unitId) =>
        CanApplyDefinitionChange && _isSequenceRunLocked?.Invoke() != true && _resolvePendingPlacementDraft()
        && _layout.Definition?.Components.Any(p => p.UnitId == unitId && p.Kind == LayoutComponentKind.ExitPosition && p.MaterialRoute == "NG") == false
        && _mutations.TryAddGuidanceFix(new UnitGuidanceFix(UnitGuidanceFixKind.NgExit, unitId, string.Empty));

    internal bool TryRepairScanCarrier(string cameraId, string stageId, bool mountJig) =>
        CanEdit && _canExecuteSessionCommand() && _resolvePendingPlacementDraft()
        && _mutations.TryRepairScanCarrier(cameraId, stageId, mountJig);

    internal bool TryMountCameraOnEndAxis(string unitId, string axisId, string cameraId) =>
        CanEdit && _canExecuteSessionCommand() && _resolvePendingPlacementDraft()
        && _mutations.TryAddGuidanceFix(new UnitGuidanceFix(UnitGuidanceFixKind.CameraMountEnd, unitId, string.Empty,
            MountAxisId: axisId, MountCameraId: cameraId));

    // 판정 분기 만들기 실패 알림의 [푸셔 넣기]: 라이브러리의 푸셔 단추와 같은 경로(자동 배치 · 자동 생성 · Ctrl+Z 한 번)다.
    internal bool TryAddPusher(string unitId) =>
        _resolvePendingPlacementDraft() && _mutations.TryAdd(true, LayoutComponentKind.PneumaticCylinder, presetId: "pusher", libraryAutoPlace: true, unitId: unitId, cardDefaultName: true);

    internal LayoutRollbackPoint CaptureRollbackPoint() => _history.CaptureRollbackPoint();

    internal void Rollback(LayoutRollbackPoint point) => _history.Rollback(point);

    internal bool TryApplyUnitSettings(string unitId, string name, bool enabled, double? x, double? y, string? axisId, string? receiveFromEdit, Func<bool>? confirmRegeneration = null) =>
        _history.TryApplyUnitSettings(unitId, name, enabled, x, y, axisId, receiveFromEdit, confirmRegeneration);

    internal bool TryTurnOffSequenceGeneration(string? unitId)
    {
        if (string.IsNullOrEmpty(unitId) || !CanEdit || !_canExecuteSessionCommand()) return false;
        if (FindSequenceGeneration(unitId) is not { Enabled: true } state) return false;
        if (!_resolvePendingPlacementDraft()) return false;
        // 알림 문구의 「편집 이름」은 이 편집의 기록 이름이라, 기록을 남기는 동안 이름을 붙인다.
        var editName = OpenVisionLanguageService.T("R5ZT5.EditName");
        bool committed;
        using (_layout.EditHistory.BeginEdit(editName))
            committed = _history.TryCommitSequenceStateChange(() => state.Enabled = false);
        if (committed) NotifySequenceGenerationOff(unitId, editName);
        return committed;
    }

    /// <summary>
    /// spec5 R5ZT9 라이브러리 [트레이(고정 지그)]: 컨베이어 · 회전 테이블이 없는 유닛(지금 유닛, 없으면 첫 유닛)의 기존 고정 지그(FixedJigEnabled · 고정 제품 X · Y)를 켠다.
    /// 카메라가 있으면 첫 카메라 시야 가운데에 놓는다. 편집 1건이고 자동 생성이 켜진 유닛이면 같은 기록에서 시퀀스를 다시 만든다.
    /// </summary>
    // shortcut: 시야 중심 Y는 카메라 Y로 근사(시안 camFov의 z), 카메라 시야 높이 · 기울기를 쓰는 값이 생기면 그 값으로 바꾼다
    internal bool TryAddTrayJig()
    {
        if (!CanEdit || !_canExecuteSessionCommand())
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null);
            return false;
        }
        if (!_resolvePendingPlacementDraft()) return false;
        var project = _projectProvider();
        var units = project.Stations.SelectMany(station => station.Units).ToList();
        var unit = units.FirstOrDefault(item => item.Id == _layout.ActiveUnitId) ?? units.FirstOrDefault();
        if (unit is null) return false;
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId);
        var parts = layout?.Components.Where(item => item.UnitId == unit.Id).ToList() ?? [];
        if (parts.Any(item => item.Kind == LayoutComponentKind.Conveyor
            || item.Kind == LayoutComponentKind.RotaryStage
                && project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == item.Id)))
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Tray.HasCarrier",
                "이 유닛에는 컨베이어 · 회전 테이블이 있어 제품이 투입 위치로 들어옵니다 — 트레이(고정 지그)는 컨베이어 · 테이블이 없는 유닛에 넣습니다",
                "This unit has a conveyor / rotary table, so products come in at the feeder — the tray (fixed jig) goes into a unit without them"), null, null);
            return false;
        }
        if (unit.FixedJigEnabled == true)
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Tray.AlreadyOn",
                "이 유닛에는 이미 트레이(고정 지그)가 있습니다 — [유닛 설정]에서 자리를 바꿉니다",
                "This unit already has a tray (fixed jig) — change its position in [Unit settings]"), null, null);
            return false;
        }

        double x = 0, y = 0;
        if (layout is not null && parts.FirstOrDefault(item => item.Kind == LayoutComponentKind.Camera) is { } camera)
            (x, y) = (Math.Round(LibraryAutoPlacement.CameraSpan(layout, project, camera).Cx, MidpointRounding.AwayFromZero), Math.Round(camera.Transform.Y, MidpointRounding.AwayFromZero));

        var editName = OpenVisionLanguageService.T("Tray.EditName", "트레이(고정 지그) 넣기", "Add tray (fixed jig)");
        bool committed;
        using (_layout.EditHistory.BeginEdit(editName))
        {
            committed = _history.TryCommitSequenceStateChange(() =>
            {
                unit.FixedJigEnabled = true;
                unit.FixedProductX = x;
                unit.FixedProductY = y;
            });
        }
        if (committed)
            _showActionNotice?.Invoke(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Tray.Added",
                "트레이(고정 지그)를 {0}에 넣었습니다 — 칸 하나 · 자리는 [유닛 설정]에서 바꿉니다 · Ctrl+Z로 되돌림",
                "Tray (fixed jig) added to {0} — one slot · change its position in [Unit settings] · Ctrl+Z to undo"), unit.Name), null, null);
        return committed;
    }

    // spec5:1123 R5ZT5: 스텝이 있는 유닛의 자동 생성이 꺼지면 알림 + [다시 켜기]. [다시 켜기]는 상태 칩 [다시 만들기]와 같은 길(확인 창 → 생성 기록 한 건)이다.
    private void NotifySequenceGenerationOff(string unitId, string editName)
    {
        var project = _projectProvider();
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId);
        if (_showActionNotice is null || _generateSequences is null || unit is null
            || project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unitId)?.Steps is not { Count: > 0 }) return;
        _showActionNotice(
            string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZT5.Off"), editName, unit.Name),
            OpenVisionLanguageService.T("R5ZT5.TurnOn"),
            () =>
            {
                if (!CanEdit) { _showActionNotice(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null); return; }
                if (_canExecuteSessionCommand() && _resolvePendingPlacementDraft()) ConfirmAndGenerateUnitSequence(unitId);
            });
    }

    private UnitSequenceGenerationDefinition? FindSequenceGeneration(string? unitId) =>
        _projectProvider().Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.SequenceGeneration;

    public bool TryMoveSelectionBy(double deltaX, double deltaY) =>
        _canExecuteSessionCommand() && CanEdit && _resolvePendingPlacementDraft() && _selectionCommands.MoveBy(deltaX, deltaY);

    internal bool ReviewPlacement(Func<PlacementReview, PlacementDecision> choose, Func<bool> current)
    {
        if (_reviewingAlignment || !CanApplyDefinitionChange || !current() || _layout.SelectedItem?.Component is not { } part)
            return false;
        var revision = _layout.EditRevision;
        var scope = _layout.ViewOptions.SimulationViewScopeVersion;
        var choices = _layout.SuggestPlacements();
        _reviewingAlignment = true;
        try
        {
            if (choices.Length == 0)
            {
                var reason = part.Kind switch
                {
                    LayoutComponentKind.Camera => "Layout.Suggest.NoAxis",
                    LayoutComponentKind.DigitalSensor => "Layout.Suggest.NoSensorRail",
                    _ => "Layout.Suggest.NoCylinderRail"
                };
                choose(new(OpenVisionLanguageService.T("Layout.Suggest.Title"), OpenVisionLanguageService.T(reason), 0));
                return false;
            }
            var before = _history.CaptureCurrentState(refresh: true).DefinitionJson;
            for (int index = 0; ; index = (index + 1) % choices.Length)
            {
                var plan = choices[index];
                var decision = choose(DescribePlacement(plan, index, choices.Length));
                if (decision == PlacementDecision.Cancel) return false;
                if (!CanApplyDefinitionChange || !current() || revision != _layout.EditRevision ||
                    scope != _layout.ViewOptions.SimulationViewScopeVersion || _layout.SelectedItem != plan.Item ||
                    !_layout.SuggestPlacements().SequenceEqual(choices) || before != _history.CaptureCurrentState(refresh: true).DefinitionJson)
                {
                    var message = OpenVisionLanguageService.T("Layout.Suggest.Stale");
                    if (_showActionNotice is not null) _showActionNotice(message, null, null);
                    else _setStatusMessage(message);
                    return false;
                }
                if (decision == PlacementDecision.Next && choices.Length > 1) continue;
                if (decision != PlacementDecision.Apply) return false;
                bool applied = false;
                _history.ApplyPlacement(OpenVisionLanguageService.T("Layout.Suggest.Title"), () => applied = _layout.ApplyConveyorSnap(plan));
                return applied;
            }
        }
        finally { _reviewingAlignment = false; }
    }

    private PlacementReview DescribePlacement(ConveyorSnapCandidate plan, int index, int count)
    {
        static string Text(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);
        var anchor = plan.Anchor!;
        var item = plan.Item;
        var title = Text("Layout.Suggest.Index", index + 1, count);
        var device = Text("Layout.Suggest.Reference", item.Name, anchor.Name);
        var position = Text("Layout.Suggest.Position", plan.StartX, plan.X, plan.StartY, plan.Y);
        var impact = LayoutPlacementImpact.Relationships(_projectProvider(), _layout, [item]);
        if (plan.AxisId is not null)
            return new(title, string.Join("\n\n", device, position, Text("Layout.Suggest.Camera", plan.AxisOffsetX), impact), count);

        var rail = Text("Layout.Suggest.Rail", plan.RailOffset);
        var settings = item.Component!.Kind == LayoutComponentKind.DigitalSensor
            ? Text("Layout.Suggest.Sensor", LibraryAutoPlacement.SensorZoneCenter(_projectProvider(), item.Component).Y,
                anchor.Transform.Y, item.CurrentHeight, anchor.Size.Height)
            : Text("Layout.Suggest.Cylinder", item.RotationDegrees);
        return new(title, string.Join("\n\n", device, position, rail + "\n" + settings, OpenVisionLanguageService.T("Layout.Suggest.PositionOnly"), impact), count);
    }

    internal bool ReviewAlignment(LayoutSelectionAlignment alignment, Func<LayoutAlignmentReview, bool> confirm, Func<bool> current,
        LayoutAlignmentInput? input = null)
    {
        if (_reviewingAlignment || !CanApplyDefinitionChange || !current() || _layout.PlanAlignment(alignment, input) is not { } review) return false;
        var revision = _layout.EditRevision;
        var scope = _layout.ViewOptions.SimulationViewScopeVersion;
        var selected = _layout.SelectedItems;
        var primary = _layout.SelectedItem;
        _reviewingAlignment = true;
        try
        {
            if (!confirm(review) || !review.CanApply) return false;
            if (!CanApplyDefinitionChange || !current() || revision != _layout.EditRevision ||
                scope != _layout.ViewOptions.SimulationViewScopeVersion || _layout.SelectedItem != primary ||
                !selected.SequenceEqual(_layout.SelectedItems) || _layout.PlanAlignment(alignment, input) is not { } verified ||
                review.Message != verified.Message || !review.Rows.SequenceEqual(verified.Rows))
            {
                var message = OpenVisionLanguageService.T("Layout.Arrange.Stale");
                if (_showActionNotice is not null) _showActionNotice(message, null, null);
                else _setStatusMessage(message);
                return false;
            }

            _history.ApplyAlignment(verified);
            return true;
        }
        finally { _reviewingAlignment = false; }
    }

    public void Reset()
    {
        _history.Reset();
        InvalidateCommands();
    }

    public void InvalidateCommands()
    {
        if (CanEdit) _layout.SelectedComponentEditor?.RefreshCameraExits();
        _addCameraNgExitCommand?.RaiseCanExecuteChanged();
        _addLayoutComponentCommand?.RaiseCanExecuteChanged();
        _deleteLayoutComponentCommand?.RaiseCanExecuteChanged();
        _nudgeLayoutComponentCommand?.RaiseCanExecuteChanged();
        _alignLayoutSelectionCommand?.RaiseCanExecuteChanged();
        _changeLayoutLayerOrderCommand?.RaiseCanExecuteChanged();
        _generateUnitSequenceCommand?.RaiseCanExecuteChanged();
        _turnOffSequenceGenerationCommand?.RaiseCanExecuteChanged();
        _createLayoutGroupCommand?.RaiseCanExecuteChanged();
        _ungroupLayoutSelectionCommand?.RaiseCanExecuteChanged();
        _history.InvalidateCommands();
        ArrayPlacement.Refresh();
    }

    // cardDefaultName: 메뉴 [장비·공정 > + 장치]로 넣는 장치도 장치 추가 창과 같은 카드 이름(화면 언어)을 쓴다. 생성기 영어 기본 이름("Conveyor 1")이 목록 · 스텝 이름에 남지 않게 한다.
    private void AddLayoutComponent(object? parameter, bool libraryAutoPlace, string? feedConveyorId = null, bool equipmentMenu = false, bool cardDefaultName = false)
    {
        if (parameter is LayoutComponentKind kind)
        {
            _mutations.TryAdd(kind, onAdded: _onComponentAdded, libraryAutoPlace: libraryAutoPlace, feedConveyorId: feedConveyorId, equipmentMenu: equipmentMenu, cardDefaultName: cardDefaultName);
        }
        else if (parameter is NumericalCameraInputKind inputKind)
        {
            _mutations.TryAdd(LayoutComponentKind.Camera, cameraInputKind: inputKind, onAdded: _onComponentAdded,
                libraryAutoPlace: libraryAutoPlace, equipmentMenu: equipmentMenu, cardDefaultName: cardDefaultName);
        }
    }

    private RelayCommand CreateCommand(Action<object?> execute, Predicate<object?>? canExecute = null) => new(
        parameter => { if (_resolvePendingPlacementDraft()) execute(parameter); },
        parameter => _canExecuteSessionCommand() && (canExecute?.Invoke(parameter) ?? true),
        useCommandManagerRequery: false);

    private readonly System.ComponentModel.PropertyChangedEventHandler _editorWiring;

    private void WireEditor(Action<string, string?, Action?>? showActionNotice)
    {
        if (_layout.SelectedComponentEditor is not { } editor) return;
        editor.RefreshCameraExits();
        editor.ActionNotice = showActionNotice;
        editor.ItemLookup = id => _layout.Items.FirstOrDefault(item => item.Component?.Id == id);
    }

    public void Dispose()
    {
        _layout.PropertyChanged -= _editorWiring;
        _history.Dispose();
    }
}
