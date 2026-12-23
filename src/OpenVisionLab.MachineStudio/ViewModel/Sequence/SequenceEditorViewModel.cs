using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Simulation.Sequences;
using OpenVisionLab.MachineStudio.Model;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Compilation;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SequenceEditorChangedEventArgs(bool StructureChanged);

/// <summary>선택한 유닛 시퀀스와 자동 생성의 관계. None: 시퀀스 없음이거나 Complete뿐, Different: 생성 전인데 다른 스텝이 있음, On: 생성과 같음, OnKeepsEdits: 사용자 수정 · 추가를 보존 중, Off: 생성을 끔.</summary>
public enum SequenceGenerationState { None, Different, On, OnKeepsEdits, Off }

/// <summary>"자동 생성 상태" 창(시안 r225AutoInfo)에 함께 두는 단추. None은 설명과 [닫기]만 보인다.</summary>
public enum SequenceGenerationInfoAction { None, Regenerate, TurnOff }

/// <summary>[스텝 종류 전체 보기] 끝의 로봇 동작 한 줄(spec5 R5ZJ2). Point는 이동 동작에서만 있다.</summary>
public sealed record RobotStepKindItem(string Label, RobotStepKind Kind, string RobotName, RobotDefinition Robot, RobotPointDefinition? Point);

public sealed record SequenceExpectedStateTarget(
    string Id,
    string Name,
    IReadOnlyList<string> States);

public sealed record SequenceValidationIssue(
    SequenceCompilationErrorCode Code,
    string SequenceId,
    string? StepId,
    string? TargetId,
    string PropertyName,
    string Message)
{
    public string DisplayText => $"{Code} [{StepId ?? "sequence"}]: {Message}";
    public string LocationText => string.Format(
        System.Globalization.CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Sequence.ValidationIssueLocationFormat"),
        SequenceId,
        StepId ?? "sequence",
        TargetId ?? "—",
        PropertyName);
}

internal sealed class SequenceTableNumberEdit(SequenceStepEditorItem row, string original, string value)
{
    public SequenceStepEditorItem Row { get; } = row;
    public string Original { get; } = original;
    public string Value { get; } = value;
    public string Error { get; set; } = string.Empty;
    public string Snapshot { get; set; } = original;
}

public sealed class SequenceEditorViewModel : ViewModelBase
{
    private readonly SequenceDefinitionEditor _editor = new();
    private readonly SequenceStepTemplateCatalog _templateCatalog = new();
    private readonly SequenceAuthoringTargetCatalog _targetCatalog = new();
    private readonly SequenceStepEditorCollection _stepEditors;
    private readonly RelayCommand _findNextStepCommand;
    private readonly RelayCommand _findBranchExitCommand;
    private InspectionExit[] _branchExits = [];
    private readonly RelayCommand _clearStepSearchCommand;
    private string _stepSearchText = string.Empty;
    private int _stepSearchMatchCount;
    private int _nextStepSearchIndex;
    private int _processViewIndex;
    private bool _isProcessSceneVisible;
    private readonly StudioUiPreferenceStore? _sequenceViewPreferences;
    private string? _taskSequenceId;
    private readonly Dictionary<string, HashSet<string>> _expandedTaskGroups = new(StringComparer.Ordinal);
    private readonly RelayCommand _selectOverviewStepCommand;
    private readonly RelayCommand _changeFlowZoomCommand;
    private readonly RelayCommand _beginRouteDestinationSelectionCommand;
    private readonly RelayCommand _cancelRouteDestinationSelectionCommand;
    private readonly RelayCommand _cycleEndRouteDestinationCommand;
    private string? _routeDestinationProperty;
    private bool _isProcessAllUnits;
    private bool _isProcessSummary;
    private double _flowZoom = 1;
    private readonly RelayCommand _applyStepDraftCommand;
    private readonly RelayCommand _useAutoNameCommand;
    private readonly RelayCommand _discardStepDraftCommand;
    private readonly RelayCommand _applyStepValueHintCommand;
    private RunStepValueHint? _stepValueHint;
    private CancellationTokenSource? _stepValueHintCancellation;
    private readonly AsyncRelayCommand _testSelectedStepCommand;
    private readonly AsyncRelayCommand _testStepRangeCommand;
    private SequenceStepEditorItem? _selectedStepDraft;
    private readonly Dictionary<string, bool> _stepAdditionalExpanded = new();
    private string _stepDraftBase = string.Empty;
    private string _stepTimeoutText = string.Empty;
    private string _stepEjectionDelayText = string.Empty;
    private bool _isUpdatingDraftNumbers;
    private string _stepDraftErrorText = string.Empty;
    private string? _stepDraftErrorField;
    private string _stepTeachingName = string.Empty;
    private string _stepTeachingTargetId = string.Empty;
    private string _teachingSearchText = string.Empty;
    private string _teachingPreviewName = string.Empty;
    private string _teachingPreviewTargetId = string.Empty;
    private IReadOnlyList<KeyValuePair<string, string>> _teachingPositions = [];
    private readonly RelayCommand _copyTeachingPreviewCommand;
    private bool _isStepParameterInvalid;
    private string _stepTestErrorText = string.Empty;
    private SequenceStepPreviewResult? _stepTestResult;
    private CancellationTokenSource? _stepTestCancellation;
    private bool _isStepTestBusy;
    private bool _isLoadingSteps;
    private bool _isResolvingStepDraft;
    private bool _isApplyingStepDraft;
    private string _axisStepTargetId = string.Empty;
    private string _axisStepTemplateId = "move-axis-home";
    private readonly RelayCommand _addAxisStepCommand;
    private string _cameraStepTargetId = string.Empty;
    private readonly RelayCommand _addCameraStepCommand;
    private string _signalStepTargetId = string.Empty;
    private string _signalStepTemplateId = string.Empty;
    private string _signalMinimum = string.Empty;
    private string _signalMaximum = string.Empty;
    private string? _signalInRangeStepId;
    private string? _signalOutsideRangeStepId;
    private readonly RelayCommand _addSignalStepCommand;
    private string _subsequenceStepTargetId = string.Empty;
    private readonly RelayCommand _addSubsequenceStepCommand;
    private string _unitStepTargetId = string.Empty;
    private string _unitStepTemplateId = string.Empty;
    private readonly RelayCommand _addUnitStepCommand;
    private string _transferStepOwnerId = string.Empty;
    private string _transferStepTargetId = string.Empty;
    private string _transferStepDestinationId = string.Empty;
    private readonly RelayCommand _addTransferStepCommand;
    private string _workpieceStepTargetId = string.Empty;
    private string _workpieceStepTemplateId = string.Empty;
    private readonly RelayCommand _addWorkpieceStepCommand;
    private readonly RelayCommand _addRobotStepKindCommand;
    private readonly ICommand _addStepCommand;
    private readonly ICommand _requestStepInsertCommand;
    private readonly ICommand _requestStepInsertForTargetCommand;
    private string? _pendingInsertTargetId;
    private readonly ICommand _addUnitSequenceCommand;
    private readonly ICommand _applyUnitRepeatCommand;
    private readonly ICommand _deleteStepCommand;
    private readonly ICommand _duplicateStepCommand;
    private readonly ICommand _copyStepCommand;
    private readonly ICommand _pasteStepCommand;
    private List<SequenceStepDefinition> _copiedSteps = []; // 붙여넣기는 앱 내부의 복사본만 읽는다.
    private string? _copiedProjectId;
    private string? _copiedTerminalId;
    internal Action<string>? WriteStepClipboardText { get; set; }
    private readonly List<string> _multiSelectedIds = []; // spec5:1014 다중 선택. 단일 스텝 카드의 ID를 선택 순서대로 보관한다.
    private readonly ICommand _moveStepUpCommand;
    private readonly ICommand _moveStepDownCommand;
    private MachineProjectDocument _project = new();
    private IReadOnlyList<SequenceAuthoringTarget> _authoringTargets =
        Array.Empty<SequenceAuthoringTarget>();
    private IReadOnlyList<SequenceAuthoringTarget> _workpieceTargets =
        Array.Empty<SequenceAuthoringTarget>();
    private IReadOnlyList<SequenceExpectedStateTarget> _expectedStateTargets =
        Array.Empty<SequenceExpectedStateTarget>();
    private SequenceDefinition? _selectedSequence;
    private string _unitRepeatCount = "1";
    private SequenceStepEditorItem? _selectedStep;
    private SequenceStepTemplateDefinition? _selectedTemplate;
    private bool _isEditable = true;
    private bool _disposed;
    private string _validationSummary = OpenVisionLanguageService.T(
        "Sequence.NoSequenceSelected",
        "선택한 시퀀스 없음",
        "No sequence selected");
    private string _structuralEditStatus = OpenVisionLanguageService.T(
        "Sequence.SelectSequenceHint",
        "시퀀스를 선택해 단계를 편집하세요.",
        "Select a sequence to edit steps.");
    private SequenceValidationIssue? _selectedValidationIssue;
    private string _validationComparisonText = string.Empty;
    private string _lastValidationSignature = string.Empty;
    private int _lastValidationErrorCount;
    private bool _hasValidationSnapshot;
    private string? _runtimeSequenceId;
    private bool _runtimeStepPaused;
    private TimeSpan _runtimeStepElapsed;
    private TimeSpan _alarmStepElapsed;
    private string? _runtimeStepId;
    private string? _alarmSequenceId;
    private string? _alarmStepId;
    // 시안 v21 지나간 경로: 지금 보이는 실행에서 지난 스텝("시퀀스 id\n스텝 id"). 실행 중에는 화면 갱신마다 현재 스텝을 더하고,
    // 실행이 끝나면 엔진 실행 기록(RunStepRecord)으로 갱신 사이에 지나간 짧은 스텝까지 채운다. 새 실행 · 레시피 열기 · 시퀀스 편집에서 지운다.
    private readonly HashSet<string> _visitedSteps = new(StringComparer.Ordinal);
    private string? _visitedRunId;

    private readonly Func<bool>? _isEditLocked;
    private readonly Action? _notifyEditLocked;

    // spec5:857 실행 중 편집 잠금. 잠겨 있으면 안내만 알리고 레시피는 바꾸지 않는다(CanExecute는 유지해 눌렀을 때 안내가 뜬다).
    internal bool BlockIfEditLocked()
    {
        if (_isEditLocked?.Invoke() != true) return false;
        _notifyEditLocked?.Invoke();
        return true;
    }

    public SequenceEditorViewModel(Func<bool>? isEditLocked = null, Action? notifyEditLocked = null, StudioUiPreferenceStore? sequenceViewPreferences = null)
    {
        _sequenceViewPreferences = sequenceViewPreferences;
        _isProcessSceneVisible = _sequenceViewPreferences?.Read().SequenceMiniOpen == true;
        _isEditLocked = isEditLocked;
        _notifyEditLocked = notifyEditLocked;
        QuickEdit = new StepQuickEditViewModel(this);
        BulkStepEdit = new SequenceBulkStepEditViewModel(this);
        DefinitionChanged += (_, _) => ClearVisitedTrace();
        _findNextStepCommand = new RelayCommand(_ => FindNextStep(), _ => !_disposed && !_isResolvingStepDraft && StepSearchMatchCount > 0);
        _findBranchExitCommand = new RelayCommand(FindBranchExit, CanFindBranchExit);
        _clearStepSearchCommand = new RelayCommand(_ => StepSearchText = string.Empty, _ => !_disposed && !_isResolvingStepDraft && StepSearchText.Length > 0);
        _selectOverviewStepCommand = new RelayCommand(SelectOverviewStep, CanSelectOverviewStep);
        _beginRouteDestinationSelectionCommand = new RelayCommand(BeginRouteDestinationSelection, CanBeginRouteDestinationSelection);
        _cancelRouteDestinationSelectionCommand = new RelayCommand(_ => CancelRouteDestinationSelection(), _ => !_disposed && IsSelectingRouteDestination);
        _cycleEndRouteDestinationCommand = new RelayCommand(_ => SelectOverviewStep(CycleEndStep()), _ => IsSelectingRouteDestination && CanSelectOverviewStep(CycleEndStep()));
        _changeFlowZoomCommand = new RelayCommand(parameter => FlowZoom = (parameter as string) switch
        {
            "-" => Math.Max(0.35, FlowZoom - 0.1),
            "+" => Math.Min(2.5, FlowZoom + 0.1),
            _ => 1
        }, parameter => !_disposed && ((parameter as string) switch { "-" => FlowZoom > 0.35, "+" => FlowZoom < 2.5, _ => FlowZoom != 1 }));
        _copyTeachingPreviewCommand = new RelayCommand(_ => CopyTeachingPreview(), _ => CanCopyTeachingPreview);
        _applyStepDraftCommand = new RelayCommand(_ => { if (!BlockIfEditLocked()) TryApplyStepDraft(); }, _ => CanApplyStepDraft);
        _useAutoNameCommand = new RelayCommand(_ => UseAutoName(), _ => IsStepDraftEditable && SelectedStepDraft is { IsTerminal: false });
        _discardStepDraftCommand = new RelayCommand(_ => DiscardStepDraft(), _ => !_disposed && IsEditable && !IsStepTestBusy && HasPendingStepDraft);
        _applyStepValueHintCommand = new RelayCommand(_ => ApplyStepValueHint(), _ => CanApplyStepValueHint);
        _testSelectedStepCommand = new AsyncRelayCommand(_ => TestSelectedStepAsync(), _ => CanTestSelectedStep,
            error => { if (!_disposed) { _stepTestErrorText = error.Message; StepTestResult = null; OnPropertyChanged(nameof(StepTestStatusText)); OnPropertyChanged(nameof(HasStepTestStatus)); } });
        _testStepRangeCommand = new AsyncRelayCommand(_ => TestStepRangeAsync(), _ => CanStartRange,
            _ => { if (!_disposed) ShowStepRangeResult?.Invoke(OpenVisionLanguageService.T("Sequence.Range.Invalid")); });
        NextStepTestCommand = new AsyncRelayCommand(async _ =>
        {
            if (StepTestNextTarget is not { } next) return;
            SelectOverviewStep(next);
            if (ReferenceEquals(SelectedStep, next)) await TestSelectedStepAsync();
        }, _ => CanTestSelectedStep && HasStepTestNext);
        CloseStepTestCommand = new RelayCommand(_ =>
        {
            CancelStepTrial();
            _stepTestErrorText = string.Empty;
            StepTestResult = null;
            OnPropertyChanged(nameof(StepTestStatusText));
            OnPropertyChanged(nameof(HasStepTestStatus));
        });
        ShowStepReadinessCommand = new RelayCommand(_ => ShowStepReadiness?.Invoke());
        _stepEditors = new SequenceStepEditorCollection(_templateCatalog, _targetCatalog);
        _stepEditors.DefinitionChanged += OnStepDefinitionChanged;
        _stepEditors.Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(StepCount));
        _addAxisStepCommand = new RelayCommand(_ => AddStep(AxisStepTemplates.FirstOrDefault(template => template.Id == _axisStepTemplateId), _axisStepTargetId), _ => CanInsertAtSelection() && AxisStepPreview is not null);
        _addCameraStepCommand = new RelayCommand(_ => AddStep(Templates.FirstOrDefault(template => template.Id == "trigger-camera"), cameraTargetId: _cameraStepTargetId), _ => CanChangeCameraStructure() && CameraStepPreview is not null && Templates.Any(template => template.Id == "trigger-camera"));
        _addSignalStepCommand = new RelayCommand(_ => AddStep(SignalStepTemplates.FirstOrDefault(template => template.Id == _signalStepTemplateId), signalTargetId: _signalStepTargetId),
            _ => CanInsertAtSelection() && SignalStepPreview is not null && SignalStepError.Length == 0 && Templates.Any(template => template.Id == _signalStepTemplateId));
        _addSubsequenceStepCommand = new RelayCommand(_ => AddStep(Templates.FirstOrDefault(template => template.Id == "call-subsequence"), subsequenceTargetId: _subsequenceStepTargetId), _ => CanInsertAtSelection() && SubsequenceStepPreview is not null && Templates.Any(template => template.Id == "call-subsequence"));
        _addUnitStepCommand = new RelayCommand(_ => AddStep(UnitStepTemplates.FirstOrDefault(template => template.Id == _unitStepTemplateId), unitTargetId: UnitStepTarget?.Id ?? string.Empty), _ => CanInsertAtSelection() && UnitStepPreview is not null && Templates.Any(template => template.Id == _unitStepTemplateId));
        _addTransferStepCommand = new RelayCommand(_ => AddStep(Templates.FirstOrDefault(template => template.Id == "transfer-unit"), transferTargetId: _transferStepTargetId, transferDestinationId: _transferStepDestinationId),
            _ => CanInsertAtSelection() && TransferStepPreview is not null && Templates.Any(template => template.Id == "transfer-unit"));
        _addWorkpieceStepCommand = new RelayCommand(_ => AddStep(WorkpieceStepTemplates.FirstOrDefault(template => template.Id == _workpieceStepTemplateId), workpieceTargetId: _workpieceStepTargetId),
            _ => CanInsertAtSelection() && WorkpieceStepPreview is not null && Templates.Any(template => template.Id == _workpieceStepTemplateId));
        _addStepCommand = new RelayCommand(parameter => AddStep(parameter), parameter => CanAddStep(parameter));
        // 분기가 있어도 눌러서 알림을 받게 CanChangeStructure 대신 편집 가능 여부만 본다.
        _addRobotStepKindCommand = new RelayCommand(AddRobotStepKind, _ => !_disposed && IsEditable && !IsStepTestBusy && SelectedSequence is not null);
        _requestStepInsertCommand = new RelayCommand(parameter => { if (!BlockIfEditLocked()) RaiseStepInsertRequested(parameter as SequenceStepEditorItem); }, _ => !_disposed && IsEditable && SelectedSequence is not null);
        // R5ZB4: 대상 칸 [+ 스텝]. 그 스텝을 앵커로, 그 스텝의 대상 id를 팝업 미리 선택용으로 View에 잠깐 넘긴다(동기 호출이라 끝나면 비운다).
        _requestStepInsertForTargetCommand = new RelayCommand(parameter =>
        {
            if (BlockIfEditLocked()) return;
            var step = parameter as SequenceStepEditorItem;
            // 전체 유닛 표의 행은 다른 유닛 순서에 속할 수 있어 그 순서를 먼저 고르고 같은 id의 스텝을 앵커로 쓴다.
            if (step is not null && !string.Equals(SelectedSequence?.Id, step.SequenceId, StringComparison.Ordinal))
            {
                SelectSequence(step.SequenceId);
                step = Steps.FirstOrDefault(item => string.Equals(item.Id, step.Id, StringComparison.Ordinal));
                if (step is null || !string.Equals(SelectedSequence?.Id, step.SequenceId, StringComparison.Ordinal)) return;
            }
            _pendingInsertTargetId = step?.TargetId;
            try { RaiseStepInsertRequested(step); }
            finally { _pendingInsertTargetId = null; }
        }, _ => !_disposed && IsEditable && SelectedSequence is not null);
        _addUnitSequenceCommand = new RelayCommand(_ => AddUnitSequence(), _ => IsEditable && !_disposed &&
            _project.Stations.SelectMany(station => station.Units).Any(unit => !_project.Sequences.Any(sequence => sequence.UnitId == unit.Id)));
        _applyUnitRepeatCommand = new RelayCommand(_ => ApplyUnitRepeat(), _ => IsEditable && !_disposed && HasSequenceUnit);
        _deleteStepCommand = new RelayCommand(
            _ => DeleteSelectedStep(),
            _ => CanDeleteSelectedStep());
        SelectTableStepCommand = new RelayCommand(parameter =>
        {
            if (parameter is SequenceStepEditorItem row) SelectStep(row.SequenceId, row.Id);
        });
        CommitTableNumberCommand = new RelayCommand(parameter =>
        {
            if (parameter is not SequenceTableNumberEdit edit) return;
            var row = edit.Row;
            edit.Error = CommitTableNumber(row, edit.Original, edit.Value);
            edit.Snapshot = SelectedStep is { } updated && updated.Id == row.Id && updated.SequenceId == row.SequenceId
                ? updated.DefinitionSnapshot : row.DefinitionSnapshot;
        });
        OpenTableRouteCommand = new RelayCommand(parameter =>
        {
            if (parameter is not SequenceTaskRoute route) return;
            IsProcessOverview = true;
            if (BeginRouteDestinationSelectionCommand.CanExecute(route)) BeginRouteDestinationSelectionCommand.Execute(route);
        });
        DuplicateTableStepsCommand = new RelayCommand(DuplicateSteps, row => row is not null && CanDuplicateSteps(row));
        FilterStepKindCommand = new RelayCommand(key =>
        {
            if (key is string kind && kind != StepListKindFilter) StepListKindFilter = kind;
        });
        PressStepRowCommand = new RelayCommand(row =>
        {
            if (row is SequenceStepEditorItem step) OnStepListRowPressed(step);
        });
        ReleaseStepRowCommand = new RelayCommand(_ => EndStepListRowPress());
        CommitInlineStepCommand = new RelayCommand(_ => CommitInlineStepEdit());
        _duplicateStepCommand = new RelayCommand(
            _ => DuplicateSelectedStep(),
            _ => CanChangeStructure() && SelectedStep is { Action: not SequenceStepAction.Complete and not SequenceStepAction.None });
        // 복사·붙여넣기는 대상이 없어도 눌러 안내 문구를 낸다(spec5:1017).
        _copyStepCommand = new RelayCommand(_ => CopySelectedStep(), _ => !_disposed && SelectedSequence is not null);
        _pasteStepCommand = new RelayCommand(_ => PasteStep(), _ => !_disposed && IsEditable && !IsStepTestBusy && SelectedSequence is not null);
        _moveStepUpCommand = new RelayCommand(_ => MoveSelectedStep(-1), _ => CanMoveSelectedStep(-1));
        _moveStepDownCommand = new RelayCommand(_ => MoveSelectedStep(1), _ => CanMoveSelectedStep(1));
        ClearMultiSelectionCommand = new RelayCommand(_ => ClearMultiSelection(), _ => HasMultiSelection);
        _deletePickedStepsCommand = new RelayCommand(_ => DeletePickedSteps(),
            _ => !_disposed && IsEditable && !IsStepTestBusy && _multiSelectedIds.Count > 1 && SelectedSequence is not null);
    }

    private readonly RelayCommand _deletePickedStepsCommand;
    public ICommand ClearMultiSelectionCommand { get; }
    public ICommand DeletePickedStepsCommand => _deletePickedStepsCommand;
    public ICommand TestStepRangeCommand => _testStepRangeCommand;
    internal Func<bool>? CanRunStepRange { get; set; }
    internal Func<string, bool>? ConfirmStepRange { get; set; }
    internal Action<string>? ShowStepRangeResult { get; set; }
    private bool CanStartRange => !_disposed && IsEditable && !IsStepTestBusy && HasMultiSelection && SelectedSequence is not null
        && CanRunStepRange?.Invoke() == true && OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<IRecipeDryRun>() is not null;
    public ICommand DeleteSelectionCommand => _multiSelectedIds.Count > 1 ? _deletePickedStepsCommand : DeleteStepCommand;
    public bool HasMultiSelection => _multiSelectedIds.Count > 0;
    // spec5:1047 ③: 머리 줄 "⚠ N"(N = 시작 전에 고칠 오류, M = 이어지지 않은 스텝 경고). 오류·경고가 모두 없으면 숨긴다.
    // 시안 r70Count().err: 머리 줄 "⚠ N"은 시작 전 점검 목록의 오류 수다(경고는 세지 않는다). 제공자가 없으면 이 시퀀스의 검증 오류 수를 쓴다.
    public Func<int?>? StartCheckErrorCountProvider { get; set; }
    private int _stepErrorCount;
    public int StepErrorCount => _stepErrorCount;
    public int StepWarningCount => Steps.Count(step => step.IsUnreachable);
    public bool HasStepIssueBadge => StepErrorCount + StepWarningCount > 0;
    public string StepIssueBadgeText => "⚠ " + (StepErrorCount > 0 ? StepErrorCount : StepWarningCount).ToString(CultureInfo.CurrentCulture);
    public string StepIssueBadgeToolTip => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.IssueBadgeTip", "시작 전에 고칠 항목 {0} · 경고 {1}", "Items to fix before starting {0} · Warnings {1}"), StepErrorCount, StepWarningCount);
    public ICommand ShowStepReadinessCommand { get; }
    internal Action? ShowStepReadiness { get; set; }
    internal Func<string?>? StepTrialProjectPath { get; set; }
    internal Func<bool>? CanShowStepTrialScene { get; set; }
    public string MultiSelectionText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.MultiCount", "{0} 개 선택", "{0} selected"), _multiSelectedIds.Count);

    // 다중 선택 대상: 현재 시퀀스의 종료가 아닌 단일 스텝 카드(묶음 카드는 제외, spec5:1014).
    private bool IsMultiSelectable(SequenceStepEditorItem step) =>
        !_disposed && Steps.Contains(step) && step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)
        && (!IsProcessSummary || !TaskGroups.Any(group => group.IsGroup && group.Steps.Contains(step)));

    /// <summary>Ctrl(Cmd)+클릭 = 추가·해제(처음이면 현재 스텝 포함), Shift+클릭 = 현재 스텝~클릭 스텝 전체. 선택 대상이 아니면 false(보통 클릭으로 처리).</summary>
    public bool SelectStepWithModifiers(SequenceStepEditorItem step, bool toggle, bool range)
    {
        if (IsSelectingRouteDestination || !IsMultiSelectable(step)) return false;
        int anchorIndex = SelectedStep is null ? -1 : Steps.IndexOf(SelectedStep);
        if (range && anchorIndex >= 0)
        {
            int clicked = Steps.IndexOf(step);
            _multiSelectedIds.Clear();
            int direction = clicked >= anchorIndex ? 1 : -1;
            for (int i = anchorIndex; i != clicked; i += direction)
                if (IsMultiSelectable(Steps[i])) _multiSelectedIds.Add(Steps[i].Id);
            _multiSelectedIds.Add(step.Id);
        }
        else if (toggle)
        {
            if (_multiSelectedIds.Count == 0 && SelectedStep is { } current && IsMultiSelectable(current)) _multiSelectedIds.Add(current.Id);
            if (!_multiSelectedIds.Remove(step.Id)) _multiSelectedIds.Add(step.Id);
        }
        else return false;
        NotifyMultiSelectionChanged();
        return true;
    }

    /// <summary>Ctrl+A(입력란 밖): 유닛의 스텝 전체. 선택할 스텝이 없으면 false.</summary>
    public bool SelectAllSteps()
    {
        var all = Steps.Where(IsMultiSelectable).Select(step => step.Id).ToList();
        if (all.Count == 0) return false;
        _multiSelectedIds.Clear();
        _multiSelectedIds.AddRange(all);
        NotifyMultiSelectionChanged();
        return true;
    }

    /// <summary>Esc·선택 해제 버튼. 선택이 없었으면 false.</summary>
    public bool ClearMultiSelection()
    {
        if (_multiSelectedIds.Count == 0) return false;
        _multiSelectedIds.Clear();
        NotifyMultiSelectionChanged();
        return true;
    }

    private void NotifyMultiSelectionChanged()
    {
        BulkStepEdit.InvalidateReview();
        OnPropertyChanged(nameof(HasMultiSelection));
        OnPropertyChanged(nameof(MultiSelectionText));
        ((RelayCommand)ClearMultiSelectionCommand).RaiseCanExecuteChanged();
        _deletePickedStepsCommand.RaiseCanExecuteChanged();
        _testStepRangeCommand.RaiseCanExecuteChanged();
        RefreshTaskIndicators();
    }

    public ObservableCollection<SequenceDefinition> Sequences { get; } = new();
    public ObservableCollection<SequenceStepEditorItem> Steps => _stepEditors.Items;
    public ObservableCollection<SequenceStepTemplateDefinition> Templates { get; } = new();
    public ObservableCollection<string> ValidationMessages { get; } = new();
    public ObservableCollection<SequenceValidationIssue> ValidationIssues { get; } = new();
    public ObservableCollection<SequenceTaskGroupViewModel> TaskGroups { get; } = new();
    public ObservableCollection<SequenceTaskLaneViewModel> ProcessLanes { get; } = new();
    public ICommand SelectOverviewStepCommand => _selectOverviewStepCommand;
    public ICommand FindBranchExitCommand => _findBranchExitCommand;
    public bool HasBranchExits => _branchExits.Length != 0;
    public event EventHandler? BranchExitRevealRequested;
    public ICommand ChangeFlowZoomCommand => _changeFlowZoomCommand;
    // 매개변수: 100% 기준 흐름 전체가 뷰포트에 들어가는 비율. 25%~100%, 5% 단위로 내려서 전체가 반드시 보이게 한다.
    public ICommand FitFlowCommand => _fitFlowCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is not double ratio || !double.IsFinite(ratio)) return;
        FlowZoom = Math.Floor(Math.Clamp(ratio, 0.25, 1.0) * 20 + 1e-9) / 20;
        StructuralEditStatus = OpenVisionLanguageService.T("Seq.FitAllToast");
    }, _ => !_disposed);
    private RelayCommand? _fitFlowCommand;
    public ICommand BeginRouteDestinationSelectionCommand => _beginRouteDestinationSelectionCommand;
    public ICommand CancelRouteDestinationSelectionCommand => _cancelRouteDestinationSelectionCommand;
    public bool IsSelectingRouteDestination => _routeDestinationProperty is not null;
    public string RouteDestinationSelectionText => !IsSelectingRouteDestination ? string.Empty : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.RouteBand.TitleFormat"),
        $"{SelectedStep?.Order}. {SelectedStep?.DisplayName} · "
        + (_routeDestinationProperty == nameof(SequenceStepEditorItem.FailureStepId) ? "NG" : _routeDestinationProperty == nameof(SequenceStepEditorItem.ErrorStepId)
            ? OpenVisionLanguageService.T("R24.Inspector.AlarmRoute") : StepNextCaption));
    public ICommand CycleEndRouteDestinationCommand => _cycleEndRouteDestinationCommand;
    // spec5:855 거부 문구: 선택 모드를 유지한 채 띠 안에 보인다. 확정·취소·새 선택 시작 때 지운다.
    public string RouteDestinationRejection { get => _routeDestinationRejection; private set { if (SetProperty(ref _routeDestinationRejection, value)) OnPropertyChanged(nameof(HasRouteDestinationRejection)); } }
    public bool HasRouteDestinationRejection => _routeDestinationRejection.Length > 0;
    private string _routeDestinationRejection = string.Empty;
    public bool IsProcessAllUnits
    {
        get => _isProcessAllUnits;
        set { if (!_disposed && SetProperty(ref _isProcessAllUnits, value)) { CancelRouteDestinationSelection(); RefreshProcessLanes(); } }
    }
    public bool IsProcessSummary
    {
        get => _isProcessSummary;
        set { if (!_disposed && SetProperty(ref _isProcessSummary, value)) { CancelRouteDestinationSelection(); RefreshProcessLanes(); } }
    }
    public double FlowZoom
    {
        get => _flowZoom;
        set
        {
            if (_disposed || !double.IsFinite(value) || !SetProperty(ref _flowZoom, Math.Round(Math.Clamp(value, 0.25, 2.5), 2))) return;
            OnPropertyChanged(nameof(FlowZoomText));
            _changeFlowZoomCommand.RaiseCanExecuteChanged();
        }
    }
    public string FlowZoomText => FlowZoom.ToString("P0", CultureInfo.CurrentCulture);
    public int ProcessViewIndex
    {
        get => _processViewIndex;
        set
        {
            if (value is < 0 or > 1 || !SetProperty(ref _processViewIndex, value)) return;
            CancelRouteDestinationSelection();
            OnPropertyChanged(nameof(IsProcessOverview));
            OnPropertyChanged(nameof(IsProcessTable));
            RefreshStepSearch();
        }
    }
    public bool IsProcessOverview { get => ProcessViewIndex == 0; set { if (value) ProcessViewIndex = 0; } }
    public bool IsProcessTable { get => ProcessViewIndex == 1; set { if (value) ProcessViewIndex = 1; } }
    public bool IsProcessSceneVisible
    {
        get => _isProcessSceneVisible;
        set
        {
            if (SetProperty(ref _isProcessSceneVisible, value))
            {
                if (!value) StepTrialSceneSnapshots = null;
                _sequenceViewPreferences?.Update(current => current with { SequenceMiniOpen = value });
            }
        }
    }
    public string StepSearchText
    {
        get => _stepSearchText;
        set
        {
            if (_disposed || _isResolvingStepDraft || !SetProperty(ref _stepSearchText, value ?? string.Empty)) return;
            RefreshStepSearch();
        }
    }

    public int StepSearchMatchCount => _stepSearchMatchCount;
    public string StepSearchStatusText => string.IsNullOrWhiteSpace(StepSearchText) ? string.Empty
        : StepSearchMatchCount == 0 ? OpenVisionLanguageService.T("Sequence.SearchNoMatches")
        : Format("Sequence.SearchMatchCount", StepSearchMatchCount);

    public bool HasSequences => Sequences.Count != 0;
    public bool HasTemplates => Templates.Count != 0;
    public IReadOnlyList<SequenceAuthoringTarget> AvailableUnits => new[] { new SequenceAuthoringTarget("", OpenVisionLanguageService.T("Sequence.CommonSequence"), SequenceAuthoringTargetKind.Unit) }
        .Concat(_project.Stations.SelectMany(station => station.Units).Select(unit => new SequenceAuthoringTarget(unit.Id, unit.Name, SequenceAuthoringTargetKind.Unit))).ToArray();
    public string SelectedUnitId
    {
        get => SelectedSequence?.UnitId ?? string.Empty;
        set
        {
            if (value is null || !IsEditable || IsStepTestBusy || SelectedSequence is null || SelectedUnitId == value || !ResolvePendingStepDraft()) return;
            if (!string.IsNullOrEmpty(value) && _project.Sequences.Any(sequence => sequence != SelectedSequence && sequence.UnitId == value))
            {
                StructuralEditStatus = OpenVisionLanguageService.T("Sequence.UnitAlreadyHasSequence");
                OnPropertyChanged();
                return;
            }
            SelectedSequence.UnitId = string.IsNullOrEmpty(value) ? null : value;
            OnPropertyChanged();
            ReloadUnitRepeatDraft();
            LoadAuthoringTargets();
            LoadSteps();
            Validate();
            DefinitionChanged?.Invoke(this, new SequenceEditorChangedEventArgs(false));
        }
    }

    public string SequenceUnitNameText => SequenceUnit is { } unit
        ? ScreenNames.ExampleLabel(_project, "Unit", unit.Id, unit.Name) : SelectedSequence?.Name ?? string.Empty;
    public string StepListCountText => Format("R24.StepCount", StepCount);

    /// <summary>화면에 보이는 스텝 수. 시안은 끝 표식(Complete/None)을 세지 않는다(26). 시퀀스 편집 · 스텝 · 하단 패널 라벨이 읽는다.</summary>
    public int StepCount => Steps.Count(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None));

    // 왼쪽 스텝 목록만 줄이는 필터(흐름도 StepSearchText와 별개). Steps 자체는 건드리지 않고 별도 뷰만 거른다.
    private System.Windows.Data.ListCollectionView? _filteredSteps;
    private string _stepListSearchText = string.Empty;
    private string _stepListKindFilter = string.Empty;
    public System.ComponentModel.ICollectionView FilteredSteps => _filteredSteps ??= CreateFilteredSteps();
    public string StepListSearchText
    {
        get => _stepListSearchText;
        set { if (SetProperty(ref _stepListSearchText, value ?? string.Empty)) ResetStepListPage(); }
    }
    // 분야 칩 키: 빈 글 = 전체, 그 외 SequenceStepListFilter.Categories.
    public string StepListKindFilter
    {
        get => _stepListKindFilter;
        set { if (SetProperty(ref _stepListKindFilter, value ?? string.Empty)) ResetStepListPage(); }
    }
    public IReadOnlyList<SequenceStepChip> StepKindOptions => new[] { string.Empty }.Concat(SequenceStepListFilter.Categories)
        .Select(key => { var name = OpenVisionLanguageService.T(key.Length == 0 ? "Seq.KindAll" : "Seq.Chip." + key); var count = Steps.Count(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None) && (key.Length == 0 || SequenceStepListFilter.CategoryOf(step.Action) == key)).ToString(); return new SequenceStepChip(key, $"{name} {count}", name, count); }).ToArray();

    // 한 번에 40개까지 보인다. _stepListVisible은 조건에 맞는 스텝 중 앞쪽 _stepListLimit개.
    private int _stepListLimit = SequenceStepListFilter.PageSize;
    private int _stepListMatchCount;
    private HashSet<SequenceStepEditorItem> _stepListVisible = [];
    private RelayCommand? _showMoreStepsCommand;
    private RelayCommand? _showAllStepsCommand;
    // FilteredSteps를 처음 만들 때 목록 상태가 채워지므로 읽기 전에 만든다.
    public string StepListShownText => EnsureStepList() ? Format("Seq.ListShown", _stepListVisible.Count, _stepListMatchCount) : string.Empty;
    public bool CanShowMoreSteps => EnsureStepList() && _stepListMatchCount > _stepListVisible.Count;
    public bool HasNoStepListMatch => EnsureStepList() && _stepListMatchCount == 0;
    private bool EnsureStepList() => FilteredSteps is not null;
    public string StepListMoreText => Format("Seq.ListMore", SequenceStepListFilter.PageSize);
    public ICommand ShowMoreStepsCommand => _showMoreStepsCommand ??= new RelayCommand(_ => { _stepListLimit += SequenceStepListFilter.PageSize; RefreshStepList(); });
    public ICommand ShowAllStepsCommand => _showAllStepsCommand ??= new RelayCommand(_ => { _stepListLimit = int.MaxValue; RefreshStepList(); });

    private void ResetStepListPage() { _stepListLimit = SequenceStepListFilter.PageSize; RefreshStepList(); }

    private void RefreshStepList()
    {
        var matches = Steps.Where(MatchesStepListFilter).ToList();
        _stepListMatchCount = matches.Count;
        _stepListVisible = matches.Take(_stepListLimit).ToHashSet();
        _filteredSteps?.Refresh();
        OnPropertyChanged(nameof(StepListShownText));
        OnPropertyChanged(nameof(CanShowMoreSteps));
        OnPropertyChanged(nameof(HasNoStepListMatch));
    }

    private System.Windows.Data.ListCollectionView CreateFilteredSteps()
    {
        var view = new System.Windows.Data.ListCollectionView(Steps) { Filter = item => item is SequenceStepEditorItem step && _stepListVisible.Contains(step) };
        _filteredSteps = view;
        Steps.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(StepKindOptions));
            RefreshStepList();
        };
        RefreshStepList();
        return view;
    }

    private bool MatchesStepListFilter(SequenceStepEditorItem step)
    {
        if (_stepListKindFilter.Length > 0 && SequenceStepListFilter.CategoryOf(step.Action) != _stepListKindFilter) return false;
        string query = _stepListSearchText.Trim();
        // 종류 칩을 분야 칩으로 바꾼 뒤에도 종류 이름으로 거를 수 있게 검색에 종류 이름을 넣는다.
        return query.Length == 0 || new[] { step.Id, step.DisplayName, step.StepListTargetText, step.TargetId, StepChannelCode(step), step.StepListActionText }.Any(text => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
    }
    // 장치 코드(AX/CAM/DI/DO/SYS)는 시뮬레이션 장치 줄과 같은 규칙(SimulationDeviceRow.ResolveChannelCode: 장치마다 번호 1개, 접두어별 장치 순서 0부터, 채널 없는 장치는 SYS)을 쓴다. 스텝이 가리키는 장치의 배치 부품으로 찾고, 장치가 없으면 빈 글.
    private string StepChannelCode(SequenceStepEditorItem step) => string.IsNullOrEmpty(step.TargetId) ? string.Empty
        : _project.Layouts.SelectMany(layout => layout.Components).Where(component => component.BehaviorBindingId == step.TargetId && component.Kind != OpenVisionLab.Machine.Core.Layouts.LayoutComponentKind.Workpiece)
            .Select(component => OpenVisionLab.MachineStudio.ViewModel.SimulationDeviceRow.ResolveChannelCode(new LayoutItem(component, 1, false), _project)).FirstOrDefault(code => code.Length > 0) ?? string.Empty;
    public bool CanChooseStepTemplate => CanInsertAtSelection() && HasTemplates;
    // 스텝 종류 창의 원인 카드: 분기가 있는 시퀀스에서 고른 스텝 뒤에 넣을 수 없을 때만 이유와 고칠 방법을 보인다(사용자 결정 2026-12-05).
    // 읽기 전용 · 시험 중 · 시퀀스 없음은 기존 잠금 안내가 맡으므로 빈 글이다.
    public string StepInsertBlockedText =>
        _disposed || !IsEditable || IsStepTestBusy || SelectedSequence is null || CanInsertAtSelection() ? string.Empty
        : SelectedStep is null
            ? OpenVisionLanguageService.T("R40.StepInsertBlocked.NoSelection")
            : OpenVisionLanguageService.T("R40.StepInsertBlocked.Branch");
    public bool CanChooseCameraStepTemplate => CanChangeCameraStructure() && HasTemplates;
    public bool HasStepTestStatus => IsStepTestRunning || StepTestResult is not null || !string.IsNullOrEmpty(_stepTestErrorText);
    public bool HasSequenceUnit => SequenceUnit is not null;
    public string UnitRepeatCount { get => _unitRepeatCount; set => SetProperty(ref _unitRepeatCount, value ?? ""); }
    private IEnumerable<MachineUnitDefinition> AllUnits => _project.Stations.SelectMany(station => station.Units);

    /// <summary>R5Q5: 유닛이 2개 이상일 때만 "투입" 칸을 보인다.</summary>
    public bool HasReceiveFromChoice => SequenceUnit is not null && AllUnits.Count() >= 2;

    /// <summary>R5Q5: 새 제품(기본) + 다른 유닛에서 받기. 자기 자신과, 그 유닛에서 앞 유닛을 따라가면 이 유닛으로 돌아오는(고리) 유닛은 뺀다.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ReceiveFromOptions
    {
        get
        {
            var options = new List<KeyValuePair<string, string>> { new(string.Empty, OpenVisionLanguageService.T("Sequence.ReceiveNewProduct")) };
            if (SequenceUnit is not { } self) return options;
            foreach (var candidate in UnitSequenceGenerationWorkflow.ReceiveFromCandidates(_project, self.Id))
                options.Add(new(candidate.Id, Format("Sequence.ReceiveFromUnit", candidate.Name)));
            return options;
        }
    }

    public string SelectedReceiveFromUnitId
    {
        get => SequenceUnit?.ReceiveFromUnitId ?? string.Empty;
        set
        {
            value ??= string.Empty;
            if (BlockIfEditLocked() || _disposed || !IsEditable || SequenceUnit is not { } unit || (unit.ReceiveFromUnitId ?? string.Empty) == value
                || !UnitSequenceGenerationWorkflow.CanSetReceiveFrom(_project, unit.Id, value))
            {
                OnPropertyChanged(nameof(SelectedReceiveFromUnitId));
                return;
            }
            // R5Z18: 받기로 바꿔도 이 유닛의 투입 스텝은 지우지 않는다(엔진이 그 스텝에서 앞 유닛 제품을 받는다).
            // R5ZH1 · R5ZL0: 첫 스텝 이름이 이전 상태의 기본 이름 그대로일 때만 새 상태의 기본 이름으로 바꾼다. 직접 고친 이름은 둔다.
            bool renamed = UnitSequenceGenerationWorkflow.WriteReceiveFrom(_project, unit, value, SelectedSequence is { } sequence ? [sequence] : []);
            if (renamed) LoadSteps(SelectedStep?.Id);
            StructuralEditStatus = value.Length == 0 ? string.Empty : OpenVisionLanguageService.T("Sequence.ReceiveFromKeptFeed");
            OnPropertyChanged(nameof(SelectedReceiveFromUnitId));
            Validate();
            DefinitionChanged?.Invoke(this, new SequenceEditorChangedEventArgs(false));
        }
    }

    private MachineUnitDefinition? SequenceUnit => _project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == SelectedSequence?.UnitId);
    public bool IsSelectedUnitSequenceEmpty => SelectedSequence?.Steps.Count is null or 0;

    // 셸이 스텝 편집 · 배치 편집 기록 뒤 RefreshGenerationState로 변경 알림을 낸다(값은 읽을 때마다 레시피에서 계산한다).
    public SequenceGenerationState GenerationState
    {
        get
        {
            if (_disposed || SequenceUnit is not { } unit || SelectedSequence is not { } sequence) return SequenceGenerationState.None;
            if (unit.SequenceGeneration is not { } generation) return sequence.Steps.Count == 0 || sequence.Steps is [{ Action: SequenceStepAction.Complete }] ? SequenceGenerationState.None : SequenceGenerationState.Different;
            if (!generation.Enabled) return SequenceGenerationState.Off;
            var merge = KeptEditsMerge(generation, sequence);
            return merge.EditedFieldCount + merge.ManualStepCount == 0 ? SequenceGenerationState.On : SequenceGenerationState.OnKeepsEdits;
        }
    }

    public string GenerationStateText => GenerationState switch
    {
        SequenceGenerationState.Different => OpenVisionLanguageService.T("SequenceGeneration.StateDifferent"),
        SequenceGenerationState.On => OpenVisionLanguageService.T("SequenceGeneration.StateOn"),
        SequenceGenerationState.OnKeepsEdits => OpenVisionLanguageService.T("SequenceGeneration.StateKeep"),
        SequenceGenerationState.Off => OpenVisionLanguageService.T("SequenceGeneration.StateOff"),
        _ => OpenVisionLanguageService.T("SequenceGeneration.Generate")
    };

    public string GenerationHintText
    {
        get
        {
            var state = GenerationState;
            if (state is SequenceGenerationState.None) return string.Empty;
            if (state is SequenceGenerationState.On) return OpenVisionLanguageService.T("SequenceGeneration.StateOnHint");
            if (state is SequenceGenerationState.Off) return OpenVisionLanguageService.T("SequenceGeneration.StateOffHint");
            var unit = SequenceUnit!;
            var sequence = SelectedSequence!;
            if (state is SequenceGenerationState.OnKeepsEdits)
            {
                var merge = KeptEditsMerge(unit.SequenceGeneration!, sequence);
                return Format("SequenceGeneration.StateKeepHint", merge.EditedFieldCount, merge.ManualStepCount);
            }

            // 첫 생성(기준선 없음)에서 지워질 스텝. Regenerate는 이 상태의 설명 문구에서만 돌린다.
            var removedIds = UnitSequenceGenerator.Regenerate(_project, unit.Id, UnitSequenceGenerationWorkflow.StepName).Merge.RemovedStepIds.ToHashSet(StringComparer.Ordinal);
            var removed = sequence.Steps.Where(step => removedIds.Contains(step.Id)).ToList();
            return Format("SequenceGeneration.StateDifferentHint", removed.Count, string.Join(", ", removed.Take(3).Select(step => step.Name)));
        }
    }

    // 시안 r225AutoInfo: 상태 칩을 누르면 상태 설명 창을 연다. 꺼짐(자동 결과와 다름 포함)이면 지금 다시 만들 수 있고, 고친 값 유지이면 자동 생성을 끌 수 있다.
    // 끈 뒤에는 장치를 넣을 때 다시 만들기 · 붙이기를 묻는다(LayoutAuthoringHistoryViewModel의 손댄 시퀀스 창).
    public SequenceGenerationInfoAction GenerationInfoAction => GenerationState switch
    {
        SequenceGenerationState.Off or SequenceGenerationState.Different => SequenceGenerationInfoAction.Regenerate,
        SequenceGenerationState.OnKeepsEdits => SequenceGenerationInfoAction.TurnOff,
        _ => SequenceGenerationInfoAction.None
    };

    public string GenerationInfoActionText => GenerationInfoAction switch
    {
        SequenceGenerationInfoAction.Regenerate => OpenVisionLanguageService.Tr("다시 만들기 (고친 값 유지)"),
        SequenceGenerationInfoAction.TurnOff => OpenVisionLanguageService.Tr("자동 생성 끄기 (장치를 넣을 때마다 묻기)"),
        _ => string.Empty
    };

    // 장치 라이브러리 팔레트 칩 전용 문구. 시퀀스 편집 머리 칩(GenerationStateText)은 시안 문구가 달라 따로 둔다. 시안에 문구가 없는 상태는 기존 값을 쓴다.
    // 시안 v21: 꺼진 두 상태는 "꺼짐" 대신 어떤 시퀀스인지와 장치를 넣으면 묻는다는 것을 적는다(위 [기본 스텝 자동 연결] 체크와 반대로 읽히지 않게).
    public string PaletteGenerationStateText => GenerationState switch
    {
        SequenceGenerationState.On => OpenVisionLanguageService.T("Palette.AutoSequence.StateOn", "시퀀스 자동 생성 켜짐", "시퀀스 자동 생성 켜짐"),
        SequenceGenerationState.Different => OpenVisionLanguageService.T("Palette.AutoSequence.StateDifferent", "예제 · 손으로 만든 시퀀스 · 장치를 넣으면 물어봄", "Example or hand-built sequence · asks when you add a device"),
        SequenceGenerationState.Off => OpenVisionLanguageService.T("Palette.AutoSequence.StateOff", "스텝을 고친 시퀀스 · 장치를 넣으면 물어봄", "Edited sequence · asks when you add a device"),
        // 시안 03·04: 유닛 시퀀스가 아직 없어도 칩은 설정값(autoStages 기본 켜짐)대로 "켜짐"을 보인다. 누르면 기존 [기본 시퀀스 자동 생성] 동작이 그대로 돈다.
        SequenceGenerationState.None => OpenVisionLanguageService.T("Palette.AutoSequence.StateOn", "시퀀스 자동 생성 켜짐", "시퀀스 자동 생성 켜짐"),
        _ => GenerationStateText
    };

    public string PaletteGenerationHintText => GenerationState switch
    {
        SequenceGenerationState.On => OpenVisionLanguageService.T("Palette.AutoSequence.HintOn", "장치를 넣으면 이 유닛 시퀀스를 장치 배치에 맞춰 다시 만듭니다. 스텝을 고치면 꺼집니다.", "장치를 넣으면 이 유닛 시퀀스를 장치 배치에 맞춰 다시 만듭니다. 스텝을 고치면 꺼집니다."),
        SequenceGenerationState.Different => OpenVisionLanguageService.T("Palette.AutoSequence.HintDifferent", "이 시퀀스는 자동 생성 결과와 다릅니다(예제 · 형태 카드에서 왔거나 손으로 만든 시퀀스). 장치를 넣으면 다시 만들기 · 붙이기를 묻습니다. 누르면 지금 다시 만들 수 있습니다.", "이 시퀀스는 자동 생성 결과와 다릅니다(예제 · 형태 카드에서 왔거나 손으로 만든 시퀀스). 장치를 넣으면 다시 만들기 · 붙이기를 묻습니다. 누르면 지금 다시 만들 수 있습니다."),
        _ => GenerationHintText
    };

    // 기준선과 현재 스텝을 병합해 사용자가 고친 필드 수와 직접 넣은 스텝 수를 센다(기준선이 비어 있으면 없는 것으로 본다).
    private static UnitSequenceMergeResult KeptEditsMerge(UnitSequenceGenerationDefinition generation, SequenceDefinition sequence)
    {
        IReadOnlyList<SequenceStepDefinition>? baseline = generation.Baseline is { Count: > 0 } saved ? saved : null;
        return UnitSequenceGenerator.Merge(baseline, sequence.Steps, baseline ?? []);
    }

    /// <summary>자동 생성 상태 칩을 지금 레시피 값으로 다시 읽게 한다. 끄기 · 켜기 · 스텝 편집 · 실행 취소처럼 시퀀스 객체가 그대로인 편집 뒤에 셸이 부른다(I 3장 2번: 끈 뒤에도 "자동 생성 켜짐").</summary>
    internal void RefreshGenerationState()
    {
        if (!_disposed) RaiseGenerationStateChanged();
    }

    private void RaiseGenerationStateChanged()
    {
        OnPropertyChanged(nameof(IsSelectedUnitSequenceEmpty));
        OnPropertyChanged(nameof(GenerationState));
        OnPropertyChanged(nameof(GenerationStateText));
        OnPropertyChanged(nameof(GenerationHintText));
        OnPropertyChanged(nameof(PaletteGenerationStateText));
        OnPropertyChanged(nameof(PaletteGenerationHintText));
    }

    public IReadOnlyList<SequenceAuthoringTarget> AxisStepTargets => _disposed || SelectedSequence is null || !_project.Sequences.Contains(SelectedSequence)
        ? [] : _targetCatalog.GetTargetsForSequence(_targetCatalog.Build(_project, SelectedSequence.UnitId).AuthoringTargets, SelectedSequence)
            .Where(target => target.Kind == SequenceAuthoringTargetKind.Axis && _project.Axes.Count(axis => axis.Id == target.Id) == 1).ToArray();
    public IReadOnlyList<SequenceStepTemplateDefinition> AxisStepTemplates => _templateCatalog.Templates
        .Where(template => template.Action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone).ToArray();
    public string AxisStepTargetId
    {
        get => _axisStepTargetId;
        set
        {
            if (_disposed || !IsEditable || IsStepTestBusy || !SetProperty(ref _axisStepTargetId, value ?? string.Empty)) return;
            RefreshAxisStepAuthoring();
        }
    }
    public string AxisStepTemplateId
    {
        get => _axisStepTemplateId;
        set
        {
            if (_disposed || !IsEditable || IsStepTestBusy || !AxisStepTemplates.Any(template => template.Id == value) || !SetProperty(ref _axisStepTemplateId, value)) return;
            RefreshAxisStepAuthoring();
        }
    }
    public SequenceAuthoringTarget? AxisStepTarget => AxisStepTargets.SingleOrDefault(target => target.Id == _axisStepTargetId);
    public SequenceStepDefinition? AxisStepPreview
    {
        get
        {
            if (SelectedSequence is not { } sequence || AxisStepTarget is not { } target) return null;
            return CreateTemplateDraft(_axisStepTemplateId, $"step-{NextStepOrdinal(sequence)}", [target]).Step;
        }
    }
    // 역할 실습 R1(웨이퍼, 2026-12-06): 카탈로그 기본 이름이 영어("Move axis to home", "Wait for axis done")라 그대로 스텝 이름이 되었다.
    // 축 스텝은 KO/EN 카탈로그 문구에 대상 축의 화면 이름(장비 배치에서 지은 스테이지 이름)을 넣어 이름을 붙인다. 다른 종류는 카탈로그 이름 그대로다.
    private SequenceStepDraftResult CreateTemplateDraft(string? templateId, string? stepId, IEnumerable<SequenceAuthoringTarget> targets,
        SequenceStepDefinition? previousStep = null, bool autoSelectOnlyWhenUnambiguous = false)
    {
        var draft = _templateCatalog.CreateDraft(templateId, stepId, targets, previousStep, autoSelectOnlyWhenUnambiguous);
        if (draft.Step is { Action: SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone } step)
            step.Name = ScreenNames.AxisName(_project, step.TargetId) is { Length: > 0 } axisName
                ? UnitSequenceGenerationWorkflow.StepName(step.Action == SequenceStepAction.MoveAxis ? "axis-move" : "axis-wait", axisName)
                : OpenVisionLanguageService.T("Sequence.Template." + templateId, step.Name, step.Name); // 대상 축을 아직 고르지 않은 경우
        // 역할 검증 3회차(비전 얼라인): 신호 스텝도 카탈로그의 영어 이름("Set output ON")이 그대로 스텝 이름이 되었다. 대상을 고른 신호 스텝은 자동 이름 규칙으로 짓는다.
        else if (draft.Step is { Action: SequenceStepAction.SetSignal or SequenceStepAction.WaitSignal, TargetId.Length: > 0 } signalStep
            && SequenceStepNameBuilder.Build(signalStep, targets.ToList(), [], _project.Axes) is { } signalName)
            signalStep.Name = signalName;
        else if (draft.Step is { Action: SequenceStepAction.WaitAnalogRange or SequenceStepAction.BranchAnalogRange } analogStep)
            analogStep.Name = OpenVisionLanguageService.T("Sequence.Template." + templateId);
        return draft;
    }

    public string AxisStepPreviewValue => AxisStepPreview is not { Parameter.Length: > 0 } preview ? "—"
        : preview.Parameter + (_project.Axes.FirstOrDefault(axis => axis.Id == preview.TargetId)?.Unit is { Length: > 0 } unit ? " " + unit : string.Empty);
    public string AxisStepPreviewTimeout => AxisStepPreview is { TimeoutMs: > 0 } preview ? preview.TimeoutMs.ToString(CultureInfo.CurrentCulture) : "—";

    public IReadOnlyList<SequenceAuthoringTarget> CameraStepTargets => _disposed || SelectedSequence is null || !_project.Sequences.Contains(SelectedSequence)
        ? [] : _targetCatalog.GetTargetsForSequence(_targetCatalog.Build(_project, SelectedSequence.UnitId).AuthoringTargets, SelectedSequence)
            .Where(target => target.Kind == SequenceAuthoringTargetKind.Camera && _project.Devices.Count(device => device.Id == target.Id) == 1).ToArray();
    public string CameraStepTargetId
    {
        get => _cameraStepTargetId;
        set
        {
            if (_disposed || !IsEditable || IsStepTestBusy || !SetProperty(ref _cameraStepTargetId, value ?? string.Empty)) return;
            RefreshCameraStepAuthoring();
        }
    }
    public SequenceAuthoringTarget? CameraStepTarget => CameraStepTargets.SingleOrDefault(target => target.Id == _cameraStepTargetId);
    public SequenceStepDefinition? CameraStepPreview => SelectedSequence is not { } sequence || CameraStepTarget is not { } target
        ? null : CreateTemplateDraft("trigger-camera", $"step-{NextStepOrdinal(sequence)}", [target]).Step;
    public string CameraStepHint => OpenVisionLanguageService.T(CameraStepTargets.Count == 0 ? "R40.CameraStepNoTargets" : "R40.CameraStepHint");
    public string CameraStepPreviewRecipe => CameraStepPreview?.Parameter ?? "—";
    public string CameraStepPreviewTimeout => CameraStepPreview?.TimeoutMs.ToString(CultureInfo.CurrentCulture) ?? "—";

    public IReadOnlyList<SequenceAuthoringTarget> SignalStepTargets => _disposed || SelectedSequence is null || !_project.Sequences.Contains(SelectedSequence)
        ? [] : _targetCatalog.GetTargetsForSequence(_targetCatalog.Build(_project, SelectedSequence.UnitId).AuthoringTargets, SelectedSequence)
            .Where(target => (target.Kind is SequenceAuthoringTargetKind.DigitalInput or SequenceAuthoringTargetKind.DigitalOutput
                || target.Kind == SequenceAuthoringTargetKind.AnalogInput && SequenceStepTemplateCatalog.IsActionAvailable(SequenceStepAction.WaitAnalogRange))
                && !string.IsNullOrWhiteSpace(target.Id) && _project.Channels.Count(channel => channel.Id == target.Id) == 1).ToArray();
    public IReadOnlyList<SequenceStepTemplateDefinition> SignalStepTemplates => SignalStepTarget is not { } target ? []
        : _templateCatalog.Templates.Where(template => (template.Action is SequenceStepAction.SetSignal or SequenceStepAction.WaitSignal
            or SequenceStepAction.WaitAnalogRange or SequenceStepAction.BranchAnalogRange) && template.TargetKinds.Contains(target.Kind)).ToArray();
    public string SignalStepTargetId
    {
        get => _signalStepTargetId;
        set
        {
            if (_disposed || !IsEditable || IsStepTestBusy || !SetProperty(ref _signalStepTargetId, value ?? string.Empty)) return;
            _signalStepTemplateId = string.Empty;
            RefreshSignalStepAuthoring();
        }
    }
    public string SignalStepTemplateId
    {
        get => _signalStepTemplateId;
        set
        {
            value ??= string.Empty;
            if (_disposed || !IsEditable || IsStepTestBusy || value.Length > 0 && !SignalStepTemplates.Any(template => template.Id == value)
                || !SetProperty(ref _signalStepTemplateId, value)) return;
            RefreshSignalStepAuthoring();
        }
    }
    public SequenceAuthoringTarget? SignalStepTarget => SignalStepTargets.SingleOrDefault(target => target.Id == _signalStepTargetId);
    public string SignalStepTargetKindText => SignalStepTarget?.Kind switch
    {
        SequenceAuthoringTargetKind.DigitalInput => OpenVisionLanguageService.T("Io.DigitalInput"),
        SequenceAuthoringTargetKind.DigitalOutput => OpenVisionLanguageService.T("Io.DigitalOutput"),
        SequenceAuthoringTargetKind.AnalogInput => OpenVisionLanguageService.T("Io.AnalogInput"),
        _ => string.Empty
    };
    public bool HasSignalAnalogRange => _signalStepTemplateId is "wait-analog-range" or "branch-analog-range";
    public bool HasSignalAnalogBranch => _signalStepTemplateId == "branch-analog-range";
    public string SignalMinimum { get => _signalMinimum; set { if (SetProperty(ref _signalMinimum, value)) RefreshSignalDraftValidation(); } }
    public string SignalMaximum { get => _signalMaximum; set { if (SetProperty(ref _signalMaximum, value)) RefreshSignalDraftValidation(); } }
    public string? SignalInRangeStepId { get => _signalInRangeStepId; set { if (SetProperty(ref _signalInRangeStepId, value)) RefreshSignalDraftValidation(); } }
    public string? SignalOutsideRangeStepId { get => _signalOutsideRangeStepId; set { if (SetProperty(ref _signalOutsideRangeStepId, value)) RefreshSignalDraftValidation(); } }
    public IReadOnlyList<KeyValuePair<string, string>> SignalBranchDestinations => SelectedSequence is { } sequence
        ? sequence.Steps.Skip(InsertionIndex(sequence, SelectedStep))
            .Select(step => KeyValuePair.Create(step.Id, SequenceLaneModelBuilder.StepLabel(sequence, step.Id))).ToArray() : [];
    private string SignalRangeParameter => $"{SequenceStepEditorItem.SerializeAnalogLimit(SignalMinimum)};{SequenceStepEditorItem.SerializeAnalogLimit(SignalMaximum)}";
    public string SignalStepError
    {
        get
        {
            if (!HasSignalAnalogRange) return string.Empty;
            var keys = new List<string>();
            if (string.IsNullOrWhiteSpace(SignalMinimum)) keys.Add("Sequence.AnalogMinimumMissing");
            if (string.IsNullOrWhiteSpace(SignalMaximum)) keys.Add("Sequence.AnalogMaximumMissing");
            if (keys.Count == 0 && !AnalogSequenceRange.TryParse(SignalRangeParameter, out _)) keys.Add("Sequence.AnalogRangeInvalid");
            if (HasSignalAnalogBranch)
            {
                var destinations = SignalBranchDestinations;
                if (!destinations.Any(option => option.Key == SignalInRangeStepId)) keys.Add("Sequence.AnalogInRangeMissing");
                if (!destinations.Any(option => option.Key == SignalOutsideRangeStepId)) keys.Add("Sequence.AnalogOutsideRangeMissing");
            }
            return string.Join(" ", keys.Select(key => OpenVisionLanguageService.T(key)));
        }
    }
    public SequenceStepDefinition? SignalStepPreview => SelectedSequence is not { } sequence || SignalStepTarget is not { } target
        || SignalStepTemplates.FirstOrDefault(candidate => candidate.Id == _signalStepTemplateId) is not { } template
        ? null : CreateTemplateDraft(template.Id, $"step-{NextStepOrdinal(sequence)}", [target]).Step;
    public string SignalStepPreviewValue => HasSignalAnalogRange && AnalogSequenceRange.TryParse(SignalRangeParameter, out _)
        ? $"{SignalMinimum}–{SignalMaximum} {SignalStepTarget?.EngineeringUnit}".TrimEnd()
        : SignalStepPreview?.Parameter switch { "true" => "ON", "false" => "OFF", _ => "—" };
    public string SignalStepPreviewTimeout => SignalStepPreview?.TimeoutMs.ToString(CultureInfo.CurrentCulture) ?? "—";
    public string SignalStepHint => OpenVisionLanguageService.T(SignalStepTargets.Count == 0 ? "R40.SignalStepNoTargets" : "R40.SignalStepHint");

    public IReadOnlyList<SequenceAuthoringTarget> SubsequenceStepTargets => _disposed || SelectedSequence is null || !_project.Sequences.Contains(SelectedSequence)
        ? [] : _targetCatalog.GetTargetsForSequence(_targetCatalog.Build(_project, SelectedSequence.UnitId).AuthoringTargets, SelectedSequence)
            .Where(target => target.Kind == SequenceAuthoringTargetKind.Subsequence && !string.IsNullOrWhiteSpace(target.Id)
                && _project.Sequences.Count(sequence => sequence.Id == target.Id) == 1).ToArray();
    public string SubsequenceStepTargetId
    {
        get => _subsequenceStepTargetId;
        set
        {
            if (_disposed || !IsEditable || IsStepTestBusy || !SetProperty(ref _subsequenceStepTargetId, value ?? string.Empty)) return;
            RefreshSubsequenceStepAuthoring();
        }
    }
    public SequenceAuthoringTarget? SubsequenceStepTarget => SubsequenceStepTargets.SingleOrDefault(target => target.Id == _subsequenceStepTargetId);
    public SequenceStepDefinition? SubsequenceStepPreview => SelectedSequence is not { } sequence || SubsequenceStepTarget is not { } target
        ? null : CreateTemplateDraft("call-subsequence", $"step-{NextStepOrdinal(sequence)}", [target]).Step;
    public string SubsequenceStepPreviewTimeout => SubsequenceStepPreview?.TimeoutMs.ToString(CultureInfo.CurrentCulture) ?? "—";
    public string SubsequenceStepHint => OpenVisionLanguageService.T(SubsequenceStepTargets.Count == 0 ? "R40.SubsequenceStepNoTargets" : "R40.SubsequenceStepHint");

    public SequenceAuthoringTarget? UnitStepTarget => _disposed || SelectedSequence is null || !_project.Sequences.Contains(SelectedSequence)
        ? null : _targetCatalog.GetTargetsForSequence(_targetCatalog.Build(_project, SelectedSequence.UnitId).AuthoringTargets, SelectedSequence)
            .SingleOrDefault(target => target.Kind == SequenceAuthoringTargetKind.Unit && !string.IsNullOrWhiteSpace(target.Id)
                && _project.Stations.SelectMany(station => station.Units).Count(unit => unit.Id == target.Id) == 1);
    public string UnitStepTargetText => UnitStepTarget?.Name ?? "—";
    public IReadOnlyList<SequenceStepTemplateDefinition> UnitStepTemplates => UnitStepTarget is null ? [] : _templateCatalog.Templates
        .Where(template => template.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece).ToArray();
    public string UnitStepTemplateId
    {
        get => _unitStepTemplateId;
        set
        {
            value ??= string.Empty;
            if (_disposed || !IsEditable || IsStepTestBusy || value.Length > 0 && !UnitStepTemplates.Any(template => template.Id == value)) return;
            string targetId = UnitStepTarget?.Id ?? string.Empty;
            bool targetChanged = _unitStepTargetId != targetId;
            _unitStepTargetId = targetId;
            if (!SetProperty(ref _unitStepTemplateId, value) && !targetChanged) return;
            RefreshUnitStepAuthoring();
        }
    }
    public SequenceStepDefinition? UnitStepPreview => SelectedSequence is not { } sequence || UnitStepTarget is not { } target || target.Id != _unitStepTargetId
        || UnitStepTemplates.FirstOrDefault(candidate => candidate.Id == _unitStepTemplateId) is not { } template
        ? null : CreateTemplateDraft(template.Id, $"step-{NextStepOrdinal(sequence)}", [target]).Step;
    public string UnitStepPreviewValue => UnitStepPreview?.Parameter == "auto" ? OpenVisionLanguageService.T("MaterialFlow.AutoRoute") : "—";
    public string UnitStepPreviewTimeout => UnitStepPreview?.TimeoutMs.ToString(CultureInfo.CurrentCulture) ?? "—";
    public string UnitStepHint => OpenVisionLanguageService.T(UnitStepTarget is null ? "R40.UnitStepNoTarget" : "R40.UnitStepHint");

    public IReadOnlyList<SequenceAuthoringTarget> TransferStepTargets => UnitStepTarget is null ? []
        : _targetCatalog.Build(_project, SelectedSequence!.UnitId).AuthoringTargets
            .Where(target => target.Kind == SequenceAuthoringTargetKind.Conveyor && !string.IsNullOrWhiteSpace(target.Id))
            .GroupBy(target => target.Id, StringComparer.Ordinal).Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
    public IReadOnlyList<SequenceAuthoringTarget> TransferStepDestinations => UnitStepTarget is not { } owner ? []
        : _targetCatalog.Build(_project, SelectedSequence!.UnitId).AuthoringTargets
            .Where(target => target.Kind == SequenceAuthoringTargetKind.Unit && target.Id != owner.Id && !string.IsNullOrWhiteSpace(target.Id)
                && _project.Stations.SelectMany(station => station.Units).Count(unit => unit.Id == target.Id) == 1).ToArray();
    public string TransferStepTargetId
    {
        get => _transferStepTargetId;
        set
        {
            if (_disposed || !IsEditable || IsStepTestBusy) return;
            string ownerId = UnitStepTarget?.Id ?? string.Empty;
            bool ownerChanged = _transferStepOwnerId != ownerId;
            if (ownerChanged) { _transferStepTargetId = string.Empty; _transferStepDestinationId = string.Empty; }
            _transferStepOwnerId = ownerId;
            if (!SetProperty(ref _transferStepTargetId, value ?? string.Empty) && !ownerChanged) return;
            RefreshTransferStepAuthoring();
        }
    }
    public string TransferStepDestinationId
    {
        get => _transferStepDestinationId;
        set
        {
            if (_disposed || !IsEditable || IsStepTestBusy) return;
            string ownerId = UnitStepTarget?.Id ?? string.Empty;
            bool ownerChanged = _transferStepOwnerId != ownerId;
            if (ownerChanged) { _transferStepTargetId = string.Empty; _transferStepDestinationId = string.Empty; }
            _transferStepOwnerId = ownerId;
            if (!SetProperty(ref _transferStepDestinationId, value ?? string.Empty) && !ownerChanged) return;
            RefreshTransferStepAuthoring();
        }
    }
    public SequenceAuthoringTarget? TransferStepTarget => TransferStepTargets.SingleOrDefault(target => target.Id == _transferStepTargetId);
    public SequenceAuthoringTarget? TransferStepDestination => TransferStepDestinations.SingleOrDefault(target => target.Id == _transferStepDestinationId);
    public SequenceStepDefinition? TransferStepPreview
    {
        get
        {
            if (SelectedSequence is not { } sequence || UnitStepTarget is not { } owner || owner.Id != _transferStepOwnerId
                || TransferStepTarget is not { } target || TransferStepDestination is not { } destination) return null;
            var step = CreateTemplateDraft("transfer-unit", $"step-{NextStepOrdinal(sequence)}", [target]).Step;
            if (step is not null) step.DestinationUnitId = destination.Id;
            return step;
        }
    }
    public string TransferStepPreviewValue => TransferStepPreview is { } step ? step.Parameter + " s" : "—";
    public string TransferStepPreviewTimeout => TransferStepPreview?.TimeoutMs.ToString(CultureInfo.CurrentCulture) ?? "—";
    public string TransferStepHint => OpenVisionLanguageService.T(TransferStepTargets.Count == 0 || TransferStepDestinations.Count == 0 ? "R40.TransferStepUnavailable" : "R40.TransferStepHint");

    public IReadOnlyList<SequenceAuthoringTarget> WorkpieceStepTargets => _disposed || SelectedSequence is null || !_project.Sequences.Contains(SelectedSequence) ? []
        : _targetCatalog.Build(_project, SelectedSequence.UnitId).WorkpieceTargets.Where(target => !string.IsNullOrWhiteSpace(target.Id))
            .GroupBy(target => target.Id, StringComparer.Ordinal).Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
    public IReadOnlyList<SequenceStepTemplateDefinition> WorkpieceStepTemplates => WorkpieceStepTarget is null ? [] : _templateCatalog.Templates
        .Where(template => template.Action is SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece).ToArray();
    public string WorkpieceStepTargetId
    {
        get => _workpieceStepTargetId;
        set
        {
            if (_disposed || !IsEditable || IsStepTestBusy || !SetProperty(ref _workpieceStepTargetId, value ?? string.Empty)) return;
            _workpieceStepTemplateId = string.Empty;
            RefreshWorkpieceStepAuthoring();
        }
    }
    public string WorkpieceStepTemplateId
    {
        get => _workpieceStepTemplateId;
        set
        {
            value ??= string.Empty;
            if (_disposed || !IsEditable || IsStepTestBusy || value.Length > 0 && !WorkpieceStepTemplates.Any(template => template.Id == value)
                || !SetProperty(ref _workpieceStepTemplateId, value)) return;
            RefreshWorkpieceStepAuthoring();
        }
    }
    public SequenceAuthoringTarget? WorkpieceStepTarget => WorkpieceStepTargets.SingleOrDefault(target => target.Id == _workpieceStepTargetId);
    public SequenceStepDefinition? WorkpieceStepPreview
    {
        get
        {
            if (SelectedSequence is not { } sequence || WorkpieceStepTarget is not { } target
                || WorkpieceStepTemplates.FirstOrDefault(template => template.Id == _workpieceStepTemplateId) is not { } template) return null;
            var step = CreateTemplateDraft(template.Id, $"step-{NextStepOrdinal(sequence)}", [target]).Step;
            if (step is not null) step.WorkpieceComponentId = target.Id;
            return step;
        }
    }
    public string WorkpieceStepPreviewTimeout => WorkpieceStepPreview?.TimeoutMs.ToString(CultureInfo.CurrentCulture) ?? "—";
    public string WorkpieceStepHint => OpenVisionLanguageService.T(WorkpieceStepTargets.Count == 0 ? "R40.WorkpieceStepNoTargets" : "R40.WorkpieceStepHint");

    public SequenceStepTemplateDefinition? SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (SetProperty(ref _selectedTemplate, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    // 재생 막대의 목록을 새로 채울 때 생기는 일시적인 선택 해제는 무시한다.
    public SequenceDefinition? PlaybackSequence
    {
        get => SelectedSequence;
        set
        {
            if (value is null || ReferenceEquals(value, SelectedSequence)) return;
            SelectSequence(value.Id);
            if (!ReferenceEquals(value, SelectedSequence)) OnPropertyChanged();
        }
    }

    public SequenceDefinition? SelectedSequence
    {
        get => _selectedSequence;
        set
        {
            if (!ReferenceEquals(_selectedSequence, value) && !_isLoadingSteps && !ResolvePendingDraftsForSelection())
            {
                OnPropertyChanged();
                return;
            }
            if (SetProperty(ref _selectedSequence, value))
            {
                OnPropertyChanged(nameof(PlaybackSequence));
                _axisStepTargetId = string.Empty;
                _cameraStepTargetId = string.Empty;
                _signalStepTargetId = string.Empty;
                _signalStepTemplateId = string.Empty;
                _subsequenceStepTargetId = string.Empty;
                _workpieceStepTargetId = string.Empty;
                _workpieceStepTemplateId = string.Empty;
                _transferStepOwnerId = string.Empty;
                _transferStepTargetId = string.Empty;
                _transferStepDestinationId = string.Empty;
                _unitStepTargetId = string.Empty;
                _unitStepTemplateId = string.Empty;
                ResetValidationComparison();
                LoadAuthoringTargets();
                LoadSteps();
                OnPropertyChanged(nameof(SelectedUnitId));
                ReloadUnitRepeatDraft();
                RaiseGenerationStateChanged();
            }
        }
    }

    // 왼쪽 목록 펼침(spec5:1002). 선택이 바뀌면 그 스텝만 펼친다. 목록 줄을 눌러 바꾼 경우는 항상 펼치고,
    // 다른 곳(흐름도·스텝 표)에서 바뀐 경우는 따라가지 않는 조건(실행 중·목록 포커스·장치 모드 등)이면 펼침을 그대로 둔다.
    // 직접 접은 줄은 선택이 바뀔 때까지 다시 펼치지 않는다(펼침은 선택 변경과 줄 누름에서만 일어난다).
    private bool _stepListClickSelecting;
    private string _stepListEditError = string.Empty;
    /// <summary>목록 줄 아래 입력의 포커스 이동 반영이 막힌 이유. 보이는 쪽 View가 따라가지 않을 조건(목록 포커스·장치 모드)을 판단해 넣는다.</summary>
    public Func<bool>? StepListFollowGuard { get; set; }
    public event EventHandler<SequenceStepEditorItem>? StepListRevealRequested;
    public string StepListEditError { get => _stepListEditError; private set => SetProperty(ref _stepListEditError, value); }

    /// <summary>목록 줄 누름. 이미 선택된 줄이면 펼침/접힘을 뒤집고, 아니면 이어지는 선택 변경이 그 줄을 펼치게 한다.</summary>
    internal void OnStepListRowPressed(SequenceStepEditorItem step)
    {
        if (ReferenceEquals(step, SelectedStep)) { step.IsListExpanded = !step.IsListExpanded; return; }
        _stepListClickSelecting = true;
    }

    internal void EndStepListRowPress() => _stepListClickSelecting = false;

    private void ApplyStepListExpansion(SequenceStepEditorItem? step)
    {
        bool byClick = _stepListClickSelecting;
        _stepListClickSelecting = false;
        if (step is not null && !byClick && !_isLoadingSteps && (!IsEditable || StepListFollowGuard?.Invoke() == false)) return;
        foreach (var item in Steps) item.IsListExpanded = ReferenceEquals(item, step);
        if (step is null) return;
        if (MatchesStepListFilter(step) && !_stepListVisible.Contains(step))
        {
            int position = Steps.TakeWhile(item => !ReferenceEquals(item, step)).Count(MatchesStepListFilter);
            if (position >= _stepListLimit)
            {
                int pageSize = SequenceStepListFilter.PageSize;
                _stepListLimit = (position / pageSize + 1) * pageSize;
                RefreshStepList();
                OnPropertyChanged(nameof(SelectedStep));
            }
        }
        StepListRevealRequested?.Invoke(this, step);
    }

    /// <summary>줄 아래 입력에서 포커스가 나갔을 때 호출. 열린 초안을 속성 창과 같은 검증(TryApplyStepDraft)으로 반영하고, 틀리면 초안을 버려 원래 값으로 돌린다.</summary>
    internal void CommitInlineStepEdit()
    {
        if (_disposed || !HasPendingStepDraft || SelectedStep is null) return;
        if (TryApplyStepDraft()) { StepListEditError = string.Empty; return; }
        string error = StepDraftErrorText;
        DiscardStepDraft();
        StepListEditError = error;
    }

    internal string CommitTableNumber(SequenceStepEditorItem row, string original, string value)
    {
        if (_disposed || BlockIfEditLocked() || !IsEditable || !row.HasTableNumber)
            return OpenVisionLanguageService.T("Shell.EditLockedToast");
        if (!CanSelectOverviewStep(row) || row.DefinitionSnapshot != original)
            return OpenVisionLanguageService.T("Sequence.StepDraftStale");
        if (row.Action == SequenceStepAction.Delay && !SequenceStepEditorItem.IsAuthoringDelayValid(value))
            return SequenceStepEditorItem.AuthoringDelayError;
        if (!ResolvePendingStepDraft()) return OpenVisionLanguageService.T("Sequence.StepDraftStale");
        SelectOverviewStep(row);
        if (SelectedStep is not { } current || current.Id != row.Id || current.SequenceId != row.SequenceId
            || current.DefinitionSnapshot != original || SelectedStepDraft is not { } draft)
            return OpenVisionLanguageService.T("Sequence.StepDraftStale");

        StepListEditError = string.Empty;
        if (SequenceStepEditorItem.RequiresPositiveTimeout(current.Action)) StepTimeoutText = value;
        else draft.Parameter = value;
        CommitInlineStepEdit();
        return StepListEditError;
    }

    public SequenceStepEditorItem? SelectedStep
    {
        get => _selectedStep;
        set
        {
            if (!ReferenceEquals(_selectedStep, value) && !_isLoadingSteps && !ResolvePendingDraftsForSelection())
            {
                OnPropertyChanged();
                return;
            }
            if (SetProperty(ref _selectedStep, value))
            {
                ReloadStepDraft();
                ScheduleStepValueHintRefresh();
                StepListEditError = string.Empty;
                ApplyStepListExpansion(value);
                OnPropertyChanged(nameof(HasSelectedStep));
                OnPropertyChanged(nameof(GeneratedCaptureGroupExplanation));
                RefreshTaskIndicators(revealSelection: true);
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool HasSelectedStep => SelectedStep is not null;

    public string? GeneratedCaptureGroupExplanation
    {
        get
        {
            if (SelectedStep is not { Action: SequenceStepAction.TriggerCamera } selected
                || SelectedSequence is not { UnitId: { } unitId } sequence) return null;
            var unit = _project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId);
            if (unit?.FixedJigEnabled != true || unit.SequenceGeneration?.Baseline is not { Count: > 0 } baseline) return null;
            var layout = _project.Layouts.FirstOrDefault(item => item.Id == _project.Simulation.ActiveLayoutId) ?? _project.Layouts.FirstOrDefault();
            if (layout is null || layout.Components.Any(part => part.UnitId == unitId && part.Kind is
                LayoutComponentKind.Conveyor or LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage or LayoutComponentKind.Robot)) return null;
            var index = baseline.FindIndex(step => step.Id == selected.Id && step.TargetId == selected.TargetId
                                                   && step.Action == SequenceStepAction.TriggerCamera);
            if (index < 0) return null;
            int start = index;
            while (start > 0 && baseline[start - 1].Action == SequenceStepAction.TriggerCamera) start--;
            var captures = baseline.Skip(start).TakeWhile(step => step.Action == SequenceStepAction.TriggerCamera)
                .Where(step => sequence.Steps.Any(current => current.Id == step.Id && current.Action == step.Action && current.TargetId == step.TargetId))
                .ToArray();
            if (captures.Length < 2 || captures.Select(step => step.TargetId).Distinct(StringComparer.Ordinal).Count() != captures.Length) return null;
            var tags = DeviceDisplayTag.ForDevices(_project);
            var names = string.Join(" · ", captures.Select(step => tags.GetValueOrDefault(step.TargetId, step.TargetId)));
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.GeneratedCaptureGroup"), names);
        }
    }
    public bool HasExecutingStep => string.Equals(SelectedSequence?.Id, _runtimeSequenceId, StringComparison.Ordinal)
        && !string.IsNullOrEmpty(_runtimeStepId);
    public string CurrentRuntimeStepName => HasExecutingStep
        ? Steps.FirstOrDefault(step => string.Equals(step.Id, _runtimeStepId, StringComparison.Ordinal))?.DisplayName
            ?? _runtimeStepId ?? string.Empty
        : string.Empty;

    public bool IsEditable
    {
        get => _isEditable;
        set
        {
            if (!SetProperty(ref _isEditable, value))
            {
                return;
            }

            InvalidateCommands();
            if (!value) { CancelRouteDestinationSelection(); CancelStepTrial(); }
            else ScheduleStepValueHintRefresh();
            OnPropertyChanged(nameof(IsStepDraftEditable));
            RefreshStepDraftState();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    internal Func<PlacementDraftDecision> PendingStepDraftPrompt { get; set; } = () => PlacementDraftDecision.Cancel;
    internal Func<bool>? CanSelectOverviewSequence { get; set; }
    internal Func<SequenceDefinition, bool>? SelectOverviewSequence { get; set; }
    public SequenceStepEditorItem? SelectedStepDraft => _selectedStepDraft;
    public IReadOnlyList<SequenceAuthoringTarget> StepDraftTargets
    {
        get
        {
            if (SelectedStepDraft is not { } draft) return [];
            var signalNames = _targetCatalog.Build(_project, SelectedSequence?.UnitId).AuthoringTargets
                .Where(target => !string.IsNullOrWhiteSpace(target.SignalName))
                .ToDictionary(target => target.Id, target => target.SignalName, StringComparer.Ordinal);
            var targets = draft.InspectorTargets.Select(target => signalNames.TryGetValue(target.Id, out string? name)
                ? target with { Name = name } : target).ToArray();
            var duplicateNames = targets.GroupBy(target => target.Name, StringComparer.Ordinal)
                .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            return targets.Select(target => signalNames.ContainsKey(target.Id) && duplicateNames.Contains(target.Name)
                ? target with { Name = target.DisplayTag.Length > 0 ? $"{target.Name} · {target.DisplayTag}" : target.Name } : target).ToArray();
        }
    }
    /// <summary>하단 도크 레인의 [스텝 값 빠른 수정] 팝업(spec5 R5G9b).</summary>
    public StepQuickEditViewModel QuickEdit { get; }
    public SequenceBulkStepEditViewModel BulkStepEdit { get; }
    public bool HasPendingStepDraft => SelectedStepDraft is not null && SelectedStep is not null
        && (SelectedStepDraft.HasInputError || SelectedStepDraft.HasUncommittedAnalogText || SelectedStepDraft.DefinitionSnapshot != _stepDraftBase
            || StepTimeoutText != FormatStepTimeout(SelectedStepDraft.TimeoutMs)
            || StepEjectionDelayText != SelectedStepDraft.EjectionDelayMilliseconds.ToString(CultureInfo.InvariantCulture));
    public bool IsStepDraftEditable => !_disposed && IsEditable && !IsStepTestBusy && HasSelectedStep
        && (SelectedStep is null || SequenceStepTemplateCatalog.IsActionAvailable(SelectedStep.Action))
        && (SelectedStepDraft is null || SequenceStepTemplateCatalog.IsActionAvailable(SelectedStepDraft.Action));
    public bool CanApplyStepDraft => IsStepDraftEditable && HasPendingStepDraft && string.IsNullOrEmpty(StepDraftErrorText);
    public string? StepDraftErrorField { get => _stepDraftErrorField; private set => SetProperty(ref _stepDraftErrorField, value); }
    public string StepDraftErrorText { get => _stepDraftErrorText; private set => SetProperty(ref _stepDraftErrorText, value); }
    public bool IsStepParameterInvalid { get => _isStepParameterInvalid; private set => SetProperty(ref _isStepParameterInvalid, value); }
    public string StepParameterLabel
    {
        get
        {
            if (SelectedStepDraft?.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel) return OpenVisionLanguageService.T("R24.Inspector.OutputValue");
            if (SelectedStepDraft?.Action == SequenceStepAction.TriggerCamera) return OpenVisionLanguageService.T("R24.Inspector.CameraRecipeId");
            if (SelectedStepDraft?.Action == SequenceStepAction.EjectUnitWorkpiece) return OpenVisionLanguageService.T("R24.Inspector.EjectRoute");
            if (SelectedStepDraft?.Action == SequenceStepAction.TransferUnitWorkpiece) return OpenVisionLanguageService.T("R24.Inspector.TransferTime");
            if (SelectedStepDraft?.Action is SequenceStepAction.WaitSignal or SequenceStepAction.IfSignal) return OpenVisionLanguageService.T("R24.StepExpectedValue");
            if (SelectedStepDraft?.Action == SequenceStepAction.Delay) return OpenVisionLanguageService.T("Sequence.Action.Delay") + " (s)";
            if (SelectedStepDraft?.Action == SequenceStepAction.Loop) return OpenVisionLanguageService.T("Seq.Loop.Count");
            if (SelectedStepDraft?.Action != SequenceStepAction.MoveAxis) return OpenVisionLanguageService.T("Sequence.Value");
            string? unit = _project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, SelectedStepDraft.TargetId, StringComparison.Ordinal))?.Unit;
            return string.IsNullOrWhiteSpace(unit) ? OpenVisionLanguageService.T("R24.AxisTargetPosition")
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.AxisTargetPositionFormat"), unit);
        }
    }
    public string StepTargetCaption => OpenVisionLanguageService.T(SelectedStepDraft?.Action switch
    {
        SequenceStepAction.SetSignal or SequenceStepAction.WaitSignal => "R24.StepSignal",
        SequenceStepAction.IfSignal => "Seq.IfSignal.Target",
        SequenceStepAction.WaitAnalogRange or SequenceStepAction.BranchAnalogRange => "Io.AnalogInput",
        _ => "Sequence.Target"
    });
    public string StepParameterCaption => SelectedStepDraft?.Action == SequenceStepAction.MoveAxis ? OpenVisionLanguageService.T("R24.AxisTargetPosition")
        : SelectedStepDraft?.Action == SequenceStepAction.Delay ? OpenVisionLanguageService.T("Sequence.Action.Delay") : StepParameterLabel;
    public string StepParameterUnitText
    {
        get
        {
            if (SelectedStepDraft?.Action is SequenceStepAction.Delay or SequenceStepAction.TransferUnitWorkpiece) return " (s)";
            if (SelectedStepDraft?.Action != SequenceStepAction.MoveAxis) return string.Empty;
            string? unit = _project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, SelectedStepDraft.TargetId, StringComparison.Ordinal))?.Unit;
            return string.IsNullOrWhiteSpace(unit) ? string.Empty : $" ({unit})";
        }
    }
    public string StepAxisSettingsHint
    {
        get
        {
            var general = OpenVisionLanguageService.T("R40.TeachingAxisSettingsHint");
            if (SelectedStepDraft is not { Action: SequenceStepAction.MoveAxis, TeachingPositionName: { } name } draft
                || string.IsNullOrWhiteSpace(name) || StepTeachingName.Length > 0) return general;
            if (_project.Axes.Where(axis => axis.Id == draft.TargetId).Take(2).ToArray() is not [var axis]) return general;

            // The saved name can remain after teaching changes. The step still uses its own numeric target.
            var taught = axis.TeachingPositions?.TryGetValue(name, out var value) != true
                ? OpenVisionLanguageService.T("Changeover.PositionMissing")
                : double.IsFinite(value) ? $"{OpenVisionLanguageService.T("Changeover.Registered")} {value} {AxisDisplay.Unit(axis)}".TrimEnd()
                : OpenVisionLanguageService.T("Changeover.PositionUnknown");
            var target = double.TryParse(draft.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var goal)
                && double.IsFinite(goal) ? $"{goal} {AxisDisplay.Unit(axis)}".TrimEnd() : "—";
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Changeover.MoveReference"), name, taught, target);
        }
    }

    public IReadOnlyList<KeyValuePair<string, string>> StepTeachingOptions
    {
        get
        {
            var direct = new KeyValuePair<string, string>(string.Empty, OpenVisionLanguageService.T("R24.TeachingDirectInput"));
            var axis = SelectedStepDraft?.Action == SequenceStepAction.MoveAxis
                ? _project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, SelectedStepDraft.TargetId, StringComparison.Ordinal)) : null;
            return new[] { direct }.Concat((axis?.TeachingPositions ?? []).Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && double.IsFinite(pair.Value))
                .Select(pair => new KeyValuePair<string, string>(pair.Key, $"{pair.Key} = {pair.Value.ToString("R", CultureInfo.CurrentCulture)}{(axis is null ? string.Empty : " " + AxisDisplay.Unit(axis))}"))).ToArray();
        }
    }
    // The displayed coordinate can change while the name stays the same. Re-select the
    // entire option after an ItemsSource refresh, ignoring WPF's transient null selection.
    public KeyValuePair<string, string>? SelectedStepTeachingOption
    {
        get => StepTeachingOptions.FirstOrDefault(option => option.Key == StepTeachingName);
        set
        {
            if (value is { Key: { } name }) StepTeachingName = name;
        }
    }

    public string StepTeachingName
    {
        get => _stepTeachingName;
        set
        {
            if (value is null || !IsStepDraftEditable || SelectedStepDraft is not { Action: SequenceStepAction.MoveAxis } draft
                || value == _stepTeachingName) return;
            if (value.Length == 0)
            {
                draft.TeachingPositionName = null;
                SetProperty(ref _stepTeachingName, string.Empty);
                RefreshStepDraftState();
                return;
            }
            var axis = _project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, draft.TargetId, StringComparison.Ordinal));
            if (axis?.TeachingPositions?.TryGetValue(value, out double position) != true || !double.IsFinite(position)) return;
            _stepTeachingTargetId = draft.TargetId;
            draft.TeachingPositionName = value;
            SetProperty(ref _stepTeachingName, value);
            draft.Parameter = position.ToString("R", CultureInfo.InvariantCulture);
            RefreshStepDraftState();
        }
    }
    public IReadOnlyList<KeyValuePair<string, string>> TeachingPositions => _teachingPositions;
    public string TeachingSearchText
    {
        get => _teachingSearchText;
        set
        {
            if (_disposed || !SetProperty(ref _teachingSearchText, value ?? string.Empty)) return;
            _teachingPreviewName = string.Empty;
            RefreshTeachingPositions();
        }
    }
    public string TeachingPreviewName
    {
        get => _teachingPreviewName;
        set
        {
            string name = _teachingPositions.Any(position => position.Key == value) ? value : string.Empty;
            if (_disposed || !SetProperty(ref _teachingPreviewName, name)) return;
            OnPropertyChanged(nameof(TeachingPreviewValue));
            _copyTeachingPreviewCommand.RaiseCanExecuteChanged();
        }
    }
    public string TeachingPreviewValue => _teachingPositions.FirstOrDefault(position => position.Key == _teachingPreviewName).Value ?? "—";
    public string TeachingAxisText => TeachingAxis is { } axis ? axis.Name : "—";
    public string TeachingPositionCountText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R40.TeachingMatchCount"), _teachingPositions.Count);
    private VirtualAxisDefinition? TeachingAxis => !_disposed && SelectedStepDraft?.Action == SequenceStepAction.MoveAxis
        && SelectedSequence is not null && _project.Sequences.Contains(SelectedSequence)
        ? _project.Axes.FirstOrDefault(axis => axis.Id == SelectedStepDraft.TargetId) : null;
    private bool CanCopyTeachingPreview => IsStepDraftEditable && TeachingAxis is { } axis && _teachingPreviewTargetId == axis.Id
        && axis.TeachingPositions is { } positions && positions.TryGetValue(_teachingPreviewName, out double position) && double.IsFinite(position)
        && _teachingPositions.Any(item => item.Key == _teachingPreviewName && item.Value == FormatTeachingPosition(axis, position));

    public IReadOnlyList<KeyValuePair<string, string>> StepNextStepOptions =>
        InspectorRouteOptions(StepNextStepId, step => IsInspectorRouteOption(step, failure: false), "S999.NextStepSequential");
    public string StepNextStepId
    {
        get => SelectedStepDraft?.NextStepId ?? string.Empty;
        set
        {
            if (value is null || !IsStepDraftEditable || SelectedStepDraft is null) return;
            SelectedStepDraft.NextStepId = value;
        }
    }
    public KeyValuePair<string, string>? StepNextStepOption
    {
        get => StepNextStepOptions.First(option => option.Key == StepNextStepId);
        set { if (value is { } option) StepNextStepId = option.Key; }
    }
    private string StepAdditionalKey => $"{_project.Id}/{SelectedSequence?.Id}/{SelectedStepDraft?.Id}";
    public bool IsStepAdditionalExpanded
    {
        get => _stepAdditionalExpanded.TryGetValue(StepAdditionalKey, out bool expanded) ? expanded : SelectedStepDraft?.HasAdditionalSettings == true;
        set { _stepAdditionalExpanded[StepAdditionalKey] = value; OnPropertyChanged(); }
    }
    public string StepAdditionalStatus => OpenVisionLanguageService.T(SelectedStepDraft?.HasAdditionalSettings == true ? "R24.Inspector.Configured" : "R24.Inspector.Unconfigured");
    public string StepNextCaption => OpenVisionLanguageService.T(SelectedStepDraft?.Action == SequenceStepAction.BranchAnalogRange
        ? "Sequence.AnalogInRange" : SelectedStepDraft?.HasFailureRoute == true ? "R24.Inspector.OnOK" : "R24.NextStep");
    public string StepFailureCaption => OpenVisionLanguageService.T(SelectedStepDraft?.Action == SequenceStepAction.BranchAnalogRange
        ? "Sequence.AnalogOutsideRange" : SelectedStepDraft?.HasLoopRoute == true ? "Seq.Loop.BackTo" : "R24.Inspector.OnNG");
    public string StepLoopHintText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Loop.Hint"), SelectedStepDraft?.Parameter?.Trim());
    public IReadOnlyList<KeyValuePair<string, string>> StepAlarmOptions =>
        InspectorRouteOptions(SelectedStepDraft?.ErrorStepId ?? string.Empty, step => step.Id != SelectedStepDraft?.Id);
    public IReadOnlyList<KeyValuePair<string, string>> StepFailureOptions =>
        InspectorRouteOptions(SelectedStepDraft?.FailureStepId ?? string.Empty, step => IsInspectorRouteOption(step, failure: true));
    public KeyValuePair<string, string>? StepAlarmOption
    {
        get => StepAlarmOptions.First(option => option.Key == (SelectedStepDraft?.ErrorStepId ?? string.Empty));
        set { if (value is { } option && IsStepDraftEditable && SelectedStepDraft is { } draft) draft.ErrorStepId = option.Key; }
    }
    public KeyValuePair<string, string>? StepFailureOption
    {
        get => StepFailureOptions.First(option => option.Key == (SelectedStepDraft?.FailureStepId ?? string.Empty));
        set { if (value is { } option && IsStepDraftEditable && SelectedStepDraft is { } draft) draft.FailureStepId = option.Key; }
    }
    public string StepTimeoutHint
    {
        get
        {
            if (SelectedStepDraft?.SupportsInspectorTimeout != true) return OpenVisionLanguageService.T("R24.Inspector.UnsupportedTimeout");
            if (!TryParseStepTimeout(StepTimeoutText, out int milliseconds)) return OpenVisionLanguageService.T("R24.Inspector.InvalidTimeout");
            if (milliseconds != SelectedStep?.TimeoutMs && !SequenceStepEditorItem.IsAuthoringTimeoutValid(SelectedStepDraft.Action, milliseconds))
                return SequenceStepEditorItem.AuthoringTimeoutError;
            if (milliseconds == 0) return OpenVisionLanguageService.T(SelectedStepDraft?.Action == SequenceStepAction.WaitVisionResult ? "R24.Inspector.PositiveTimeout" : "R24.Inspector.NoTimeout");
            string id = SelectedStepDraft?.ErrorStepId ?? string.Empty;
            if (id.Length == 0) return OpenVisionLanguageService.T("R24.Inspector.TimeoutError");
            var step = Steps.FirstOrDefault(step => step.Id == id);
            return step is null ? OpenVisionLanguageService.T("R24.Inspector.InvalidAlarmRoute")
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Inspector.TimeoutRoute"), $"{step.Order}. {step.DisplayName}");
        }
    }
    // R302: 칸이 보이는 검사 요청 · 비전 결과 대기 스텝의 대상 카메라가 외부 2D/3D 검사이면, 칸 값이 외부 응답 대기에 쓰이지 않는다는 안내를 칸 밑에 한 줄 더 보인다(칸 · 데이터는 그대로).
    public bool HasStepTimeoutHint => SelectedStepDraft is { HasInspectorTimeout: true, Action: SequenceStepAction.WaitVisionResult or SequenceStepAction.TriggerCamera } draft
        && _project.Devices.FirstOrDefault(device => device.Id == draft.TargetId)?.Camera?.Inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D;
    public string StepTimeoutHintText => HasStepTimeoutHint ? OpenVisionLanguageService.T("Sequence.StepTimeoutExternalHint") : string.Empty;
    public string StepDraftStatusText => OpenVisionLanguageService.T(HasPendingStepDraft ? "Sequence.StepDraftPending" : "Sequence.StepDraftApplied");
    public string StepTimeoutEquivalent => SelectedStepDraft is { SupportsInspectorTimeout: true } draft
        && TryParseStepTimeout(StepTimeoutText, out int ms) && ms > 0
        && (ms == SelectedStep?.TimeoutMs || SequenceStepEditorItem.IsAuthoringTimeoutValid(draft.Action, ms))
            ? $" · {ms}\u00A0ms" : string.Empty;
    public string StepEjectionDelayEquivalent => SelectedStepDraft?.HasEjectionDelay == true
        && int.TryParse(StepEjectionDelayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay) && delay >= 0
            ? $" · {FormatStepTimeout(delay)}\u00A0s" : string.Empty;

    public string StepTimeoutText
    {
        get => _stepTimeoutText;
        set { if (!SetProperty(ref _stepTimeoutText, value ?? string.Empty)) return; UpdateDraftNumbers(); }
    }
    public string StepEjectionDelayText
    {
        get => _stepEjectionDelayText;
        set { if (!SetProperty(ref _stepEjectionDelayText, value ?? string.Empty)) return; UpdateDraftNumbers(); }
    }
    public bool IsStepTestBusy { get => _isStepTestBusy; private set { if (!SetProperty(ref _isStepTestBusy, value)) return; if (value) CancelRouteDestinationSelection(); OnPropertyChanged(nameof(IsStepDraftEditable)); RefreshStepDraftState(); } }
    private bool _isStepTestRunning;
    private bool _stepTrialSceneRequested;
    private SceneSnapshotStore? _stepTrialSceneSnapshots;
    public SceneSnapshotStore? StepTrialSceneSnapshots
    {
        get => _stepTrialSceneSnapshots;
        private set
        {
            if (SetProperty(ref _stepTrialSceneSnapshots, value))
                OnPropertyChanged(nameof(HasStepTrialScene));
        }
    }
    public bool HasStepTrialScene => StepTrialSceneSnapshots is not null;
    public bool IsStepTestRunning
    {
        get => _isStepTestRunning;
        private set
        {
            if (!SetProperty(ref _isStepTestRunning, value)) return;
            OnPropertyChanged(nameof(HasStepTestStatus));
            OnPropertyChanged(nameof(StepTestStatusText));
            OnPropertyChanged(nameof(StepTestHeading));
        }
    }
    public SequenceStepPreviewResult? StepTestResult
    {
        get => _stepTestResult;
        private set
        {
            if (!SetProperty(ref _stepTestResult, value)) return;
            if (value is null) StepTestImage = null;
            OnPropertyChanged(nameof(StepTestStatusText));
            OnPropertyChanged(nameof(HasStepTestStatus));
            OnPropertyChanged(nameof(HasStepTestNext));
            OnPropertyChanged(nameof(StepTestNextText));
            OnPropertyChanged(nameof(StepTestHeading));
            OnPropertyChanged(nameof(StepTestEvidenceText));
            OnPropertyChanged(nameof(IsStepTestFailure));
        }
    }
    public string StepTestStatusText => IsStepTestRunning ? OpenVisionLanguageService.T("Sequence.StepTestBusy")
        : !string.IsNullOrEmpty(_stepTestErrorText) ? OpenVisionLanguageService.T("Sequence.StepTestIncomplete") + " · " + _stepTestErrorText
        : StepTestResult is { } result ? (result.IsCompleted
                ? Format("Seq.StepTest.CompletedTime", result.SimulationTime.TotalSeconds)
                : $"{OpenVisionLanguageService.T("Sequence.StepTestIncomplete")} · {StepTestIssueText(result)}") +
            (result.PreviousAxisTargetMm is { } target ? " · " + Format("Seq.StepTest.PriorAxis", target) : string.Empty) +
            (result.UsedLocalInspection ? " · " + OpenVisionLanguageService.T("Seq.StepTest.LocalInspection") : string.Empty)
        : OpenVisionLanguageService.T(IsStepTestSupported ? "Sequence.StepTestScope" : "Sequence.StepTestUnsupported");
    // 팝업 QA P2-08: 러너의 제한 도달 원문("Preview stopped at the hard limit of N ticks")은 영어 내부 문장이다.
    // 화면에는 시뮬레이션 시간과 확인할 곳만 카탈로그 문장으로 보이고, 틱 수 같은 진단 값은 넣지 않는다.
    private static string StepTestIssueText(SequenceStepPreviewResult result) => result.Outcome == SequenceStepPreviewOutcome.LimitReached
        ? Format("Seq.StepTest.LimitReached", result.SimulationTime.TotalSeconds)
        : result.Detail;
    public bool IsStepTestSupported => SelectedStep is { } step && StepPreview?.Supports(step.Action) == true;
    // 스텝 시험은 분석 모듈이 맡는다. 모듈이 없으면(공개판) 시험 대상 스텝이 없다.
    private static ISequenceStepPreview? StepPreview => OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceStepPreview>();
    private bool CanTestSelectedStep => SelectedStep is { } step && CanTestStep(step);
    internal bool CanTestStep(SequenceStepEditorItem step) => !_disposed && IsEditable && !IsStepTestBusy
        && StepPreview is { } preview && (preview.Supports(step.Action)
            || step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.EjectWorkpiece or SequenceStepAction.EjectUnitWorkpiece);

    public ICommand NextStepTestCommand { get; }
    public ICommand CloseStepTestCommand { get; }
    public bool IsStepTestFailure => StepTestResult is { IsCompleted: false } || !string.IsNullOrEmpty(_stepTestErrorText);
    private SequenceStepEditorItem? StepTestNextTarget => StepTestResult is { IsCompleted: true } && SelectedStep is { } step
        ? (Steps.FirstOrDefault(item => item.Id == step.NextStepId) ?? Steps.ElementAtOrDefault(step.Order))
        : null;
    public bool HasStepTestNext => StepTestNextTarget is not null;
    public string StepTestNextText => StepTestNextTarget is { } next ? Format("Seq.StepTest.Next", next.Order) : string.Empty;
    public string StepTestHeading => SelectedStep is { } step ? $"#{step.Order:00} {step.DisplayName} · {step.StepListTargetText}" : string.Empty;
    private BitmapSource? _stepTestImage;
    public BitmapSource? StepTestImage { get => _stepTestImage; private set => SetProperty(ref _stepTestImage, value); }
    public string StepTestEvidenceText
    {
        get
        {
            if (StepTestResult?.Acquisition is { } acquisition)
            {
                var verdict = acquisition.InspectionEvidence is { } inspection
                    ? (inspection.Decision == PlaceholderInspectionDecision.Pass ? "OK" : "NG")
                    : OpenVisionLanguageService.T("Runtime.InspectionNoJudgment");
                var note = acquisition.CaptureInput?.Mode == VirtualCameraCaptureMode.Sample
                    ? " · " + OpenVisionLanguageService.T("Seq.StepTest.Sample") : string.Empty;
                return $"{ScreenNames.Device(_project, acquisition.CameraId)} · {verdict}{note}";
            }
            if (StepTestResult is { IsCompleted: true, FinalSnapshot: { } snapshot } result
                && result.Action is SequenceStepAction.SetChannel or SequenceStepAction.SetSignal
                && snapshot.Signals.FirstOrDefault(signal => signal.Id == result.TargetId) is { } signal)
                return $"{SelectedStep?.StepListTargetText} = {(signal.Value ? "ON" : "OFF")} · " + OpenVisionLanguageService.T("Seq.StepTest.CommandOnly");
            return string.Empty;
        }
    }
    public ICommand ApplyStepDraftCommand => _applyStepDraftCommand;
    public ICommand UseAutoNameCommand => _useAutoNameCommand;
    public ICommand ApplyStepValueHintCommand => _applyStepValueHintCommand;
    public ICommand DiscardStepDraftCommand => _discardStepDraftCommand;
    public ICommand TestSelectedStepCommand => _testSelectedStepCommand;
    // 대기 중에는 스텝 미선택 안내를 표시하고, 실행으로 편집이 잠긴 동안에는 시험을 막는다.
    public ICommand TestSelectedStepFromDockCommand => _testSelectedStepFromDockCommand ??= new RelayCommand(_ => TestSelectedStepFromDock(), _ => !_disposed && IsEditable);
    public ICommand ToggleProcessSummaryCommand => _toggleProcessSummaryCommand ??= new RelayCommand(_ => IsProcessSummary = !IsProcessSummary);
    private RelayCommand? _testSelectedStepFromDockCommand, _toggleProcessSummaryCommand;

    public string ValidationSummary
    {
        get => _validationSummary;
        private set => SetProperty(ref _validationSummary, value);
    }

    public string StructuralEditStatus
    {
        get => _structuralEditStatus;
        private set => SetProperty(ref _structuralEditStatus, value);
    }

    public SequenceValidationIssue? SelectedValidationIssue
    {
        get => _selectedValidationIssue;
        set
        {
            if (_disposed || !SetProperty(ref _selectedValidationIssue, value) || value is null)
            {
                return;
            }

            if (!string.Equals(SelectedSequence?.Id, value.SequenceId, StringComparison.Ordinal))
            {
                SelectSequence(value.SequenceId);
            }

            SelectedStep = Steps.FirstOrDefault(step =>
                string.Equals(step.Id, value.StepId, StringComparison.Ordinal));
        }
    }

    public string ValidationComparisonText => _validationComparisonText;

    public ICommand FindNextStepCommand => _findNextStepCommand;
    public ICommand ClearStepSearchCommand => _clearStepSearchCommand;
    public ICommand AddStepCommand => _addStepCommand;
    // spec5:876 "장치 → 동작 · 여기에 스텝 추가" 팝업 요청. 매개변수 = 앵커 스텝(없으면 마지막 스텝 뒤). 창은 뷰가 연다.
    public ICommand RequestStepInsertCommand => _requestStepInsertCommand;
    public event EventHandler<SequenceStepEditorItem?>? StepInsertRequested;

    // 2. 시퀀스 편집은 흐름도 · 스텝 표가 같은 편집기를 쓰는 흐름도 보기를 둘 가져 두 보기가 모두 이 요청을 받는다.
    // 팝업을 여는 보기는 먼저 ClaimStepInsertRequest로 요청을 가져가고, 가져가지 못하면 열지 않는다(요청 한 번에 팝업 하나).
    // 역할 실습 R1(트레이): 첫 팝업에서 넣고 닫히면 같은 자리를 가리키는 둘째 팝업이 떠, 이어 고른 동작이 앞에 붙어 순서가 거꾸로 됐다.
    private bool _stepInsertUnclaimed;

    internal bool ClaimStepInsertRequest()
    {
        if (!_stepInsertUnclaimed) return false;
        _stepInsertUnclaimed = false;
        return true;
    }

    private void RaiseStepInsertRequested(SequenceStepEditorItem? step)
    {
        _stepInsertUnclaimed = true;
        try { StepInsertRequested?.Invoke(this, step); }
        finally { _stepInsertUnclaimed = false; }
    }
    /// <summary>R5ZB4: 대상 칸 [+ 스텝]이 팝업에 미리 고르게 할 장치 대상 id. 이벤트 처리기가 한 번 읽고 비운다.</summary>
    public ICommand RequestStepInsertForTargetCommand => _requestStepInsertForTargetCommand;
    internal string? TakePendingInsertTargetId() { var id = _pendingInsertTargetId; _pendingInsertTargetId = null; return id; }
    /// <summary>삭제할 스텝에 연결이 걸려 있으면 확인을 받는다(true = 삭제). 비어 있으면(시험 · 단독) 묻지 않고 지운다. MainViewModel이 삭제 창을 연결한다.</summary>
    internal Func<StepDeletePrompt, bool>? ConfirmStepDelete { get; set; }
    /// <summary>시퀀스 편집을 앱 전체 실행 취소 이력 한 건으로 묶는다(false = 편집할 수 없어 실행하지 않음). 비어 있으면 바로 실행한다.
    /// 삭제 · 삽입 · 이동이 쓴다. 정의가 그대로인 편집(거절)은 이력에 남지 않는다.</summary>
    internal LayoutEditHistory? EditHistory { get; init; }
    internal Func<Action, bool>? CommitSequenceEdit { get; set; }

    // false = 편집할 수 없어 change를 실행하지 않음.
    internal bool RunCommitted(Action change)
    {
        if (CommitSequenceEdit is { } commit) return commit(change);
        change();
        return true;
    }

    internal bool CanEditBulkSteps => !_disposed && IsEditable && !IsStepTestBusy && _isEditLocked?.Invoke() != true
        && SelectedSequence is { } sequence && _project.Sequences.Contains(sequence);

    internal SequenceStepEditorItem[] BulkStepTargets(bool useSearchMatches)
    {
        if (useSearchMatches) return string.IsNullOrWhiteSpace(StepSearchText) ? [] : Steps.Where(step => step.IsSearchMatch).ToArray();
        if (HasMultiSelection) return Steps.Where(step => _multiSelectedIds.Contains(step.Id)).ToArray();
        return SelectedStep is { } step && Steps.Contains(step) ? [step] : [];
    }

    internal void RefreshAfterBulkStepChange()
    {
        LoadSteps(SelectedStep?.Id, preserveMultiSelection: true);
        DefinitionChanged?.Invoke(this, new SequenceEditorChangedEventArgs(false));
    }

    internal void NotifyBulkStepChangeApplied(int count)
    {
        string message = Format("Seq.Bulk.AppliedCount", count);
        StructuralEditStatus = message;
        StepValueHintApplied?.Invoke(message);
    }

    internal MachineProjectDocument Project => _project;
    internal Func<string?>? CycleDraftUnitContext { get; set; }
    internal Func<long>? DraftRevisionProvider { get; set; }
    internal long DraftRevision => DraftRevisionProvider?.Invoke() ?? 0;
    private string? CycleDraftUnitId => SelectedSequence?.UnitId ?? (SelectedSequence is null ? CycleDraftUnitContext?.Invoke() : null);
    public bool CanOfferCycleDraft => StepCount == 0 && CycleDraftUnitId is { Length: > 0 } unitId
        && SequenceDraftActions.Parts(_project, unitId).Any(part => SequenceDraftActions.Options(part.Kind).Length > 0);
    internal bool CanOpenSequenceDraft() => !_disposed && IsEditable && !BlockIfEditLocked() && !IsStepTestBusy && ResolvePendingStepDraft();

    internal void NotifyCycleDraftUnitContext() => OnPropertyChanged(nameof(CanOfferCycleDraft));

    internal SequenceDefinition? GetCycleDraftSequence()
    {
        if (SelectedSequence is { UnitId: not null } sequence) return sequence;
        if (SelectedSequence is not null || CycleDraftUnitId is not { } unitId ||
            _project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId) is not { } unit ||
            _project.Sequences.Any(item => item.UnitId == unitId)) return null;
        var id = "sequence." + unitId;
        for (int ordinal = 2; _project.Sequences.Any(item => item.Id == id); ordinal++) id = $"sequence.{unitId}.{ordinal}";
        return new() { Id = id, UnitId = unitId, Name = Format("Sequence.UnitSequenceName", unit.Name), WatchdogTimeoutMs = 0 };
    }

    internal bool TryApplySequenceDraft(SequenceDraftInsertion plan, string editName, string successText, UnitCycleDraftDefinition? cycleDraft = null)
    {
        if (!CanOpenSequenceDraft()) return false;
        var original = SelectedSequence;
        bool matchingSelection = plan.CreatesSequence
            ? cycleDraft is not null && original is null && CycleDraftUnitId == plan.Definition.UnitId
            : original?.Id == plan.Definition.Id;
        if (!matchingSelection || plan.Revision != DraftRevision || !ReferenceEquals(plan.Project, _project) ||
            new ProjectDocumentStore().Serialize(_project) != plan.Source)
        {
            StructuralEditStatus = OpenVisionLanguageService.T("Seq.Draft.Stale");
            return false;
        }

        var unit = cycleDraft is null ? null : _project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == plan.Definition.UnitId);
        if (cycleDraft is not null && (unit is null || StepCount != 0)) return false;
        using (EditHistory?.BeginEdit(editName))
        {
            if (!RunCommitted(() =>
            {
                if (plan.CreatesSequence) _project.Sequences.Add(plan.Definition);
                else original!.Steps = plan.Definition.Steps;
                if (unit is not null)
                {
                    unit.CycleDraft = cycleDraft;
                    (unit.SequenceGeneration ??= new()).Enabled = false;
                }
            })) return false;
        }
        if (plan.CreatesSequence)
        {
            Sequences.Add(plan.Definition);
            SelectedSequence = plan.Definition;
            OnPropertyChanged(nameof(HasSequences));
        }
        ApplyStructuralResult(SequenceEditResult.Accepted(successText, plan.Added[0]), plan.Added[0].Id);
        return true;
    }
    public ICommand AddAxisStepCommand => _addAxisStepCommand;
    public ICommand AddCameraStepCommand => _addCameraStepCommand;
    public ICommand AddSignalStepCommand => _addSignalStepCommand;
    public ICommand AddSubsequenceStepCommand => _addSubsequenceStepCommand;
    public ICommand AddUnitStepCommand => _addUnitStepCommand;
    public ICommand AddTransferStepCommand => _addTransferStepCommand;
    public ICommand AddWorkpieceStepCommand => _addWorkpieceStepCommand;
    public ICommand AddRobotStepKindCommand => _addRobotStepKindCommand;

    // 현재 유닛의 로봇마다 점별 "이동 + 도착 대기"와 그리퍼 닫기 · 열기(진공 로봇은 진공 ON · OFF). 채널이 비어 만들 수 없는 동작은 뺀다.
    public IReadOnlyList<RobotStepKindItem> RobotStepKinds
    {
        get
        {
            if (_disposed || SelectedSequence is not { } sequence || !_project.Sequences.Contains(sequence)) return [];
            var layout = _project.Simulation.ActiveLayoutId is { Length: > 0 } activeId
                ? _project.Layouts.FirstOrDefault(candidate => candidate.Id == activeId)
                : _project.Layouts.Count == 1 ? _project.Layouts[0] : null;
            var robots = layout?.Components.Where(part => part.Kind == LayoutComponentKind.Robot
                && string.Equals(part.UnitId ?? string.Empty, sequence.UnitId ?? string.Empty, StringComparison.Ordinal)
                && _project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Robot is not null).ToList() ?? [];
            var items = new List<RobotStepKindItem>();
            foreach (var part in robots)
            {
                var robot = _project.Devices.First(device => device.Id == part.BehaviorBindingId).Robot!;
                string prefix = robots.Count > 1 ? part.Name + ": " : string.Empty;
                foreach (var point in robot.Points)
                    if (RobotSteps(RobotStepKind.MoveAndWait, part.Name, robot, point).Count > 0)
                        items.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Insert.Robot.Move"), part.Name, point.Name), RobotStepKind.MoveAndWait, part.Name, robot, point));
                if (RobotSteps(RobotStepKind.GripAndConfirm, part.Name, robot, null).Count > 0)
                    items.Add(new(prefix + OpenVisionLanguageService.T(robot.IsVacuum ? "Seq.Insert.Robot.VacuumOn" : "Seq.Insert.Robot.Grip"), RobotStepKind.GripAndConfirm, part.Name, robot, null));
                if (RobotSteps(RobotStepKind.Release, part.Name, robot, null).Count > 0)
                    items.Add(new(prefix + OpenVisionLanguageService.T(robot.IsVacuum ? "Seq.Insert.Robot.VacuumOff" : "Seq.Insert.Robot.Release"), RobotStepKind.Release, part.Name, robot, null));
            }
            return items;
        }
    }

    private static IReadOnlyList<SequenceStepDefinition> RobotSteps(RobotStepKind kind, string robotName, RobotDefinition robot, RobotPointDefinition? point, int ordinal = 1) =>
        SequenceStepTemplateCatalog.CreateRobotSteps(kind, robotName, robot, point, ordinal, UnitSequenceGenerationWorkflow.StepName);

    // 스텝 묶음을 앵커 뒤(분기가 있어 앵커가 거절되면 기존과 같이 StructuralEditStatus 알림)에 넣고 편집 1건으로 기록한다.
    private void AddRobotStepKind(object? parameter)
    {
        if (parameter is not RobotStepKindItem item || BlockIfEditLocked()) return;
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is not { } sequence) return;
        var steps = RobotSteps(item.Kind, item.RobotName, item.Robot, item.Point, NextStepOrdinal(sequence));
        if (steps.Count == 0 || !AcceptNewSteps(sequence, InsertionIndex(sequence, SelectedStep), steps)) return;
        if (SelectedStep is not { Action: not SequenceStepAction.Complete and not SequenceStepAction.None } && ReportBranchNeedsAnchor(sequence, fromCatalog: true)) return;
        SequenceEditResult? result = null;
        if (!RunCommitted(() =>
        {
            result = InsertAtAnchor(sequence, steps[0]);
            for (int index = 1; result.IsAccepted && index < steps.Count; index++)
                result = InsertAfterId(sequence, steps[index - 1].Id, steps[index], SequenceInsertBranchPath.None);
        })) return;
        ApplyStructuralResult(result!, steps[^1].Id);
        ReportStepAdded(result!);
        if (result!.IsAccepted) RobotStepKindAdded?.Invoke(this, EventArgs.Empty);
    }
    public ICommand CopyTeachingPreviewCommand => _copyTeachingPreviewCommand;
    public ICommand AddUnitSequenceCommand => _addUnitSequenceCommand;
    public ICommand ApplyUnitRepeatCommand => _applyUnitRepeatCommand;
    public ICommand DeleteStepCommand => _deleteStepCommand;
    public ICommand DuplicateStepCommand => _duplicateStepCommand;
    public ICommand SelectTableStepCommand { get; }
    public ICommand CommitTableNumberCommand { get; }
    public ICommand OpenTableRouteCommand { get; }
    public ICommand DuplicateTableStepsCommand { get; }
    public ICommand FilterStepKindCommand { get; }
    public ICommand PressStepRowCommand { get; }
    public ICommand ReleaseStepRowCommand { get; }
    public ICommand CommitInlineStepCommand { get; }
    public ICommand CopyStepCommand => _copyStepCommand;
    public ICommand PasteStepCommand => _pasteStepCommand;
    public ICommand MoveStepUpCommand => _moveStepUpCommand;
    public ICommand MoveStepDownCommand => _moveStepDownCommand;

    internal void InvalidateCommands()
    {
        BulkStepEdit.RefreshAvailability();
        OnPropertyChanged(nameof(CanChooseStepTemplate));
        OnPropertyChanged(nameof(StepInsertBlockedText));
        OnPropertyChanged(nameof(CanChooseCameraStepTemplate));
        _findNextStepCommand.RaiseCanExecuteChanged();
        _clearStepSearchCommand.RaiseCanExecuteChanged();
        ((RelayCommand)_addStepCommand).RaiseCanExecuteChanged();
        _addAxisStepCommand.RaiseCanExecuteChanged();
        _addCameraStepCommand.RaiseCanExecuteChanged();
        _addSignalStepCommand.RaiseCanExecuteChanged();
        _addSubsequenceStepCommand.RaiseCanExecuteChanged();
        _addUnitStepCommand.RaiseCanExecuteChanged();
        _addTransferStepCommand.RaiseCanExecuteChanged();
        _addWorkpieceStepCommand.RaiseCanExecuteChanged();
        _copyTeachingPreviewCommand.RaiseCanExecuteChanged();
        ((RelayCommand)_applyUnitRepeatCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_deleteStepCommand).RaiseCanExecuteChanged();
        _deletePickedStepsCommand.RaiseCanExecuteChanged();
        ((RelayCommand)_duplicateStepCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_copyStepCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_pasteStepCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_moveStepUpCommand).RaiseCanExecuteChanged();
        ((RelayCommand)_moveStepDownCommand).RaiseCanExecuteChanged();
        _testSelectedStepFromDockCommand?.RaiseCanExecuteChanged();
    }

    public event EventHandler<SequenceEditorChangedEventArgs>? DefinitionChanged;
    public event EventHandler? AxisStepAdded;
    public event EventHandler? CameraStepAdded;
    public event EventHandler? SignalStepAdded;
    public event EventHandler? SubsequenceStepAdded;
    public event EventHandler? UnitStepAdded;
    public event EventHandler? TransferStepAdded;
    public event EventHandler? WorkpieceStepAdded;
    public event EventHandler? RobotStepKindAdded;

    public void Load(MachineProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        CancelStepTrial();
        DetachStepDraft();
        _selectedStep = null;
        _selectedSequence = null;
        _runtimeSequenceId = null;
        _runtimeStepId = null;
        _alarmSequenceId = null;
        _runtimeStepPaused = false;
        _runtimeStepElapsed = _alarmStepElapsed = TimeSpan.Zero;
        _alarmStepId = null;
        _visitedSteps.Clear();
        _visitedRunId = null;
        _project = project;
        _axisStepTargetId = string.Empty;
        _axisStepTemplateId = "move-axis-home";
        _cameraStepTargetId = string.Empty;
        _signalStepTargetId = string.Empty;
        _signalStepTemplateId = string.Empty;
        _subsequenceStepTargetId = string.Empty;
        _workpieceStepTargetId = string.Empty;
        _workpieceStepTemplateId = string.Empty;
        _transferStepOwnerId = string.Empty;
        _transferStepTargetId = string.Empty;
        _transferStepDestinationId = string.Empty;
        _unitStepTargetId = string.Empty;
        _unitStepTemplateId = string.Empty;
        TaskGroups.Clear();
        ProcessLanes.Clear();
        _expandedTaskGroups.Clear();
        _taskSequenceId = null;
        IsProcessAllUnits = false;
        IsProcessSummary = false;
        FlowZoom = 1;
        ProcessViewIndex = 0;
        if (_sequenceViewPreferences is null) IsProcessSceneVisible = false;
        _stepSearchText = string.Empty;
        OnPropertyChanged(nameof(StepSearchText));
        OnPropertyChanged(nameof(AvailableUnits));
        ResetValidationComparison();
        string? preferredId = project.Simulation.AutomaticRun?.SequenceId
            ?? SelectedSequence?.Id
            ?? project.Sequences.FirstOrDefault()?.Id;

        Sequences.Clear();
        foreach (SequenceDefinition sequence in project.Sequences)
        {
            Sequences.Add(sequence);
        }
        OnPropertyChanged(nameof(HasSequences));

        SelectedSequence = Sequences.FirstOrDefault(sequence =>
            string.Equals(sequence.Id, preferredId, StringComparison.Ordinal))
            ?? Sequences.FirstOrDefault();
        ReloadUnitRepeatDraft();
        if (SelectedSequence is null)
        {
            LoadAuthoringTargets();
            LoadSteps();
        }
        RaiseGenerationStateChanged();
    }

    /// <summary>실행 취소 · 확정 등으로 프로젝트의 시퀀스 객체가 바뀐 때만 목록을 다시 읽는다. 선택 시퀀스 · 스텝 ID를 유지하고 공정 화면 보기 상태는 건드리지 않는다.</summary>
    public bool ReloadSequencesIfReplaced()
    {
        if (_disposed || (_project.Sequences.Count == Sequences.Count && _project.Sequences.Zip(Sequences).All(pair => ReferenceEquals(pair.First, pair.Second)))) return false;
        string? sequenceId = SelectedSequence?.Id;
        string? stepId = SelectedStep?.Id;
        if (!ResolvePendingStepDraft()) return false;
        // Load와 같은 순서: 목록을 비울 때 콤보 상자가 null을 밀어 넣어도 초안 확인이 다시 뜨지 않게 선택부터 비운다.
        DetachStepDraft();
        _selectedStep = null;
        _selectedSequence = null;
        Sequences.Clear();
        foreach (SequenceDefinition sequence in _project.Sequences) Sequences.Add(sequence);
        OnPropertyChanged(nameof(HasSequences));
        SelectedSequence = Sequences.FirstOrDefault(sequence => string.Equals(sequence.Id, sequenceId, StringComparison.Ordinal)) ?? Sequences.FirstOrDefault();
        if (SelectedSequence is null)
        {
            LoadAuthoringTargets();
            LoadSteps();
        }
        else if (stepId is not null && Steps.FirstOrDefault(step => string.Equals(step.Id, stepId, StringComparison.Ordinal)) is { } sameStep)
        {
            SelectedStep = sameStep;
        }
        RaiseGenerationStateChanged();
        DefinitionChanged?.Invoke(this, new SequenceEditorChangedEventArgs(true));
        return true;
    }

    internal void RefreshAfterPlacementMove()
    {
        BulkStepEdit.InvalidateReview();
        Validate();
    }

    public void RefreshAuthoringTargets()
    {
        if (!ResolvePendingStepDraft()) return;
        string? selectedStepId = SelectedStep?.Id;
        LoadAuthoringTargets();
        LoadSteps(selectedStepId);
    }

    private static string VisitedKey(string sequenceId, string stepId) => sequenceId + "\n" + stepId;

    /// <summary>runId가 지금 보이는 실행과 다르면(새 실행) 지나간 스텝 표시를 지우고 그 실행 기준으로 다시 모은다. 같은 실행이면 아무것도 하지 않는다.</summary>
    public void BeginVisitedTrace(string runId)
    {
        if (_disposed || string.Equals(_visitedRunId, runId, StringComparison.Ordinal)) return;
        _visitedRunId = runId;
        if (_visitedSteps.Count == 0) return;
        _visitedSteps.Clear();
        RefreshTaskIndicators();
    }

    /// <summary>끝난 실행의 기록(스텝 순서)으로 지나간 스텝을 채운다. 다른 실행의 기록이면 무시한다.</summary>
    public void CompleteVisitedTrace(string runId, IEnumerable<(string SequenceId, string StepId)> steps)
    {
        if (_disposed || !string.Equals(_visitedRunId, runId, StringComparison.Ordinal)) return;
        bool added = false;
        foreach (var (sequenceId, stepId) in steps) added |= _visitedSteps.Add(VisitedKey(sequenceId, stepId));
        if (added) RefreshTaskIndicators();
    }

    /// <summary>지나간 스텝 표시를 지운다. 시퀀스를 고치면 그 실행 결과와 맞지 않으므로 지운다(시안: 레시피 판이 실행 때와 같을 때만 표시).</summary>
    public void ClearVisitedTrace()
    {
        _visitedRunId = null;
        if (_visitedSteps.Count == 0) return;
        _visitedSteps.Clear();
        RefreshTaskIndicators();
    }

    public void ApplyRuntimeStep(string? sequenceId, string? stepId, bool paused = false, TimeSpan elapsed = default)
    {
        if (_disposed) return;
        if (_visitedRunId is not null && sequenceId is not null && stepId is not null) _visitedSteps.Add(VisitedKey(sequenceId, stepId));
        bool identityChanged = _runtimeSequenceId != sequenceId || _runtimeStepId != stepId;
        if (!identityChanged && _runtimeStepPaused == paused && _runtimeStepElapsed == elapsed) return;

        _runtimeSequenceId = sequenceId;
        _runtimeStepId = stepId;
        _runtimeStepPaused = paused;
        _runtimeStepElapsed = elapsed;
        if (identityChanged) UpdateExecutionStepIndicators();
        else RefreshRuntimeCardTiming();
    }

    public void ApplyRuntimeAlarm(string? sequenceId, string? stepId, TimeSpan elapsed = default)
    {
        if (_disposed) return;
        bool identityChanged = _alarmSequenceId != sequenceId || _alarmStepId != stepId;
        if (!identityChanged && _alarmStepElapsed == elapsed) return;

        _alarmSequenceId = sequenceId;
        _alarmStepId = stepId;
        _alarmStepElapsed = elapsed;
        if (identityChanged) UpdateExecutionStepIndicators();
        else RefreshRuntimeCardTiming();
    }

    private bool _showAllSceneNames;
    public bool ShowAllSceneNames
    {
        get => _showAllSceneNames;
        set => SetProperty(ref _showAllSceneNames, value);
    }

    private string? _playheadStepId;
    internal string? PlayheadStepId => _playheadStepId;

    /// <summary>
    /// 시안 v24 재생 막대: 재생 헤드가 있는 스텝. 그 스텝을 가진 흐름도 카드에 고리를 그린다(실행 중 맥박과 다른, 편집용 표시).
    /// 카드는 흐름도를 다시 만들 때마다 새로 생기므로 만들 때도 이 값을 다시 건다(<see cref="ApplyPlayheadToGroups"/>).
    /// </summary>
    public void SetPlayheadStep(string? stepId)
    {
        if (_playheadStepId == stepId) return;
        _playheadStepId = stepId;
        OnPropertyChanged(nameof(PlayheadStepId));
        ApplyPlayheadToGroups();
    }

    /// <summary>시안 v24(11차): 재생 막대가 재생하는 동안 흐름도 · 표의 연필을 숨긴다(멈추면 그 시점 스텝을 고른다).</summary>
    public bool IsPlaybackPlaying { get; private set; }

    public void SetPlaybackPlaying(bool playing)
    {
        if (IsPlaybackPlaying == playing) return;
        IsPlaybackPlaying = playing;
        OnPropertyChanged(nameof(IsPlaybackPlaying));
    }

    private void ApplyPlayheadToGroups()
    {
        foreach (var group in TaskGroups.Concat(ProcessLanes.SelectMany(lane => lane.Groups))) group.SetPlayhead(_playheadStepId);
    }

    private void RefreshRuntimeCardTiming()
    {
        foreach (var group in TaskGroups.Concat(ProcessLanes.SelectMany(lane => lane.Groups)))
            if (group.IsExecuting || group.IsAlarm || group.HasRuntimeStatus)
                group.RefreshRuntimeStatus(_runtimeStepPaused, _runtimeStepElapsed, _alarmStepElapsed);
    }

    private void UpdateExecutionStepIndicators()
    {
        bool selectedSequenceIsRunning = string.Equals(SelectedSequence?.Id, _runtimeSequenceId, StringComparison.Ordinal)
            && !string.IsNullOrEmpty(_runtimeStepId);
        bool selectedSequenceIsAlarm = string.Equals(SelectedSequence?.Id, _alarmSequenceId, StringComparison.Ordinal)
            && !string.IsNullOrEmpty(_alarmStepId);
        foreach (SequenceStepEditorItem step in Steps)
        {
            step.IsExecuting = selectedSequenceIsRunning && string.Equals(step.Id, _runtimeStepId, StringComparison.Ordinal);
            step.IsAlarm = selectedSequenceIsAlarm && string.Equals(step.Id, _alarmStepId, StringComparison.Ordinal);
        }
        OnPropertyChanged(nameof(HasExecutingStep));
        OnPropertyChanged(nameof(StepListCountText));
        OnPropertyChanged(nameof(CurrentRuntimeStepName));
        RefreshTaskIndicators();
    }

    private void LoadAuthoringTargets()
    {
        SequenceAuthoringTargetCatalogSnapshot targetCatalog = _targetCatalog.Build(_project, SelectedSequence?.UnitId);
        _authoringTargets = targetCatalog.AuthoringTargets;
        _workpieceTargets = targetCatalog.WorkpieceTargets;
        _expectedStateTargets = targetCatalog.ExpectedStateTargets;
        string? preferredTemplateId = SelectedTemplate?.Id;
        Templates.Clear();
        foreach (SequenceStepTemplateDefinition template in
                 _templateCatalog.GetAvailableTemplates(_targetCatalog.GetTargetsForSequence(_authoringTargets, SelectedSequence)))
        {
            Templates.Add(template);
        }
        SelectedTemplate = Templates.FirstOrDefault(template =>
            string.Equals(template.Id, preferredTemplateId, StringComparison.Ordinal))
            ?? Templates.FirstOrDefault();
        OnPropertyChanged(nameof(HasTemplates));
        RefreshAxisStepAuthoring(refreshTargets: true);
        RefreshCameraStepAuthoring(refreshTargets: true);
        RefreshSignalStepAuthoring(refreshTargets: true);
        RefreshSubsequenceStepAuthoring(refreshTargets: true);
        RefreshUnitStepAuthoring(refreshTargets: true);
        RefreshTransferStepAuthoring(refreshTargets: true);
        RefreshWorkpieceStepAuthoring(refreshTargets: true);
    }

    public void RefreshLocalization()
    {
        if (_disposed)
        {
            return;
        }

        RefreshAxisStepAuthoring(refreshTargets: true);
        RefreshCameraStepAuthoring(refreshTargets: true);
        RefreshSignalStepAuthoring(refreshTargets: true);
        RefreshSubsequenceStepAuthoring(refreshTargets: true);
        RefreshUnitStepAuthoring(refreshTargets: true);
        RefreshTransferStepAuthoring(refreshTargets: true);
        RefreshWorkpieceStepAuthoring(refreshTargets: true);
        OnPropertyChanged(nameof(AvailableUnits));
        OnPropertyChanged(nameof(SelectedUnitId));
        OnPropertyChanged(nameof(Sequences));
        OnPropertyChanged(nameof(SelectedSequence));
        OnPropertyChanged(nameof(Templates));
        OnPropertyChanged(nameof(SelectedTemplate));
        OnPropertyChanged(nameof(ValidationSummary));
        OnPropertyChanged(nameof(StepListCountText));
        OnPropertyChanged(nameof(SequenceUnitNameText));
        OnPropertyChanged(nameof(StructuralEditStatus));
        OnPropertyChanged(nameof(ValidationComparisonText));
        RaiseGenerationStateChanged();
        _stepEditors.RefreshLocalization();
        RefreshStepSearch();
        SelectedStepDraft?.RefreshLocalization();
        RefreshStepDraftState();
        OnPropertyChanged(nameof(StepTestStatusText));
        OnPropertyChanged(nameof(CurrentRuntimeStepName));
        Validate();
        BulkStepEdit.RefreshLocalization();
    }

    public void SelectSequence(string sequenceId)
    {
        SelectedSequence = Sequences.FirstOrDefault(sequence =>
            string.Equals(sequence.Id, sequenceId, StringComparison.Ordinal));
    }

    public void SelectStep(string stepId)
    {
        SequenceDefinition? owner = Sequences.FirstOrDefault(sequence =>
            sequence.Steps.Any(step => string.Equals(step.Id, stepId, StringComparison.Ordinal)));
        if (owner is null)
        {
            return;
        }

        SelectStep(owner.Id, stepId);
    }

    public void SelectStep(string sequenceId, string stepId)
    {
        SelectedSequence = Sequences.FirstOrDefault(sequence =>
            string.Equals(sequence.Id, sequenceId, StringComparison.Ordinal));
        SelectedStep = Steps.FirstOrDefault(step =>
            string.Equals(step.Id, stepId, StringComparison.Ordinal));
    }

    public string? TryAddStepForTarget(string targetId)
    {
        SequenceAuthoringTarget? target = _targetCatalog.GetTargetsForSequence(_authoringTargets, SelectedSequence).FirstOrDefault(candidate =>
            string.Equals(candidate.Id, targetId, StringComparison.Ordinal));
        if (_disposed || !IsEditable || IsStepTestBusy || SelectedSequence is null || target is null || !ResolvePendingStepDraft())
        {
            StructuralEditStatus = OpenVisionLanguageService.T(
                "Sequence.SelectEditableHint",
                "편집 가능한 시퀀스와 호환되는 대상을 선택하세요.",
                "Select an editable sequence and a compatible target.");
            return null;
        }

        string templateId = target.Kind switch
        {
            SequenceAuthoringTargetKind.DigitalInput => "wait-input-on",
            SequenceAuthoringTargetKind.DigitalOutput => "set-output-on",
            SequenceAuthoringTargetKind.Axis => "move-axis-home",
            SequenceAuthoringTargetKind.Camera => "trigger-camera",
            SequenceAuthoringTargetKind.Subsequence => "call-subsequence",
            _ => string.Empty
        };
        int ordinal = NextStepOrdinal(SelectedSequence);
        SequenceStepDraftResult draft = CreateTemplateDraft(
            templateId,
            $"step-{ordinal}",
            [target]);
        if (!draft.IsCreated || draft.Step is null)
        {
            StructuralEditStatus = draft.Message;
            return null;
        }

        SequenceDefinition targetSequence = SelectedSequence;
        if (!AcceptNewSteps(targetSequence, InsertionIndex(targetSequence, SelectedStep), [draft.Step])) return null;
        SequenceEditResult? result = null;
        if (!RunCommitted(() => result = InsertAtAnchor(targetSequence, draft.Step))) return null;
        ApplyStructuralResult(result!, draft.Step.Id);
        ReportStepAdded(result!);
        return result!.IsAccepted ? draft.Step.Id : null;
    }

    private void LoadSteps(string? selectedStepId = null, bool preserveMultiSelection = false)
    {
        BulkStepEdit.InvalidateReview();
        RememberTaskExpansion();
        // 새 선택 알림이 같은 ID의 이전 그룹을 펼치지 않도록 먼저 표시 자료를 비운다.
        TaskGroups.Clear();
        ProcessLanes.Clear();
        _taskSequenceId = null;
        if (!preserveMultiSelection && _multiSelectedIds.Count > 0)
        {
            // 구조 변경 · 유닛 전환이면 선택이 풀린다. 표시는 아래 Validate 쪽 갱신이 다시 그린다.
            _multiSelectedIds.Clear();
            OnPropertyChanged(nameof(HasMultiSelection));
            OnPropertyChanged(nameof(MultiSelectionText));
            ((RelayCommand)ClearMultiSelectionCommand).RaiseCanExecuteChanged();
            _deletePickedStepsCommand.RaiseCanExecuteChanged();
        }
        _isLoadingSteps = true;
        _stepEditors.Clear();
        SelectedStep = null;
        if (SelectedSequence is not null)
        {
            _stepEditors.Populate(SelectedSequence, _authoringTargets, _workpieceTargets, _expectedStateTargets, _project.Axes, _project.Devices,
                    OpenVisionLab.Machine.Recipes.RecipeCopyService.ExampleSourceId(_project));
            SelectedStep = _stepEditors.Find(selectedStepId) ?? Steps.FirstOrDefault();
        }

        _isLoadingSteps = false;
        RefreshStepSearch();
        UpdateExecutionStepIndicators();

        Validate();
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshStepSearch()
    {
        string query = StepSearchText.Trim();
        _stepSearchMatchCount = 0;
        _nextStepSearchIndex = 0;
        var scope = SearchScopeSteps().ToHashSet();
        foreach (var step in Steps.Concat(ProcessLanes.SelectMany(lane => lane.Steps)).Distinct())
        {
            step.IsSearchMatch = scope.Contains(step) && query.Length > 0
                && $"{step.Id} {step.DisplayName} {step.StepListTargetText} {step.TargetId}".Contains(query, StringComparison.OrdinalIgnoreCase);
            if (step.IsSearchMatch) _stepSearchMatchCount++;
        }
        OnPropertyChanged(nameof(StepSearchMatchCount));
        OnPropertyChanged(nameof(StepSearchStatusText));
        _findNextStepCommand.RaiseCanExecuteChanged();
        _clearStepSearchCommand.RaiseCanExecuteChanged();
        RefreshTaskIndicators();
    }

    private void RefreshTaskGroups()
    {
        OnPropertyChanged(nameof(CanOfferCycleDraft));
        _stepErrorCount = Math.Max(StartCheckErrorCountProvider?.Invoke() ?? 0, ValidationIssues.Count);
        OnPropertyChanged(nameof(HasStepIssueBadge));
        OnPropertyChanged(nameof(StepIssueBadgeText));
        OnPropertyChanged(nameof(StepIssueBadgeToolTip));
        RememberTaskExpansion();
        TaskGroups.Clear();
        _taskSequenceId = SelectedSequence?.Id;
        if (SelectedSequence is null) { RefreshProcessLanes(); return; }
        _expandedTaskGroups.TryGetValue(SelectedSequence.Id, out var expanded);
        foreach (var group in SequenceTaskOverview.Build(_project, SelectedSequence))
        {
            var item = new SequenceTaskGroupViewModel(group.Kind, group.StepIndices.Select(index => Steps[index]).ToArray());
            item.IsExpanded = expanded?.Contains(item.Key) == true;
            TaskGroups.Add(item);
        }
        RefreshTaskIndicators(revealSelection: true);
        RefreshProcessLanes();
    }

    private void RememberTaskExpansion()
    {
        if (_taskSequenceId is not null) _expandedTaskGroups[_taskSequenceId] = TaskGroups.Where(group => group.IsExpanded).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var lane in ProcessLanes)
        {
            if (lane.Definition is not { } sequence || sequence.Id == _taskSequenceId || !lane.Groups.Any(group => group.IsGroup)) continue;
            _expandedTaskGroups[sequence.Id] = lane.Groups.Where(group => group.IsExpanded).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        }
    }

    private IEnumerable<SequenceStepEditorItem> SearchScopeSteps() => IsProcessAllUnits
        ? ProcessLanes.SelectMany(lane => lane.Steps) : Steps;

    private void RefreshProcessLanes()
    {
        if (_disposed) return;
        RememberTaskExpansion();
        var foldedTableStages = ProcessLanes.SelectMany(lane => lane.TableStages).Where(stage => !stage.IsExpanded)
            .Select(stage => stage.Key).ToHashSet(StringComparer.Ordinal);
        ProcessLanes.Clear();
        if (!IsProcessAllUnits)
        {
            if (SelectedSequence is { } selected) AddLane(selected, SequenceUnitNameText);
        }
        else
        {
            var units = _project.Stations.SelectMany(station => station.Units).ToArray();
            foreach (var unit in units)
            {
                var sequences = Sequences.Where(sequence => sequence.UnitId == unit.Id).ToArray();
                if (sequences.Length == 0) AddLane(null, unit.Name);
                foreach (var sequence in sequences) AddLane(sequence, unit.Name);
            }
            foreach (var sequence in Sequences.Where(sequence => !units.Any(unit => unit.Id == sequence.UnitId))) AddLane(sequence, sequence.Name);
        }
        _branchExits = ProcessLanes.Where(lane => lane.Definition is { } sequence && Sequences.Count(item => item.Id == sequence.Id) == 1)
            .SelectMany(lane => lane.InspectionExits)
            .DistinctBy(exit => (exit.Route, exit.Step.SequenceId, exit.Step.Id)).ToArray();
        OnPropertyChanged(nameof(HasBranchExits));
        _findBranchExitCommand.RaiseCanExecuteChanged();
        RefreshTaskIndicators(revealSelection: true);
        _selectOverviewStepCommand.RaiseCanExecuteChanged();
        _beginRouteDestinationSelectionCommand.RaiseCanExecuteChanged();
        RefreshStepSearch();

        void AddLane(SequenceDefinition? sequence, string name)
        {
            IReadOnlyList<SequenceStepEditorItem> steps = Array.Empty<SequenceStepEditorItem>();
            IReadOnlyList<SequenceValidationIssue> issues = Array.Empty<SequenceValidationIssue>();
            IReadOnlyList<SequenceTaskGroupViewModel> groups = Array.Empty<SequenceTaskGroupViewModel>();
            if (sequence is not null)
            {
                bool selected = ReferenceEquals(sequence, SelectedSequence);
                if (selected) { steps = Steps.ToArray(); issues = ValidationIssues.ToArray(); }
                else
                {
                    var targets = _targetCatalog.Build(_project, sequence.UnitId);
                    // Other lanes are display snapshots; retain no second editing session or subscriptions.
                    using var collection = new SequenceStepEditorCollection(_templateCatalog, _targetCatalog);
                    collection.Populate(sequence, targets.AuthoringTargets, targets.WorkpieceTargets, targets.ExpectedStateTargets, _project.Axes, _project.Devices,
                    OpenVisionLab.Machine.Recipes.RecipeCopyService.ExampleSourceId(_project));
                    steps = collection.Items.ToArray();
                    int repeat = _project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == sequence.UnitId)?.RepeatCount ?? 1;
                    var errors = new SequenceCompiler().Compile(sequence, _targetCatalog.BuildCompilationTargets(_project), repeat).Errors;
                    collection.SetValidation(errors);
                    collection.SetReachability(sequence);
                    issues = errors.Select(error => new SequenceValidationIssue(error.Code, sequence.Id, error.StepId, null, ResolveValidationProperty(error.Code), error.UserMessageKey is null ? error.Message : SequenceStepEditorItem.IssueText(error))).ToArray();
                }
                groups = IsProcessSummary && selected ? TaskGroups.ToArray()
                    : IsProcessSummary ? SequenceTaskOverview.Build(_project, sequence).Select(group => new SequenceTaskGroupViewModel(group.Kind, group.StepIndices.Select(index => steps[index]).ToArray())).ToArray()
                    : steps.Select(step => new SequenceTaskGroupViewModel(SequenceTaskKind.Step, new[] { step })).ToArray();
                if (IsProcessSummary && !selected && _expandedTaskGroups.TryGetValue(sequence.Id, out var expanded))
                    foreach (var group in groups) group.IsExpanded = expanded.Contains(group.Key);
            }
            ProcessLanes.Add(new SequenceTaskLaneViewModel(sequence, name, steps, groups, issues, foldedTableStages));
        }
        ApplyPlayheadToGroups();
    }

    private bool CanSelectOverviewStep(object? parameter) => !_disposed && !_isResolvingStepDraft && parameter is SequenceStepEditorItem step
        && (IsSelectingRouteDestination ? IsStepDraftEditable && CanSelectOverviewSequence?.Invoke() != false && IsProcessOverview
            && SelectedStep is { } source && source.DefinitionSnapshot == _stepDraftBase && SelectedSequence is { } sequence
            && _project.Sequences.Contains(sequence)
            // 다른 유닛 카드는 눌러서 거부 문구를 보이게 하려고 활성으로 둔다(spec5:855). 실행해도 초안은 바뀌지 않는다.
            && ((Steps.Contains(step) && sequence.Steps.Count(candidate => candidate.Id == step.Id) == 1)
                || (!Steps.Contains(step) && ProcessLanes.Any(lane => !ReferenceEquals(lane.Definition, sequence) && lane.Steps.Contains(step))))
            && sequence.Steps.ElementAtOrDefault(source.Order - 1)?.Id == source.Id
            : Steps.Contains(step) || (CanSelectOverviewSequence?.Invoke() != false && ProcessLanes.Any(lane => lane.Steps.Contains(step))));

    private bool CanBeginRouteDestinationSelection(object? parameter) => !_disposed && !_isResolvingStepDraft && !IsSelectingRouteDestination
        && !IsStepTestBusy && IsProcessOverview && CanSelectOverviewSequence?.Invoke() != false && parameter is SequenceTaskRoute route
        && ProcessLanes.Any(lane => lane.Routes.Any(candidate => ReferenceEquals(candidate, route))) && CanSelectOverviewStep(route.Source);

    private void BeginRouteDestinationSelection(object? parameter)
    {
        if (!CanBeginRouteDestinationSelection(parameter) || parameter is not SequenceTaskRoute route) return;
        var sequence = ProcessLanes.First(lane => lane.Routes.Any(candidate => ReferenceEquals(candidate, route))).Definition;
        var source = sequence?.Steps.ElementAtOrDefault(route.Source.Order - 1);
        var project = _project;
        SelectOverviewStep(route.Source);
        var selected = SelectedStep;
        if (_disposed || !ReferenceEquals(project, _project) || !IsStepDraftEditable || !IsProcessOverview || CanSelectOverviewSequence?.Invoke() == false || !ReferenceEquals(SelectedSequence, sequence)
            || source is null || selected is null || !ReferenceEquals(sequence?.Steps.ElementAtOrDefault(selected.Order - 1), source)
            || source.Id != selected.Id || selected.Action is SequenceStepAction.Complete or SequenceStepAction.None
            || route.PropertyName is not (nameof(SequenceStepEditorItem.NextStepId) or nameof(SequenceStepEditorItem.ErrorStepId) or nameof(SequenceStepEditorItem.FailureStepId))
            || (route.PropertyName == nameof(SequenceStepEditorItem.FailureStepId) && !selected.HasFailureRoute)) return;
        IsProcessSummary = false;
        _routeDestinationProperty = route.PropertyName;
        RefreshRouteDestinationSelection();
        OnPropertyChanged(nameof(SelectedStep));
    }

    private void CancelRouteDestinationSelection()
    {
        if (!IsSelectingRouteDestination) return;
        _routeDestinationProperty = null;
        RefreshRouteDestinationSelection();
    }

    private SequenceStepEditorItem? CycleEndStep() => Steps.LastOrDefault(step => step.Action == SequenceStepAction.Complete);

    private void RefreshRouteDestinationSelection()
    {
        RouteDestinationRejection = string.Empty;
        _cycleEndRouteDestinationCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsSelectingRouteDestination));
        OnPropertyChanged(nameof(RouteDestinationSelectionText));
        _beginRouteDestinationSelectionCommand.RaiseCanExecuteChanged();
        _cancelRouteDestinationSelectionCommand.RaiseCanExecuteChanged();
        _selectOverviewStepCommand.RaiseCanExecuteChanged();
    }

    private void SelectOverviewStep(object? parameter)
    {
        if (!CanSelectOverviewStep(parameter) || parameter is not SequenceStepEditorItem step) return;
        if (IsSelectingRouteDestination)
        {
            if (!Steps.Contains(step)) { RouteDestinationRejection = OpenVisionLanguageService.T("Seq.RouteBand.RejectOtherUnit"); return; }
            // 알람 이동(ErrorStepId)은 이 띠의 제한 대상이 아니다. 반복 연결은 스텝 설정에서 편집한다.
            var property = _routeDestinationProperty;
            var origin = SelectedStep;
            if (property != nameof(SequenceStepEditorItem.ErrorStepId) && origin is not null && step.Order <= origin.Order)
            { RouteDestinationRejection = OpenVisionLanguageService.T("Seq.RouteBand.RejectEarlier"); return; }
            if (!ResolvePendingStepDraft(preserveRouteSelection: true) || property != _routeDestinationProperty || !ReferenceEquals(origin, SelectedStep)
                || !CanSelectOverviewStep(step) || SelectedStepDraft is not { } draft) return;
            switch (property)
            {
                case nameof(SequenceStepEditorItem.NextStepId): draft.NextStepId = step.Id; break;
                case nameof(SequenceStepEditorItem.ErrorStepId): draft.ErrorStepId = step.Id; break;
                case nameof(SequenceStepEditorItem.FailureStepId): draft.FailureStepId = step.Id; break;
            }
            if (!TryApplyStepDraft())
            {
                var rejection = StepDraftErrorText;
                ReloadStepDraft(preserveRouteSelection: true);
                RouteDestinationRejection = rejection.Length > 0 ? rejection : OpenVisionLanguageService.T("Shell.EditLockedToast");
                return;
            }
            CancelRouteDestinationSelection();
            OnPropertyChanged(nameof(SelectedStep));
            return;
        }
        ClearMultiSelection();
        if (Steps.Contains(step)) { SelectedStep = step; return; }
        var lane = ProcessLanes.First(item => item.Steps.Contains(step));
        var sequence = lane.Definition;
        var target = sequence?.Steps.ElementAtOrDefault(step.Order - 1);
        var project = _project;
        if (sequence is null || target is null) return;
        var navigate = SelectOverviewSequence;
        if (navigate is not null)
        {
            if (!navigate(sequence)) return;
        }
        else
        {
            if (!ResolvePendingStepDraft()) return;
        }
        if (_disposed || !ReferenceEquals(project, _project) || !_project.Sequences.Contains(sequence) || !sequence.Steps.Contains(target)) return;
        if (navigate is null) SelectedSequence = sequence;
        if (!ReferenceEquals(SelectedSequence, sequence)) return;
        SelectedStep = Steps.ElementAtOrDefault(sequence.Steps.IndexOf(target));
    }

    internal bool SelectStepForContextMenu(SequenceStepEditorItem step, bool selectIndividual = false)
    {
        if (IsSelectingRouteDestination || !CanSelectOverviewStep(step)) return false;
        if (Steps.Contains(step))
        {
            bool picked = _multiSelectedIds.Count == 0 ? ReferenceEquals(SelectedStep, step) : _multiSelectedIds.Contains(step.Id);
            if (!selectIndividual && picked) return true;
            SelectedStep = step;
            if (!ReferenceEquals(SelectedStep, step)) return false;
            if (!picked) ClearMultiSelection();
            return true;
        }

        if (!ResolvePendingDraftsForSelection() || !CanSelectOverviewStep(step)) return false;
        var sequence = ProcessLanes.First(lane => lane.Steps.Contains(step)).Definition;
        SelectOverviewStep(step);
        return ReferenceEquals(SelectedSequence, sequence) && SelectedStep?.Id == step.Id;
    }

    internal bool ShowStepListProperties(SequenceStepEditorItem step)
    {
        if (!SelectStepForContextMenu(step, selectIndividual: true) || SelectedStep is not { } selected) return false;
        if (!MatchesStepListFilter(selected))
        {
            StepListSearchText = string.Empty;
            StepListKindFilter = string.Empty;
        }
        _stepListClickSelecting = true;
        ApplyStepListExpansion(selected);
        return true;
    }

    private void RefreshTaskIndicators(bool revealSelection = false)
    {
        var path = _branchExits.FirstOrDefault(exit => ReferenceEquals(exit.Step, SelectedStep))?.Path;
        var selectedIds = HasMultiSelection ? _multiSelectedIds.ToHashSet(StringComparer.Ordinal) : null;
        foreach (var step in Steps)
        {
            step.IsEditingSelection = ReferenceEquals(step, SelectedStep);
            step.IsVisited = _visitedSteps.Count > 0 && _visitedSteps.Contains(VisitedKey(step.SequenceId, step.Id));
        }
        foreach (var group in TaskGroups)
        {
            group.Refresh(SelectedStep?.Id, ValidationIssues, Steps, selectedIds);
            group.RefreshRuntimeStatus(_runtimeStepPaused, _runtimeStepElapsed, _alarmStepElapsed);
            if (revealSelection && group.IsSelected) group.IsExpanded = true;
        }
        foreach (var lane in ProcessLanes)
        {
            bool selected = ReferenceEquals(lane.Definition, SelectedSequence);
            foreach (var step in lane.Steps)
            {
                step.IsEditingSelection = selected && ReferenceEquals(step, SelectedStep);
                step.IsExecuting = step.SequenceId == _runtimeSequenceId && step.Id == _runtimeStepId;
                step.IsAlarm = step.SequenceId == _alarmSequenceId && step.Id == _alarmStepId;
                step.IsVisited = _visitedSteps.Count > 0 && _visitedSteps.Contains(VisitedKey(step.SequenceId, step.Id));
            }
            if (revealSelection && selected && SelectedStep is { } reveal)
                foreach (var stage in lane.TableStages.Where(stage => stage.Steps.Contains(reveal))) stage.IsExpanded = true;
            foreach (var group in lane.Groups)
            {
                group.IsOnExitPath = selected && path is not null && group.Steps.Any(step => path.Contains(step.Id));
                group.Refresh(selected ? SelectedStep?.Id : null, lane.Issues, lane.Steps, selected ? selectedIds : null);
                group.RefreshRuntimeStatus(_runtimeStepPaused, _runtimeStepElapsed, _alarmStepElapsed);
                if (revealSelection && group.IsSelected) group.IsExpanded = true;
            }
        }
        RefreshTablePendingStatus();
    }

    private void RefreshTablePendingStatus()
    {
        var pending = HasPendingStepDraft ? SelectedStep : null;
        foreach (var lane in ProcessLanes)
            foreach (var stage in lane.TableStages)
                stage.HasPendingEdit = pending is not null && stage.Steps.Contains(pending);
    }

    private bool CanFindBranchExit(object? parameter) => !_disposed && !_isResolvingStepDraft && !IsStepTestBusy
        && !IsSelectingRouteDestination && !IsPlaybackPlaying && parameter is string route
        && _branchExits.Any(exit => exit.Route == route && CanSelectOverviewStep(exit.Step));

    private void FindBranchExit(object? parameter)
    {
        if (!CanFindBranchExit(parameter) || parameter is not string route) return;
        var exits = _branchExits.Where(exit => exit.Route == route && CanSelectOverviewStep(exit.Step)).ToArray();
        int current = Array.FindIndex(exits, exit => ReferenceEquals(exit.Step, SelectedStep));
        // 처음에는 현재 분기와 유닛을 우선하고 같은 배출을 다시 찾으면 보이는 유닛 전체를 순회한다.
        var branch = SelectedStep is { } step
            ? _branchExits.FirstOrDefault(exit => exit.Step.SequenceId == step.SequenceId && exit.Path.Contains(step.Id))?.Branch
            : null;
        var target = current >= 0 ? exits[(current + 1) % exits.Length]
            : exits.FirstOrDefault(exit => ReferenceEquals(exit.Branch, branch))
                ?? exits.FirstOrDefault(exit => exit.Step.SequenceId == SelectedSequence?.Id) ?? exits[0];
        SelectOverviewStep(target.Step);
        if (SelectedSequence?.Id != target.Step.SequenceId || SelectedStep?.Id != target.Step.Id) return;
        IsProcessSummary = false;
        BranchExitRevealRequested?.Invoke(this, EventArgs.Empty);
    }

    private void FindNextStep()
    {
        if (_disposed || _isResolvingStepDraft) return;
        var matches = SearchScopeSteps().Where(step => step.IsSearchMatch).ToArray();
        if (matches.Length == 0) return;
        var next = matches[_nextStepSearchIndex % matches.Length];
        CancelRouteDestinationSelection();
        SelectOverviewStep(next);
        if (SelectedSequence?.Id != next.SequenceId || SelectedStep?.Id != next.Id) return;
        if (IsProcessOverview) { IsProcessSummary = false; FlowZoom = 1; }
        _nextStepSearchIndex = Math.Max(0, Array.FindIndex(SearchScopeSteps().Where(step => step.IsSearchMatch).ToArray(), step => step.SequenceId == next.SequenceId && step.Order == next.Order) + 1);
        OnPropertyChanged(nameof(SelectedStep));
    }

    private void AddStep(object? parameter, string? axisTargetId = null, string? cameraTargetId = null, string? signalTargetId = null,
        string? subsequenceTargetId = null, string? unitTargetId = null, string? transferTargetId = null, string? transferDestinationId = null,
        string? workpieceTargetId = null)
    {
        if (BlockIfEditLocked()) return;
        if (parameter is not null && (parameter is not SequenceStepTemplateDefinition supplied || !Templates.Contains(supplied))) return;
        var sequence = SelectedSequence;
        string? transferOwnerId = transferTargetId is not null ? UnitStepTarget?.Id : null;
        var template = parameter as SequenceStepTemplateDefinition ?? SelectedTemplate;
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is null || template is null)
        {
            return;
        }

        var targets = _targetCatalog.GetTargetsForSequence(_authoringTargets, SelectedSequence);
        if (axisTargetId is not null)
        {
            if (!ReferenceEquals(sequence, SelectedSequence) || !_project.Sequences.Contains(SelectedSequence)
                || axisTargetId != _axisStepTargetId || template.Id != _axisStepTemplateId || !CanInsertAtSelection()) return;
            var target = AxisStepTargets.SingleOrDefault(candidate => candidate.Id == axisTargetId);
            if (target is null) { RefreshAxisStepAuthoring(refreshTargets: true); return; }
            targets = [target];
        }
        if (cameraTargetId is not null)
        {
            if (!ReferenceEquals(sequence, SelectedSequence) || !_project.Sequences.Contains(SelectedSequence)
                || cameraTargetId != _cameraStepTargetId || template.Id != "trigger-camera" || !Templates.Contains(template) || !CanChangeCameraStructure()) return;
            var target = CameraStepTargets.SingleOrDefault(candidate => candidate.Id == cameraTargetId);
            if (target is null) { RefreshCameraStepAuthoring(refreshTargets: true); return; }
            targets = [target];
        }
        if (signalTargetId is not null)
        {
            if (!ReferenceEquals(sequence, SelectedSequence) || !_project.Sequences.Contains(SelectedSequence)
                || signalTargetId != _signalStepTargetId || template.Id != _signalStepTemplateId || !Templates.Contains(template) || !CanInsertAtSelection()) return;
            var target = SignalStepTargets.SingleOrDefault(candidate => candidate.Id == signalTargetId);
            if (target is null || !SignalStepTemplates.Contains(template)) { RefreshSignalStepAuthoring(refreshTargets: true); return; }
            targets = [target];
        }
        if (subsequenceTargetId is not null)
        {
            if (!ReferenceEquals(sequence, SelectedSequence) || !_project.Sequences.Contains(SelectedSequence)
                || subsequenceTargetId != _subsequenceStepTargetId || template.Id != "call-subsequence" || !Templates.Contains(template) || !CanInsertAtSelection()) return;
            var target = SubsequenceStepTargets.SingleOrDefault(candidate => candidate.Id == subsequenceTargetId);
            if (target is null) { RefreshSubsequenceStepAuthoring(refreshTargets: true); return; }
            targets = [target];
        }
        if (unitTargetId is not null)
        {
            if (!ReferenceEquals(sequence, SelectedSequence) || !_project.Sequences.Contains(SelectedSequence)
                || unitTargetId != _unitStepTargetId || template.Id != _unitStepTemplateId || !Templates.Contains(template) || !CanInsertAtSelection()) return;
            var target = UnitStepTarget;
            if (target?.Id != unitTargetId || !UnitStepTemplates.Contains(template)) { RefreshUnitStepAuthoring(refreshTargets: true); return; }
            targets = [target];
        }
        if (transferTargetId is not null)
        {
            if (!ReferenceEquals(sequence, SelectedSequence) || !_project.Sequences.Contains(SelectedSequence)
                || transferTargetId != _transferStepTargetId || transferDestinationId != _transferStepDestinationId
                || transferOwnerId != _transferStepOwnerId || transferOwnerId != UnitStepTarget?.Id
                || template.Id != "transfer-unit" || !Templates.Contains(template) || !CanInsertAtSelection()) return;
            var target = TransferStepTarget;
            if (target is null || TransferStepDestination is null) { RefreshTransferStepAuthoring(refreshTargets: true); return; }
            targets = [target];
        }
        if (workpieceTargetId is not null)
        {
            if (!ReferenceEquals(sequence, SelectedSequence) || !_project.Sequences.Contains(SelectedSequence)
                || workpieceTargetId != _workpieceStepTargetId || template.Id != _workpieceStepTemplateId || !Templates.Contains(template) || !CanInsertAtSelection()) return;
            var target = WorkpieceStepTarget;
            if (target is null || !WorkpieceStepTemplates.Contains(template)) { RefreshWorkpieceStepAuthoring(refreshTargets: true); return; }
            targets = [target];
        }
        int ordinal = NextStepOrdinal(SelectedSequence);
        // spec5:884 앞 스텝 = 앵커(없거나 종료면 종료 앞의 마지막 스텝). 대상은 앞 스텝 대상 → 후보 1개일 때만, 아니면 비워 둔다.
        SequenceStepDefinition? previousStep = SelectedStep is { Action: not SequenceStepAction.Complete and not SequenceStepAction.None } selectedAnchor
            ? SelectedSequence.Steps.FirstOrDefault(item => item.Id == selectedAnchor.Id)
            : SelectedSequence.Steps.LastOrDefault(item => item.Action is not SequenceStepAction.Complete and not SequenceStepAction.None);
        SequenceStepDraftResult draft = CreateTemplateDraft(template.Id, $"step-{ordinal}", targets, previousStep, autoSelectOnlyWhenUnambiguous: true);
        if (!draft.IsCreated || draft.Step is null)
        {
            StructuralEditStatus = draft.Message;
            return;
        }

        SequenceStepDefinition step = draft.Step;
        bool authoredAnalog = signalTargetId is not null && HasSignalAnalogRange;
        if (authoredAnalog)
        {
            if (SignalStepError.Length != 0) return;
            step.Parameter = SignalRangeParameter;
        }
        string? inRangeStepId = authoredAnalog && HasSignalAnalogBranch ? SignalInRangeStepId : null;
        string? outsideRangeStepId = authoredAnalog && HasSignalAnalogBranch ? SignalOutsideRangeStepId : null;
        if (template.Id == "trigger-camera")
        {
            if (!InsertCatalogCapture(SelectedSequence, step)) return;
            if (cameraTargetId is not null)
            {
                _cameraStepTargetId = string.Empty;
                RefreshCameraStepAuthoring();
                CameraStepAdded?.Invoke(this, EventArgs.Empty);
            }
            return;
        }
        if (transferTargetId is not null) step.DestinationUnitId = transferDestinationId;
        if (workpieceTargetId is not null) step.WorkpieceComponentId = workpieceTargetId;
        SequenceDefinition targetSequence = SelectedSequence;
        if (!AcceptNewSteps(targetSequence, InsertionIndex(targetSequence, SelectedStep), [step])) return;
        SequenceEditResult? result = null;
        if (!RunCommitted(() =>
        {
            result = InsertAtAnchor(targetSequence, step);
            if (result.IsAccepted && inRangeStepId is not null)
            {
                step.NextStepId = inRangeStepId;
                step.FailureStepId = outsideRangeStepId;
            }
        })) return;
        ApplyStructuralResult(result!, step.Id);
        ReportStepAdded(result!);
        if (axisTargetId is not null && result!.IsAccepted)
        {
            _axisStepTargetId = string.Empty;
            RefreshAxisStepAuthoring();
            AxisStepAdded?.Invoke(this, EventArgs.Empty);
        }
        if (signalTargetId is not null && result!.IsAccepted)
        {
            _signalStepTargetId = string.Empty;
            _signalStepTemplateId = string.Empty;
            ClearSignalAnalogDraft();
            RefreshSignalStepAuthoring();
            SignalStepAdded?.Invoke(this, EventArgs.Empty);
        }
        if (subsequenceTargetId is not null && result!.IsAccepted)
        {
            _subsequenceStepTargetId = string.Empty;
            RefreshSubsequenceStepAuthoring();
            SubsequenceStepAdded?.Invoke(this, EventArgs.Empty);
        }
        if (unitTargetId is not null && result!.IsAccepted)
        {
            _unitStepTemplateId = string.Empty;
            RefreshUnitStepAuthoring();
            UnitStepAdded?.Invoke(this, EventArgs.Empty);
        }
        if (transferTargetId is not null && result!.IsAccepted)
        {
            _transferStepTargetId = string.Empty;
            _transferStepDestinationId = string.Empty;
            RefreshTransferStepAuthoring();
            TransferStepAdded?.Invoke(this, EventArgs.Empty);
        }
        if (workpieceTargetId is not null && result!.IsAccepted)
        {
            _workpieceStepTargetId = string.Empty;
            _workpieceStepTemplateId = string.Empty;
            RefreshWorkpieceStepAuthoring();
            WorkpieceStepAdded?.Invoke(this, EventArgs.Empty);
        }
    }

    // spec5:870-1007 앵커 규칙: 선택 스텝 뒤에 이어 붙이고, 선택이 없거나 종료 스텝이면 마지막 스텝(종료 앞) 뒤에 넣는다.
    private bool InsertCatalogCapture(SequenceDefinition sequence, SequenceStepDefinition capture)
    {
        if (!CanChangeCameraStructure()) return false;
        var anchor = SelectedStep is { Action: not SequenceStepAction.Complete and not SequenceStepAction.None } selected
            ? selected : Steps.LastOrDefault(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None));
        var successor = sequence.Steps.ElementAtOrDefault(InsertionIndex(sequence, anchor));
        var device = _project.Devices.FirstOrDefault(item => item.Id == capture.TargetId);
        bool appendInspection = device?.Camera?.Inspection is { Provider: not CameraInspectionProvider.None }
            && !(successor?.Action == SequenceStepAction.WaitVisionResult && successor.TargetId == capture.TargetId);
        if (!appendInspection)
            return InsertStepAt(anchor, _ => capture);

        var inspection = SequenceDraftActions.InspectionResult(capture.TargetId, device!.Name);
        if (!SequenceDraftInsertion.TryCreate(_project, sequence, anchor?.Id, SequenceInsertBranchPath.None,
            [capture, inspection], out var plan, out var error, DraftRevision))
        {
            StructuralEditStatus = error;
            return false;
        }
        if (!TryApplySequenceDraft(plan!, OpenVisionLanguageService.T("R24.AddStepTitle"),
            OpenVisionLanguageService.T("Seq.StepAddedLinked"))) return false;
        SelectStep(sequence.Id, capture.Id);
        return true;
    }

    private SequenceEditResult InsertAtAnchor(SequenceDefinition sequence, SequenceStepDefinition step) =>
        SelectedStep is { Action: not SequenceStepAction.Complete and not SequenceStepAction.None } anchor
            ? InsertAfterId(sequence, anchor.Id, step, SequenceInsertBranchPath.None)
            : _editor.InsertBeforeTerminal(sequence, step);

    // 팝업용 삽입: 앵커 뒤(앵커 없음 · 종료 스텝이면 종료 앞)에 넣는다. 결과 문구는 StructuralEditStatus.
    // spec5 7.3: 앵커가 판정 분기면 branchPath(OK · NG)로 고른 경로의 기존 연결이 새 스텝 뒤로 이어진다. 고르지 않으면 넣지 않는다.
    internal bool InsertStepAt(SequenceStepEditorItem? anchor, Func<string, SequenceStepDefinition> build, SequenceInsertBranchPath branchPath = SequenceInsertBranchPath.None)
    {
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is not { } sequence) return false;
        if (BranchPathMissing(anchor, branchPath)) return false;
        if (anchor is not { Action: not SequenceStepAction.Complete and not SequenceStepAction.None } && ReportBranchNeedsAnchor(sequence)) return false;
        SequenceStepDefinition step = build($"step-{NextStepOrdinal(sequence)}");
        if (!AcceptNewSteps(sequence, InsertionIndex(sequence, anchor), [step])) return false;
        step.NameMode = SequenceStepNameMode.Auto;
        SequenceEditResult? result = null;
        if (!RunCommitted(() => result = anchor is { Action: not SequenceStepAction.Complete and not SequenceStepAction.None }
            ? InsertAfterId(sequence, anchor.Id, step, branchPath)
            : _editor.InsertBeforeTerminal(sequence, step))) return false;
        ApplyStructuralResult(result!, step.Id);
        ReportStepAdded(result!);
        return result!.IsAccepted;
    }

    internal bool InsertTowerRedAtVerdictBranch(SequenceStepEditorItem branch, Func<string, SequenceStepDefinition> turnOn,
        Func<string, SequenceStepDefinition> turnOff)
    {
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is not { } sequence) return false;
        var ordinal = NextStepOrdinal(sequence);
        var on = turnOn($"step-{ordinal}");
        do { ordinal++; } while (sequence.Steps.Any(step => step.Id == $"step-{ordinal}"));
        var off = turnOff($"step-{ordinal}");
        if (!AcceptNewSteps(sequence, InsertionIndex(sequence, branch), [on, off])) return false;
        on.NameMode = off.NameMode = SequenceStepNameMode.Auto;
        SequenceEditResult? result = null;
        if (!RunCommitted(() =>
        {
            result = InsertAfterId(sequence, branch.Id, off, SequenceInsertBranchPath.Ok);
            if (result.IsAccepted) result = InsertAfterId(sequence, branch.Id, on, SequenceInsertBranchPath.Ng);
        })) return false;
        ApplyStructuralResult(result!, on.Id);
        ReportStepAdded(result!);
        return result!.IsAccepted;
    }

    // 로봇 동작처럼 여러 스텝을 앵커 뒤에 한 번에 넣는다(편집 1건). 분기 앵커 거절 · 알림은 InsertStepAt과 같다.
    internal bool InsertStepsAt(SequenceStepEditorItem? anchor, Func<int, IReadOnlyList<SequenceStepDefinition>> build,
        SequenceInsertBranchPath branchPath = SequenceInsertBranchPath.None)
    {
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is not { } sequence) return false;
        if (BranchPathMissing(anchor, branchPath)) return false;
        if (anchor is not { Action: not SequenceStepAction.Complete and not SequenceStepAction.None } && ReportBranchNeedsAnchor(sequence)) return false;
        var steps = build(NextStepOrdinal(sequence));
        if (steps.Count == 0 || !AcceptNewSteps(sequence, InsertionIndex(sequence, anchor), steps)) return false;
        foreach (var added in steps) added.NameMode = SequenceStepNameMode.Auto;
        SequenceEditResult? result = null;
        if (!RunCommitted(() =>
        {
            result = anchor is { Action: not SequenceStepAction.Complete and not SequenceStepAction.None }
                ? InsertAfterId(sequence, anchor.Id, steps[0], branchPath)
                : _editor.InsertBeforeTerminal(sequence, steps[0]);
            for (int index = 1; result.IsAccepted && index < steps.Count; index++)
                result = InsertAfterId(sequence, steps[index - 1].Id, steps[index], SequenceInsertBranchPath.None);
        })) return false;
        ApplyStructuralResult(result!, steps[^1].Id);
        ReportStepAdded(result!);
        return result!.IsAccepted;
    }

    // spec5:360 "맨 앞(#01 앞)": 새 스텝 묶음을 목록 맨 앞에 넣는다(편집 1건). 새 마지막 스텝의 next는 옛 첫 스텝이고, 첫 새 스텝을 고른다. 거절 · 알림은 InsertStepsAt과 같다.
    internal bool InsertStepsAtFront(Func<int, IReadOnlyList<SequenceStepDefinition>> build)
    {
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is not { } sequence) return false;
        var steps = build(NextStepOrdinal(sequence));
        if (steps.Count == 0 || !AcceptNewSteps(sequence, 0, steps)) return false;
        foreach (var added in steps) added.NameMode = SequenceStepNameMode.Auto;
        SequenceEditResult? result = null;
        if (!RunCommitted(() =>
        {
            result = _editor.InsertAtFront(sequence, steps[0]);
            for (int index = 1; result.IsAccepted && index < steps.Count; index++)
                result = InsertAfterId(sequence, steps[index - 1].Id, steps[index], SequenceInsertBranchPath.None);
        })) return false;
        ApplyStructuralResult(result!, steps[0].Id);
        ReportStepAdded(result!);
        return result!.IsAccepted;
    }

    // 한 줄 공정은 기존 삽입, 분기 · 판정 실패 연결이 있는 공정은 연결을 보존하는 삽입(spec5 7.3 추가 위치).
    private static int InsertionIndex(SequenceDefinition sequence, SequenceStepEditorItem? anchor) =>
        anchor is { Action: not SequenceStepAction.Complete and not SequenceStepAction.None }
            ? sequence.Steps.FindIndex(step => step.Id == anchor.Id) + 1
            : Math.Max(0, sequence.Steps.Count - 1);

    private bool AcceptNewSteps(SequenceDefinition sequence, int index, IReadOnlyList<SequenceStepDefinition> added)
    {
        var error = SequenceDraftInsertion.NewStepError(sequence, index, added);
        if (error is null) return true;
        StructuralEditStatus = error;
        return false;
    }

    private SequenceEditResult InsertAfterId(SequenceDefinition sequence, string afterId, SequenceStepDefinition step, SequenceInsertBranchPath branchPath) =>
        SequenceDefinitionEditor.IsStrictLinear(sequence)
            ? _editor.InsertAfter(sequence, afterId, step)
            : _editor.InsertAfterKeepingLinks(sequence, afterId, step, branchPath);

    // spec5 7.3 · 880: 분기 앵커는 OK · NG 경로가 필수이고, 분기가 아닌 앵커 · 앵커 없음에는 경로를 줄 수 없다. 거절하면 아무것도 넣지 않고 안내한다(true = 안내함).
    private bool BranchPathMissing(SequenceStepEditorItem? anchor, SequenceInsertBranchPath branchPath)
    {
        bool isBranch = anchor?.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange;
        if (isBranch && branchPath != SequenceInsertBranchPath.None) return false;
        if (!isBranch && branchPath == SequenceInsertBranchPath.None) return false;
        StructuralEditStatus = isBranch
            ? OpenVisionLanguageService.T("Seq.Insert.BranchPathRequired", "OK 또는 NG 경로를 명시하세요.", "Specify the OK or NG path.")
            : anchor is null
                ? OpenVisionLanguageService.T("Seq.Insert.PathBeforeFirst", "첫 스텝 앞에 존재하지 않는 연결을 지정할 수 없습니다.", "A connection that does not exist cannot be specified before the first step.")
                : OpenVisionLanguageService.T("Seq.Insert.PathOnPlainStep", "일반 스텝에 분기 경로를 지정할 수 없습니다.", "A branch path cannot be specified on a regular step.");
        return true;
    }

    // 앵커가 없을 때 판정 분기가 있으면 어디에 넣을지 알 수 없어 아무것도 넣지 않고 안내한다(true = 안내함).
    // 스텝 종류 목록(884)은 "분기 공정은 추가 위치에서…", 팝업 삽입(880)은 "삽입할 스텝을 먼저 선택하세요…"로 안내한다.
    private bool ReportBranchNeedsAnchor(SequenceDefinition sequence, bool fromCatalog = false)
    {
        if (!sequence.Steps.Any(step => step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)) return false;
        StructuralEditStatus = fromCatalog
            ? OpenVisionLanguageService.T("Seq.Robot.BranchNeedsAnchor", "분기 공정은 추가 위치에서 OK 또는 NG 경로의 스텝을 선택하세요.", "In a sequence with a branch, choose a step on the OK or NG path as the insert position.")
            : OpenVisionLanguageService.T("Seq.Insert.AnchorRequired", "삽입할 스텝을 먼저 선택하세요. 분기 경로를 임의로 정하지 않습니다.", "Select the step to insert after first. The branch path is not chosen for you.");
        return true;
    }

    // 성공은 "스텝 연결됨 · 자동 실행 없음", 거절은 "요청을 적용하지 않았습니다: 〈사유〉".
    private void ReportStepAdded(SequenceEditResult result) =>
        StructuralEditStatus = result.IsAccepted
            ? OpenVisionLanguageService.T("Seq.StepAddedLinked", "스텝 연결됨 · 자동 실행 없음", "Step linked · not run automatically")
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.StepAddRejected", "요청을 적용하지 않았습니다: {0}", "Request not applied: {0}"), result.Message);

    private void RefreshWorkpieceStepAuthoring(bool refreshTargets = false)
    {
        if (refreshTargets)
        {
            if (!WorkpieceStepTargets.Any(target => target.Id == _workpieceStepTargetId)) _workpieceStepTargetId = string.Empty;
            if (!WorkpieceStepTemplates.Any(template => template.Id == _workpieceStepTemplateId)) _workpieceStepTemplateId = string.Empty;
            OnPropertyChanged(nameof(WorkpieceStepTargets));
        }
        OnPropertyChanged(nameof(WorkpieceStepTemplates));
        OnPropertyChanged(nameof(WorkpieceStepTargetId));
        OnPropertyChanged(nameof(WorkpieceStepTemplateId));
        OnPropertyChanged(nameof(WorkpieceStepTarget));
        OnPropertyChanged(nameof(WorkpieceStepPreview));
        OnPropertyChanged(nameof(WorkpieceStepPreviewTimeout));
        OnPropertyChanged(nameof(WorkpieceStepHint));
        _addWorkpieceStepCommand.RaiseCanExecuteChanged();
    }

    private void RefreshTransferStepAuthoring(bool refreshTargets = false)
    {
        if (refreshTargets)
        {
            string ownerId = UnitStepTarget?.Id ?? string.Empty;
            if (_transferStepOwnerId != ownerId) { _transferStepTargetId = string.Empty; _transferStepDestinationId = string.Empty; }
            _transferStepOwnerId = ownerId;
            if (!TransferStepTargets.Any(target => target.Id == _transferStepTargetId)) _transferStepTargetId = string.Empty;
            if (!TransferStepDestinations.Any(target => target.Id == _transferStepDestinationId)) _transferStepDestinationId = string.Empty;
            OnPropertyChanged(nameof(TransferStepTargets));
            OnPropertyChanged(nameof(TransferStepDestinations));
        }
        OnPropertyChanged(nameof(TransferStepTargetId));
        OnPropertyChanged(nameof(TransferStepDestinationId));
        OnPropertyChanged(nameof(TransferStepTarget));
        OnPropertyChanged(nameof(TransferStepDestination));
        OnPropertyChanged(nameof(TransferStepPreview));
        OnPropertyChanged(nameof(TransferStepPreviewValue));
        OnPropertyChanged(nameof(TransferStepPreviewTimeout));
        OnPropertyChanged(nameof(TransferStepHint));
        _addTransferStepCommand.RaiseCanExecuteChanged();
    }

    private void RefreshUnitStepAuthoring(bool refreshTargets = false)
    {
        if (refreshTargets)
        {
            string targetId = UnitStepTarget?.Id ?? string.Empty;
            if (_unitStepTargetId != targetId || !UnitStepTemplates.Any(template => template.Id == _unitStepTemplateId)) _unitStepTemplateId = string.Empty;
            _unitStepTargetId = targetId;
        }
        OnPropertyChanged(nameof(UnitStepTarget));
        OnPropertyChanged(nameof(RobotStepKinds));
        OnPropertyChanged(nameof(UnitStepTargetText));
        OnPropertyChanged(nameof(UnitStepTemplates));
        OnPropertyChanged(nameof(UnitStepTemplateId));
        OnPropertyChanged(nameof(UnitStepPreview));
        OnPropertyChanged(nameof(UnitStepPreviewValue));
        OnPropertyChanged(nameof(UnitStepPreviewTimeout));
        OnPropertyChanged(nameof(UnitStepHint));
        _addUnitStepCommand.RaiseCanExecuteChanged();
    }

    private void RefreshSubsequenceStepAuthoring(bool refreshTargets = false)
    {
        if (refreshTargets)
        {
            if (!SubsequenceStepTargets.Any(target => target.Id == _subsequenceStepTargetId)) _subsequenceStepTargetId = string.Empty;
            OnPropertyChanged(nameof(SubsequenceStepTargets));
        }
        OnPropertyChanged(nameof(SubsequenceStepTargetId));
        OnPropertyChanged(nameof(SubsequenceStepTarget));
        OnPropertyChanged(nameof(SubsequenceStepPreview));
        OnPropertyChanged(nameof(SubsequenceStepPreviewTimeout));
        OnPropertyChanged(nameof(SubsequenceStepHint));
        _addSubsequenceStepCommand.RaiseCanExecuteChanged();
    }

    private void RefreshSignalStepAuthoring(bool refreshTargets = false)
    {
        if (refreshTargets)
        {
            if (!SignalStepTargets.Any(target => target.Id == _signalStepTargetId)) _signalStepTargetId = string.Empty;
            if (!SignalStepTemplates.Any(template => template.Id == _signalStepTemplateId)) _signalStepTemplateId = string.Empty;
            OnPropertyChanged(nameof(SignalStepTargets));
        }
        OnPropertyChanged(nameof(SignalStepTemplates));
        OnPropertyChanged(nameof(SignalStepTargetId));
        OnPropertyChanged(nameof(SignalStepTemplateId));
        OnPropertyChanged(nameof(SignalStepTarget));
        OnPropertyChanged(nameof(SignalStepTargetKindText));
        OnPropertyChanged(nameof(SignalStepPreview));
        OnPropertyChanged(nameof(SignalStepPreviewValue));
        OnPropertyChanged(nameof(SignalStepPreviewTimeout));
        OnPropertyChanged(nameof(SignalStepHint));
        OnPropertyChanged(nameof(HasSignalAnalogRange));
        OnPropertyChanged(nameof(HasSignalAnalogBranch));
        OnPropertyChanged(nameof(SignalBranchDestinations));
        RefreshSignalDraftValidation();
    }

    private void RefreshSignalDraftValidation()
    {
        OnPropertyChanged(nameof(SignalStepError));
        OnPropertyChanged(nameof(SignalStepPreviewValue));
        _addSignalStepCommand.RaiseCanExecuteChanged();
    }

    internal void ClearSignalAnalogDraft()
    {
        SignalMinimum = string.Empty;
        SignalMaximum = string.Empty;
        SignalInRangeStepId = null;
        SignalOutsideRangeStepId = null;
    }

    private void RefreshCameraStepAuthoring(bool refreshTargets = false)
    {
        if (refreshTargets)
        {
            if (!CameraStepTargets.Any(target => target.Id == _cameraStepTargetId)) _cameraStepTargetId = string.Empty;
            OnPropertyChanged(nameof(CameraStepTargets));
        }
        OnPropertyChanged(nameof(CameraStepTargetId));
        OnPropertyChanged(nameof(CameraStepTarget));
        OnPropertyChanged(nameof(CameraStepPreview));
        OnPropertyChanged(nameof(CameraStepHint));
        OnPropertyChanged(nameof(CameraStepPreviewRecipe));
        OnPropertyChanged(nameof(CameraStepPreviewTimeout));
        _addCameraStepCommand.RaiseCanExecuteChanged();
    }

    private void RefreshAxisStepAuthoring(bool refreshTargets = false)
    {
        if (refreshTargets)
        {
            if (!AxisStepTargets.Any(target => target.Id == _axisStepTargetId)) _axisStepTargetId = string.Empty;
            OnPropertyChanged(nameof(AxisStepTargets));
        }
        OnPropertyChanged(nameof(AxisStepTargetId));
        OnPropertyChanged(nameof(AxisStepTemplateId));
        OnPropertyChanged(nameof(AxisStepTarget));
        OnPropertyChanged(nameof(AxisStepPreview));
        OnPropertyChanged(nameof(AxisStepPreviewValue));
        OnPropertyChanged(nameof(AxisStepPreviewTimeout));
        _addAxisStepCommand.RaiseCanExecuteChanged();
    }

    private void DeletePickedSteps()
    {
        // 다중 삭제 취소에는 미적용 초안도 남겨야 한다. 초안은 먼저 별도 요청으로 해결한다.
        if (BlockIfEditLocked() || !_deletePickedStepsCommand.CanExecute(null) || SelectedSequence is not { } sequence) return;
        if (HasPendingStepDraft)
        {
            StructuralEditStatus = OpenVisionLanguageService.T("Seq.MultiDeletePendingDraft");
            return;
        }

        var sourceProject = _project;
        long revision = DraftRevision;
        var store = new ProjectDocumentStore();
        string source = store.Serialize(sourceProject);
        var candidate = store.Load(source);
        var graph = candidate.Sequences.Single(item => item.Id == sequence.Id);
        var pickedOrder = _multiSelectedIds.ToArray();
        var picked = pickedOrder.ToHashSet(StringComparer.Ordinal);
        var deleting = Steps.Where(step => picked.Contains(step.Id)).Reverse().ToArray();
        var survivors = sequence.Steps.Where(step => !picked.Contains(step.Id)).ToArray();
        int incoming = survivors.Count(step => step.NextStepId is { } next && picked.Contains(next));
        var errorReferrers = survivors.Where(step =>
            step.ErrorStepId is { } error && picked.Contains(error) ||
            step.FailureStepId is { } failure && picked.Contains(failure)).Select(step => step.Name).ToArray();
        bool stopsFeed = FeedStepRule.RemovesLastFeed(sequence, picked);
        bool mustConfirm = stopsFeed || errorReferrers.Length > 0 || deleting.Any(step =>
            SequenceDefinitionEditor.CollectDeleteReferences(sequence, step.Id).NeedsConfirmation || HasStepDeleteDependency(sequence, step));

        foreach (var step in deleting)
        {
            var result = _editor.Delete(graph, step.Id);
            if (!result.IsAccepted) { StructuralEditStatus = result.Message; return; }
        }
        if (SequenceDraftInsertion.IntroducedError(sourceProject, candidate) is { } validationError)
        {
            StructuralEditStatus = validationError;
            return;
        }

        if (mustConfirm && ConfirmStepDelete?.Invoke(new StepDeletePrompt(string.Empty, incoming, errorReferrers, deleting.Length, stopsFeed)) != true)
            return;
        if (!ReferenceEquals(sourceProject, _project) || !ReferenceEquals(sequence, SelectedSequence) ||
            revision != DraftRevision || !pickedOrder.SequenceEqual(_multiSelectedIds) ||
            !_deletePickedStepsCommand.CanExecute(null) || source != store.Serialize(_project))
        {
            StructuralEditStatus = OpenVisionLanguageService.T("Seq.Draft.Stale");
            return;
        }

        var selectedId = SelectedStep?.Id;
        if (selectedId is not null && picked.Contains(selectedId))
            selectedId = Steps.Skip(SelectedStep!.Order).FirstOrDefault(step => !picked.Contains(step.Id))?.Id ?? survivors.LastOrDefault()?.Id;
        bool hadKeptEdits = GenerationState == SequenceGenerationState.OnKeepsEdits;
        using (EditHistory?.BeginEdit(OpenVisionLanguageService.T("R24.DeleteStep")))
        {
            if (!RunCommitted(() => sequence.Steps = graph.Steps)) return;
        }
        ApplyStepDeletionResult(new SequenceEditResult(true, SequenceEditErrorCode.None, Format("Seq.MultiDeleted", deleting.Length)), selectedId, hadKeptEdits);
    }

    private void DeleteSelectedStep()
    {
        if (BlockIfEditLocked()) return;
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is null || SelectedStep is null)
        {
            return;
        }

        string stepId = SelectedStep.Id;
        SequenceDeleteReferences references = SequenceDefinitionEditor.CollectDeleteReferences(SelectedSequence, stepId);
        // 사용자 결정 2026-12-05: 마지막 제품 투입 스텝은 참조가 없어도 확인을 거친다(지우면 실행해도 제품이 들어오지 않는다).
        bool stopsFeed = FeedStepRule.RemovesLastFeed(SelectedSequence, [stepId]);
        if (ConfirmStepDelete is { } confirm && (stopsFeed || references.NeedsConfirmation || HasStepDeleteDependency(SelectedSequence, SelectedStep)))
        {
            string[] errorReferrers = SelectedSequence.Steps
                .Where(step => step.Id != stepId && (step.ErrorStepId == stepId || step.FailureStepId == stepId))
                .Select(step => step.Name)
                .ToArray();
            if (!confirm(new StepDeletePrompt(SelectedStep.Name, references.NextLinks, errorReferrers, StopsFeed: stopsFeed))) return;
        }

        // 다중 삭제와 같은 규칙: 지운 행 자리에 올라올 다음 스텝, 없으면 앞 스텝을 고른다. 선택이 첫 스텝으로 돌아가면
        // 연속 삭제가 화면에 보이지 않는 스텝을 지운다. 초안 해결 · 확인 창 뒤에 목록이 다시 만들어졌을 수 있어 ID로 다시 찾는다.
        var ordered = Steps.ToList();
        int index = ordered.FindIndex(step => step.Id == stepId);
        string? nextSelectedId = index < 0 ? null
            : ordered.ElementAtOrDefault(index + 1)?.Id ?? ordered.ElementAtOrDefault(index - 1)?.Id;
        bool hadKeptEdits = GenerationState == SequenceGenerationState.OnKeepsEdits;
        SequenceDefinition sequence = SelectedSequence;
        SequenceEditResult? result = null;
        void Delete() => result = _editor.Delete(sequence, stepId);
        if (!RunCommitted(Delete)) return;
        ApplyStepDeletionResult(result!, nextSelectedId, hadKeptEdits);
    }

    private void ApplyStepDeletionResult(SequenceEditResult result, string? selectedId, bool hadKeptEdits)
    {
        ApplyStructuralResult(result, selectedId);
        if (!result.IsAccepted) return;
        RaiseGenerationStateChanged();
        if (hadKeptEdits && SequenceUnit?.SequenceGeneration is { Enabled: true, Baseline.Count: > 0 } generation
            && SelectedSequence is { } sequence && JsonSerializer.Serialize(sequence.Steps) == JsonSerializer.Serialize(generation.Baseline))
            StepValueHintApplied?.Invoke(OpenVisionLanguageService.T("SequenceGeneration.RestoredBaseline"));
    }

    // R54 A3-20: 삭제 대상이 가장 가까운 선행 이동·촬영이거나 뒤에 판정 분기가 있는 검사인지 확인한다.
    private static bool HasStepDeleteDependency(SequenceDefinition sequence, SequenceStepEditorItem selected)
    {
        int index = sequence.Steps.FindIndex(step => step.Id == selected.Id);
        if (index < 0) return false;
        if (selected.Action == SequenceStepAction.WaitVisionResult)
            return sequence.Steps.Skip(index + 1).Any(step => step.Action == SequenceStepAction.BranchInspection);

        var dependentAction = selected.Action switch
        {
            SequenceStepAction.MoveAxis => SequenceStepAction.WaitAxisDone,
            SequenceStepAction.TriggerCamera => SequenceStepAction.WaitVisionResult,
            _ => SequenceStepAction.None
        };
        if (dependentAction == SequenceStepAction.None || string.IsNullOrWhiteSpace(selected.TargetId)) return false;

        foreach (var step in sequence.Steps.Skip(index + 1))
        {
            if (!string.Equals(step.TargetId, selected.TargetId, StringComparison.Ordinal)) continue;
            if (step.Action == dependentAction) return true;
            if (step.Action == selected.Action) return false;
        }
        return false;
    }

    // 선형이면 전과 같고, 오류·실패 연결이 있는 비선형 정의에서는 종료·분기 스텝만 막는다(core Delete가 연결을 잇고 비운다).
    private bool CanDeleteSelectedStep() =>
        !_disposed && IsEditable && !IsStepTestBusy && SelectedSequence is not null && SelectedStep is { } step
        && (SequenceDefinitionEditor.IsStrictLinear(SelectedSequence)
            || step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None or SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange));

    // 새 id는 AddStep과 같은 step-N 규칙(NextStepOrdinal)을 쓴다. 복제본은 선택 스텝 바로 뒤에 들어가고 복제 뒤 선택된다.
    private void DuplicateSelectedStep()
    {
        if (BlockIfEditLocked()) return;
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is null || SelectedStep is null)
        {
            return;
        }

        SequenceStepDefinition copy = SelectedStep.CopyDefinition();
        string sourceId = SelectedStep.Id;
        copy.Id = $"step-{NextStepOrdinal(SelectedSequence)}";
        copy.NextStepId = null;
        copy.Name = NextCopyName(SelectedSequence, copy.Name);
        SequenceDefinition sequence = SelectedSequence;
        SequenceEditResult? result = null;
        if (!RunCommitted(() => result = _editor.InsertAfter(sequence, sourceId, copy))) return;
        ApplyStructuralResult(result!, copy.Id);
    }

    // spec5:1024 R5A3: 카드·목록 우클릭 [복제]. 다중 선택이 있으면 그 스텝 전체, 없으면 우클릭한 스텝(없으면 현재 스텝). 메모리 복사본(_copiedSteps)은 건드리지 않는다.
    private SequenceStepEditorItem? ResolveDuplicateAnchor(object? clicked)
    {
        if (HasMultiSelection) return Steps.FirstOrDefault(step => step.Id == _multiSelectedIds[^1]);
        var step = clicked switch { SequenceTaskGroupViewModel group => group.FirstStep, SequenceStepEditorItem item => item, _ => SelectedStep };
        return step is not null && Steps.Contains(step) ? step : null;
    }

    /// <summary>[복제] 메뉴 활성 조건: 마지막으로 고른 스텝이 판정 분기가 아니고 구조 편집이 가능하며 편집 잠금이 아닐 때.</summary>
    public bool CanDuplicateSteps(object? clicked)
    {
        var anchor = ResolveDuplicateAnchor(clicked);
        return anchor is not null && CanChangeStructure() && _isEditLocked?.Invoke() != true
            && anchor.Action is not (SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange or SequenceStepAction.Complete or SequenceStepAction.None);
    }

    public void DuplicateSteps(object? clicked)
    {
        if (BlockIfEditLocked()) return;
        if (!CanDuplicateSteps(clicked) || !ResolvePendingStepDraft() || SelectedSequence is null) return;
        if (ResolveDuplicateAnchor(clicked) is not { } anchor) return;
        var sources = HasMultiSelection ? Steps.Where(step => _multiSelectedIds.Contains(step.Id)).ToList() : [anchor];
        string anchorId = anchor.Id;
        string? firstId = null;
        SequenceEditResult? last = null, failed = null;
        int inserted = 0;
        SequenceDefinition sequence = SelectedSequence;
        // 여러 스텝을 한 번에 복제해도 실행 취소 한 건이다.
        if (!RunCommitted(() =>
        {
            foreach (var source in sources)
            {
                SequenceStepDefinition copy = source.CopyDefinition();
                copy.Id = $"step-{NextStepOrdinal(sequence)}";
                copy.NextStepId = null;
                copy.Name = NextCopyName(sequence, copy.Name);
                SequenceEditResult result = _editor.InsertAfter(sequence, anchorId, copy);
                if (!result.IsAccepted) { failed = result; break; }
                firstId ??= copy.Id;
                anchorId = copy.Id;
                last = result;
                inserted++;
            }
        })) return;

        if (last is not null) ApplyStructuralResult(last, firstId);
        StructuralEditStatus = failed?.Message ?? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5A3.Duplicated", "스텝 {0}개를 복제했습니다", "Duplicated {0} step(s)"), inserted);
    }

    // spec5:1018 이름 규칙: 끝의 " 복사"·" 복사 N"을 뗀 뒤 " 복사", " 복사 2"… 중 유닛 안에서 겹치지 않는 첫 이름. 60자 안에서 앞을 자른다.
    internal static string NextCopyName(SequenceDefinition sequence, string name)
    {
        string suffix = " " +OpenVisionLanguageService.T("Seq.StepCopySuffix", "복사", "copy");
        string baseName = System.Text.RegularExpressions.Regex.Replace(name, "(" + System.Text.RegularExpressions.Regex.Escape(suffix) + @")(\s\d+)?$", string.Empty);
        var used = sequence.Steps.Select(step => step.Name).ToHashSet(StringComparer.Ordinal);
        for (int n = 1; ; n++)
        {
            string tail = n == 1 ? suffix : $"{suffix} {n}";
            string candidate = (baseName.Length > 60 - tail.Length ? baseName[..(60 - tail.Length)] : baseName) + tail;
            if (!used.Contains(candidate)) return candidate;
        }
    }

    // spec5:1017: 원래 레시피 순서로 복사하고, 클립보드에도 같은 내용을 내보낸다.
    private void CopySelectedStep()
    {
        var source = _multiSelectedIds.Count > 0
            ? Steps.Where(step => _multiSelectedIds.Contains(step.Id)).ToList()
            : SelectedStep is null ? new List<SequenceStepEditorItem>() : new List<SequenceStepEditorItem> { SelectedStep };
        source.RemoveAll(step => step.Action is SequenceStepAction.Complete or SequenceStepAction.None);
        if (_disposed || source.Count == 0)
        {
            StructuralEditStatus = OpenVisionLanguageService.T("Seq.CopyNone", "복사할 스텝을 먼저 선택하세요.", "Select a step to copy first.");
            return;
        }

        _copiedSteps = source.Select(step => step.CopyDefinition()).ToList();
        _copiedProjectId = _project.Id;
        _copiedTerminalId = CycleEndStep()?.Id;
        WriteStepClipboardText?.Invoke(JsonSerializer.Serialize(new
        {
            format = "OpenVisionLab.MachineStudio.SequenceSteps",
            version = 1,
            pixeldockSteps = _copiedSteps
        }));
        StructuralEditStatus = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.CopyDone", "스텝 {0}개를 복사했습니다", "Copied {0} step(s)"), _copiedSteps.Count);
    }

    private void PasteStep()
    {
        if (!CanOpenSequenceDraft() || SelectedSequence is not { } sequence) return;
        if (_copiedSteps.Count == 0)
        {
            StructuralEditStatus = OpenVisionLanguageService.T("Seq.PasteNone");
            return;
        }
        if (_copiedProjectId != _project.Id)
        {
            StructuralEditStatus = OpenVisionLanguageService.T("Seq.PasteDifferentProject");
            return;
        }

        if (!SequenceClipboardPaste.TryCreate(_project, sequence, SelectedStep?.Id, _copiedSteps, _copiedTerminalId, DraftRevision,
                out var plan, out var status))
        {
            StructuralEditStatus = status;
            return;
        }
        TryApplySequenceDraft(plan!, OpenVisionLanguageService.T("Seq.StepPaste"), status);
    }

    /// <summary>이동 스텝의 "~n.nn s". 거리 = 목표 위치와 시작 위치의 차(시작 = 같은 축의 앞선 이동 스텝 목표, 없으면 축 홈 위치), 속도 = 축 MaxVelocity. 모르면 null.</summary>
    internal static string? EstimateMoveDurationText(IReadOnlyList<SequenceStepEditorItem> steps, SequenceStepEditorItem? step)
    {
        if (step is not { Action: SequenceStepAction.MoveAxis }) return null;
        int index = -1;
        for (int i = 0; i < steps.Count; i++) if (ReferenceEquals(steps[i], step)) { index = i; break; }
        if (index < 0) return null;
        var axis = step.AxisDefinitions.FirstOrDefault(candidate => candidate.Id == step.TargetId);
        if (axis is null || !(axis.MaxVelocity > 0)) return null;
        if (!double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double target)) return null;
        double start = axis.HomePosition;
        for (int i = index - 1; i >= 0; i--)
        {
            if (steps[i] is { Action: SequenceStepAction.MoveAxis } previous && previous.TargetId == step.TargetId)
            {
                if (!double.TryParse(previous.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out start)) return null;
                break;
            }
        }

        double seconds = Math.Abs(target - start) / axis.MaxVelocity;
        return double.IsFinite(seconds) ? "~" + seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s" : null;
    }

    public string? SelectedStepEstimateText => EstimateMoveDurationText(Steps, SelectedStep);

    private void MoveSelectedStep(int offset)
    {
        if (BlockIfEditLocked()) return;
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is null || SelectedStep is null)
        {
            return;
        }

        string selectedId = SelectedStep.Id;
        SequenceDefinition sequence = SelectedSequence;
        SequenceEditResult? result = null;
        if (!RunCommitted(() => result = _editor.Move(sequence, selectedId, offset))) return;
        ApplyStructuralResult(result!, selectedId);
    }

    /// <summary>끌어서 순서 바꾸기(F5-12)가 쓰는 이동 가능 여부. 위/아래 이동과 같은 조건이다: 종료 스텝과 마지막 자리(종료 스텝 뒤)는 대상이 아니다.</summary>
    public bool CanMoveStepTo(string stepId, int targetIndex)
    {
        var step = Steps.FirstOrDefault(item => string.Equals(item.Id, stepId, StringComparison.Ordinal));
        if (step is null || !CanChangeStructure() || step.Action == SequenceStepAction.Complete)
        {
            return false;
        }

        int index = Steps.IndexOf(step);
        return targetIndex != index && targetIndex >= 0 && targetIndex < Steps.Count - 1;
    }

    /// <summary>스텝을 targetIndex 위치로 옮긴다. 위/아래 이동과 같은 편집기 경로(_editor.Move)를 offset 한 번으로 쓰며, 이동한 스텝이 선택된다.</summary>
    public bool MoveStepTo(string stepId, int targetIndex)
    {
        if (!CanMoveStepTo(stepId, targetIndex) || IsStepTestBusy || !ResolvePendingStepDraft() || SelectedSequence is null)
        {
            return false;
        }

        // 초안 확정 뒤 Steps가 다시 만들어질 수 있어 인덱스를 다시 구한다.
        int index = Steps.ToList().FindIndex(item => string.Equals(item.Id, stepId, StringComparison.Ordinal));
        if (index < 0)
        {
            return false;
        }

        SequenceDefinition sequence = SelectedSequence;
        SequenceEditResult? result = null;
        if (!RunCommitted(() => result = _editor.Move(sequence, stepId, targetIndex - index))) return false;
        ApplyStructuralResult(result!, stepId);
        return result!.IsAccepted;
    }

    private void ApplyStructuralResult(SequenceEditResult result, string? selectedStepId)
    {
        StructuralEditStatus = result.Message;
        if (!result.IsAccepted)
        {
            return;
        }

        LoadSteps(selectedStepId);
        StructuralEditStatus = result.Message;
        DefinitionChanged?.Invoke(this, new SequenceEditorChangedEventArgs(true));
    }

    private bool CanChangeStructure() =>
        !_disposed
        && IsEditable
        && !IsStepTestBusy
        && SelectedSequence is not null
        && SequenceDefinitionEditor.IsStrictLinear(SelectedSequence);

    // 스텝 종류 창([스텝 추가] 탭 · 목록 [+ 추가])의 종류 줄과 작성 칸: 고른 스텝 뒤에 넣는다.
    // 분기 경로가 있는 시퀀스(검사 예제의 판정 NG 경로 등)도 고른 스텝이 분기 · 종료가 아니면 기존 연결을 유지한 채 넣는다(팝업 InsertStepAt과 같은 규칙).
    // 예전에는 선형 시퀀스만 허용해 검사 예제에서 종류 줄이 모두 꺼져 있었다(2026-12-05 사용자 지적). 분기 스텝 뒤는 OK · NG 경로를 골라야 하므로 팝업에서 넣는다.
    private bool CanInsertAtSelection()
    {
        if (CanChangeStructure()) return true;
        if (_disposed || !IsEditable || IsStepTestBusy || SelectedSequence is not { } sequence) return false;
        return SelectedStep is { Action: not (SequenceStepAction.Complete or SequenceStepAction.None or SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange) } anchor
            && sequence.Steps.Any(step => step.Id == anchor.Id);
    }

    private bool CanChangeCameraStructure()
    {
        if (_disposed || !IsEditable || IsStepTestBusy || SelectedSequence is not { } sequence) return false;
        if (SequenceDefinitionEditor.IsStrictLinear(sequence)) return true;
        if (sequence.Steps.Any(step => step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)) return false;

        // Required judgment failure can converge on the same next step. Ignore only that equal edge in the admission projection.
        var projected = new SequenceDefinition
        {
            Steps = sequence.Steps.Select((step, index) => new SequenceStepDefinition
            {
                Id = step.Id, Action = step.Action, NextStepId = step.NextStepId, ErrorStepId = step.ErrorStepId,
                FailureStepId = step.Action == SequenceStepAction.WaitVisionResult &&
                    step.FailureStepId == sequence.Steps.ElementAtOrDefault(index + 1)?.Id
                    ? null : step.FailureStepId
            }).ToList()
        };
        return SequenceDefinitionEditor.IsStrictLinear(projected);
    }

    private bool CanAddStep(object? parameter)
    {
        var template = parameter is null ? SelectedTemplate : parameter as SequenceStepTemplateDefinition;
        return template is not null && Templates.Contains(template) &&
            (template.Id == "trigger-camera" ? CanChangeCameraStructure() : CanInsertAtSelection());
    }

    private bool CanMoveSelectedStep(int offset)
    {
        if (!CanChangeStructure() || SelectedStep is null || SelectedStep.Action == SequenceStepAction.Complete)
        {
            return false;
        }

        int index = Steps.IndexOf(SelectedStep);
        int target = index + offset;
        return target >= 0 && target < Steps.Count - 1;
    }

    internal void ReloadUnitRepeatDraft()
    {
        UnitRepeatCount = (SequenceUnit?.RepeatCount ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(HasSequenceUnit));
        OnPropertyChanged(nameof(HasReceiveFromChoice));
        OnPropertyChanged(nameof(ReceiveFromOptions));
        OnPropertyChanged(nameof(SelectedReceiveFromUnitId));
        OnPropertyChanged(nameof(SequenceUnitNameText));
        ((RelayCommand)_applyUnitRepeatCommand).RaiseCanExecuteChanged();
    }

    private void ApplyUnitRepeat()
    {
        if (BlockIfEditLocked()) return;
        if (_disposed || !IsEditable || SequenceUnit is not { } unit) return;
        if (!int.TryParse(UnitRepeatCount, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int count) || count is < 1 or > 100)
        {
            StructuralEditStatus = OpenVisionLanguageService.T("Sequence.UnitRepeatError");
            return;
        }
        if (unit.RepeatCount == count) return;
        unit.RepeatCount = count;
        StructuralEditStatus = Format("Sequence.UnitRepeatApplied", unit.Name, count);
        Validate();
        DefinitionChanged?.Invoke(this, new SequenceEditorChangedEventArgs(false));
    }

    private void OnStepDefinitionChanged(object? sender, EventArgs args)
    {
        BulkStepEdit.InvalidateReview();
        if (!_isApplyingStepDraft && !HasPendingStepDraft) ReloadStepDraft();
        RefreshStepDraftState();
        RefreshStepSearch();
        ScheduleStepValueHintRefresh();
        Validate();
        DefinitionChanged?.Invoke(this, new SequenceEditorChangedEventArgs(false));
    }

    private bool IsInspectorRouteOption(SequenceStepEditorItem step, bool failure) =>
        SelectedStepDraft is { } draft && SequenceStepEditorItem.IsAuthoringRouteValid(draft.Action, failure, draft.Order, step.Order);

    private IReadOnlyList<KeyValuePair<string, string>> InspectorRouteOptions(string id, Func<SequenceStepEditorItem, bool> filter,
        string emptyLabel = "R24.Inspector.Unconfigured")
    {
        // 선택지는 순번과 이름으로 구분한다. 스텝 ID는 화면에 쓰지 않는다(2026-12-03 사용자 지시).
        var options = new List<KeyValuePair<string, string>> { new(string.Empty, OpenVisionLanguageService.T(emptyLabel)) };
        foreach (var step in Steps.Where(step => step.Id == id || filter(step)))
            options.Add(new(step.Id, $"{step.Order}. {step.DisplayName}"));
        if (id.Length > 0 && options.All(option => option.Key != id)) options.Add(new(id, id));
        return options;
    }

    private void DetachStepDraft(bool preserveRouteSelection = false)
    {
        if (!preserveRouteSelection) CancelRouteDestinationSelection();
        if (_selectedStepDraft is not null)
        {
            _selectedStepDraft.DefinitionChanged -= OnStepDraftChanged;
            _selectedStepDraft.PropertyChanged -= OnStepDraftInputErrorChanged;
        }
        _selectedStepDraft = null;
        _stepTeachingName = string.Empty;
        _stepTeachingTargetId = string.Empty;
        _teachingSearchText = string.Empty;
        _teachingPreviewName = string.Empty;
        _teachingPreviewTargetId = string.Empty;
        OnPropertyChanged(nameof(TeachingSearchText));
        RefreshTeachingPositions();
    }

    private void ReloadStepDraft(bool preserveRouteSelection = false)
    {
        CancelStepTrial();
        DetachStepDraft(preserveRouteSelection);
        _selectedStepDraft = SelectedStep?.CreateDraft();
        _stepDraftBase = SelectedStep?.DefinitionSnapshot ?? string.Empty;
        _stepTeachingName = SelectedStepDraft?.TeachingPositionName ?? string.Empty; // 값 · 축이 맞지 않으면 RefreshStepDraftState가 비운다.
        _stepTeachingTargetId = SelectedStepDraft?.TargetId ?? string.Empty;
        _stepTimeoutText = SelectedStepDraft is { } timeoutDraft ? FormatStepTimeout(timeoutDraft.TimeoutMs) : string.Empty;
        _stepEjectionDelayText = SelectedStepDraft?.EjectionDelayMilliseconds.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        if (_selectedStepDraft is not null)
        {
            _selectedStepDraft.DefinitionChanged += OnStepDraftChanged;
            _selectedStepDraft.PropertyChanged += OnStepDraftInputErrorChanged;
        }
        StepTestResult = null;
        _stepTestErrorText = string.Empty;
        OnPropertyChanged(nameof(SelectedStepDraft));
        OnPropertyChanged(nameof(StepTimeoutText));
        OnPropertyChanged(nameof(StepEjectionDelayText));
        OnPropertyChanged(nameof(IsStepDraftEditable));
        RefreshStepDraftState();
    }

    private void OnStepDraftInputErrorChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_isUpdatingDraftNumbers && args.PropertyName == nameof(SequenceStepEditorItem.InputErrorText)) RefreshStepDraftState();
        if (args.PropertyName == nameof(SequenceStepEditorItem.Action) && SelectedStepDraft is { } draft)
        {
            _stepTimeoutText = FormatStepTimeout(draft.TimeoutMs);
            OnPropertyChanged(nameof(StepTimeoutText));
        }
    }

    private void OnStepDraftChanged(object? sender, EventArgs args)
    {
        if (_disposed || !ReferenceEquals(sender, SelectedStepDraft)) return;
        if (TryParseStepTimeout(StepTimeoutText, out int timeout) && timeout != SelectedStepDraft!.TimeoutMs
            && SequenceStepEditorItem.IsAuthoringTimeoutValid(SelectedStepDraft.Action, timeout))
        {
            _stepTimeoutText = FormatStepTimeout(SelectedStepDraft.TimeoutMs);
            OnPropertyChanged(nameof(StepTimeoutText));
        }
        if (int.TryParse(StepEjectionDelayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay) && delay != SelectedStepDraft!.EjectionDelayMilliseconds)
        {
            _stepEjectionDelayText = SelectedStepDraft.EjectionDelayMilliseconds.ToString(CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(StepEjectionDelayText));
        }
        CancelStepTrial();
        StepTestResult = null;
        if (!_isUpdatingDraftNumbers) RefreshStepDraftState();
    }

    internal static string FormatStepTimeout(int milliseconds) => (milliseconds / 1000m).ToString("0.###", CultureInfo.InvariantCulture);

    internal static bool TryParseStepTimeout(string text, out int milliseconds)
    {
        milliseconds = 0;
        string input = text.Trim();
        int decimalPoint = input.IndexOf('.');
        if (decimalPoint >= 0 && input.Length > decimalPoint + 4 && input[(decimalPoint + 4)..].TrimEnd('0').Length != 0) return false;
        if (!decimal.TryParse(input, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal seconds) || seconds < int.MinValue / 1000m || seconds > int.MaxValue / 1000m) return false;
        decimal value = seconds * 1000m;
        if (value != decimal.Truncate(value)) return false;
        milliseconds = (int)value;
        return true;
    }

    private void UpdateDraftNumbers()
    {
        if (SelectedStepDraft is { } draft)
        {
            // Draft setters can raise both input-error and definition notifications.
            _isUpdatingDraftNumbers = true;
            try
            {
                if (TryParseStepTimeout(StepTimeoutText, out int timeout)) draft.TimeoutMs = timeout;
                if (int.TryParse(StepEjectionDelayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay)) draft.EjectionDelayMilliseconds = delay;
            }
            finally { _isUpdatingDraftNumbers = false; }
        }
        RefreshStepDraftState();
    }

    private void RefreshStepDraftState()
    {
        OnPropertyChanged(nameof(StepDraftTargets));
        SelectedStepDraft?.RefreshInspectorTargetSelection();
        OnPropertyChanged(nameof(HasStepTestStatus));
        OnPropertyChanged(nameof(SelectedStepEstimateText));
        OnPropertyChanged(nameof(CanChooseStepTemplate));
        OnPropertyChanged(nameof(StepInsertBlockedText));
        OnPropertyChanged(nameof(CanChooseCameraStepTemplate));
        bool parameterInvalid = false;
        string problem = string.Empty;
        string? field = null;
        if (SelectedStepDraft is { } draft && SelectedSequence is { } sequence)
        {
            if (SelectedStep?.DefinitionSnapshot != _stepDraftBase)
                problem = OpenVisionLanguageService.T("Sequence.StepDraftStale");
            else if (draft.HasInputError)
            {
                problem = draft.InputErrorText;
                field = draft.InputErrorField;
            }
            else if (draft.Name != SelectedStep?.Name &&
                (string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Length > SequenceStepNameBuilder.FullNameLimit))
            {
                field = nameof(SequenceStepEditorItem.Name);
                problem = OpenVisionLanguageService.T("Sequence.StepNameRange");
            }
            else if (StepTimeoutText != FormatStepTimeout(draft.TimeoutMs) && !TryParseStepTimeout(StepTimeoutText, out _))
            {
                field = nameof(SequenceStepEditorItem.TimeoutMs);
                problem = OpenVisionLanguageService.T("R24.Inspector.InvalidTimeout");
            }
            else if (!int.TryParse(StepEjectionDelayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay) || delay < 0)
            {
                field = nameof(SequenceStepEditorItem.EjectionDelayMilliseconds);
                problem = OpenVisionLanguageService.T("Sequence.EjectionFormat");
            }
            else
            {
                var errors = ValidateStepDraft(sequence, draft);
                draft.SetValidation(errors);
                parameterInvalid = draft.Action == SequenceStepAction.MoveAxis && errors.Any(error => error.Code == SequenceCompilationErrorCode.InvalidNumericParameter);
                if (errors.Length > 0) field = errors[0].Code switch
                {
                    SequenceCompilationErrorCode.InvalidTimeout => nameof(SequenceStepEditorItem.TimeoutMs),
                    SequenceCompilationErrorCode.InvalidNumericParameter or SequenceCompilationErrorCode.RecipeIdRequired
                        when !draft.HasAnalogRange => nameof(SequenceStepEditorItem.Parameter),
                    SequenceCompilationErrorCode.TargetIdRequired or SequenceCompilationErrorCode.UnknownAxis or
                    SequenceCompilationErrorCode.UnknownCamera or SequenceCompilationErrorCode.UnknownSignal or
                    SequenceCompilationErrorCode.InvalidSignalKind => nameof(SequenceStepEditorItem.TargetId),
                    SequenceCompilationErrorCode.FailureStepNotFound or SequenceCompilationErrorCode.FailureStepRequired => nameof(SequenceStepEditorItem.FailureStepId),
                    SequenceCompilationErrorCode.NextStepNotFound => nameof(SequenceStepEditorItem.NextStepId),
                    SequenceCompilationErrorCode.ErrorStepNotFound => nameof(SequenceStepEditorItem.ErrorStepId),
                    _ => null
                };
                if (errors.Length != 0) problem = OpenVisionLanguageService.T("Sequence.StepDraftInvalid") + " " + string.Join(" ", errors.Select(error => error.UserMessageKey is null ? error.Message : SequenceStepEditorItem.IssueText(error)));
            }
        }
        StepDraftErrorField = field;
        StepDraftErrorText = problem;
        IsStepParameterInvalid = parameterInvalid;
        if (_stepTeachingName.Length > 0)
        {
            var axis = SelectedStepDraft?.Action == SequenceStepAction.MoveAxis && SelectedStepDraft.TargetId == _stepTeachingTargetId
                ? _project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, SelectedStepDraft.TargetId, StringComparison.Ordinal)) : null;
            if (axis?.TeachingPositions?.TryGetValue(_stepTeachingName, out double position) != true
                || !double.TryParse(SelectedStepDraft?.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double parameter) || parameter != position)
                _stepTeachingName = string.Empty;
        }
        if (SelectedStepDraft is { } teachDraft && SelectedStep is { } authored && HaveTeachingInputsChanged(authored, teachDraft))
            teachDraft.TeachingPositionName = _stepTeachingName.Length > 0 ? _stepTeachingName : null;
        RefreshTeachingPositions();
        OnPropertyChanged(nameof(StepTeachingOptions));
        OnPropertyChanged(nameof(StepTeachingName));
        OnPropertyChanged(nameof(SelectedStepTeachingOption));
        OnPropertyChanged(nameof(StepAxisSettingsHint));
        OnPropertyChanged(nameof(IsStepAdditionalExpanded));
        OnPropertyChanged(nameof(StepAdditionalStatus));
        OnPropertyChanged(nameof(StepNextCaption));
        OnPropertyChanged(nameof(StepFailureCaption));
        OnPropertyChanged(nameof(StepLoopHintText));
        OnPropertyChanged(nameof(RouteDestinationSelectionText));
        OnPropertyChanged(nameof(StepAlarmOptions));
        OnPropertyChanged(nameof(StepAlarmOption));
        OnPropertyChanged(nameof(StepFailureOptions));
        OnPropertyChanged(nameof(StepFailureOption));
        OnPropertyChanged(nameof(StepTimeoutEquivalent));
        OnPropertyChanged(nameof(StepEjectionDelayEquivalent));
        OnPropertyChanged(nameof(StepTimeoutHint));
        OnPropertyChanged(nameof(HasStepTimeoutHint));
        OnPropertyChanged(nameof(StepTimeoutHintText));
        OnPropertyChanged(nameof(StepNextStepOptions));
        OnPropertyChanged(nameof(StepNextStepId));
        OnPropertyChanged(nameof(StepNextStepOption));
        OnPropertyChanged(nameof(StepTargetCaption));
        OnPropertyChanged(nameof(StepParameterLabel));
        OnPropertyChanged(nameof(StepParameterCaption));
        OnPropertyChanged(nameof(StepParameterUnitText));
        RefreshTablePendingStatus();
        OnPropertyChanged(nameof(HasPendingStepDraft));
        OnPropertyChanged(nameof(StepDraftStatusText));
        OnPropertyChanged(nameof(CanApplyStepDraft));
        RaiseStepValueHintChanged();
        OnPropertyChanged(nameof(IsStepTestSupported));
        OnPropertyChanged(nameof(StepTestStatusText));
        _applyStepDraftCommand.RaiseCanExecuteChanged();
        _useAutoNameCommand.RaiseCanExecuteChanged();
        _discardStepDraftCommand.RaiseCanExecuteChanged();
        _testSelectedStepCommand.RaiseCanExecuteChanged();
        _testStepRangeCommand.RaiseCanExecuteChanged();
    }

    private SequenceCompilationError[] ValidateStepDraft(SequenceDefinition sequence, SequenceStepEditorItem draft)
    {
        var candidate = JsonSerializer.Deserialize<SequenceDefinition>(JsonSerializer.Serialize(sequence))!;
        int index = candidate.Steps.FindIndex(step => step.Id == draft.Id);
        if (index >= 0) candidate.Steps[index] = draft.CopyDefinition();
        return CompileStepChanges(candidate).Where(error => error.StepId == draft.Id).ToArray();
    }

    internal IEnumerable<SequenceCompilationError> CompileStepChanges(SequenceDefinition candidate) =>
        new SequenceCompiler().Compile(candidate, _targetCatalog.BuildCompilationTargets(_project), SequenceUnit?.RepeatCount ?? 1).Errors;

    internal bool CanQuickEditStep(SequenceStepEditorItem step) => !_disposed && IsEditable && !IsStepTestBusy
        && StepQuickEditViewModel.SupportsAction(step.Action) && SelectedSequence is { } sequence && sequence.Id == step.SequenceId
        && _project.Sequences.Contains(sequence) && ReferenceEquals(_stepEditors.Find(step.Id), step);

    internal string QuickEditDraftError(SequenceStepEditorItem draft)
    {
        if (SelectedSequence is not { } sequence) return OpenVisionLanguageService.T("Sequence.StepDraftStale");
        if (draft.HasInputError) return draft.InputErrorText;
        var errors = ValidateStepDraft(sequence, draft);
        return errors.Length == 0 ? string.Empty
            : OpenVisionLanguageService.T("Sequence.StepDraftInvalid") + " " + string.Join(" ", errors.Select(error => error.UserMessageKey is null ? error.Message : SequenceStepEditorItem.IssueText(error)));
    }

    internal bool TryApplyQuickEditDraft(SequenceStepEditorItem step, string original, SequenceStepEditorItem draft)
    {
        bool applied = false;
        return RunCommitted(() =>
        {
            if (!CanQuickEditStep(step) || step.DefinitionSnapshot != original || QuickEditDraftError(draft).Length != 0) return;
            var value = draft.CopyDefinition();
            if (HaveTeachingInputsChanged(step, draft) && value.TeachingPositionName is { Length: > 0 } teachingName &&
                (draft.Action != SequenceStepAction.MoveAxis
                    || draft.AxisDefinitions.FirstOrDefault(axis => axis.Id == draft.TargetId)?.TeachingPositions?.TryGetValue(teachingName, out double position) != true
                    || !double.TryParse(draft.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double parameter)
                    || parameter != position))
                value.TeachingPositionName = null;
            step.ApplyDraft(value);
            applied = true;
        }) && applied;
    }

    private static bool HaveTeachingInputsChanged(SequenceStepEditorItem original, SequenceStepEditorItem draft) =>
        draft.Action != original.Action || draft.Action == SequenceStepAction.MoveAxis
            && (draft.TargetId != original.TargetId || draft.Parameter != original.Parameter);

    private static string FormatTeachingPosition(VirtualAxisDefinition axis, double position) => position.ToString("R", CultureInfo.CurrentCulture)
        + " " + AxisDisplay.Unit(axis);

    private void RefreshTeachingPositions()
    {
        var axis = TeachingAxis;
        string targetId = axis?.Id ?? string.Empty;
        if (_teachingPreviewTargetId != targetId)
        {
            _teachingPreviewTargetId = targetId;
            _teachingSearchText = string.Empty;
            _teachingPreviewName = string.Empty;
            OnPropertyChanged(nameof(TeachingSearchText));
        }
        string search = _teachingSearchText.Trim();
        var positions = (axis?.TeachingPositions ?? []).Where(position => !string.IsNullOrWhiteSpace(position.Key) && double.IsFinite(position.Value))
            .Select(position => new KeyValuePair<string, string>(position.Key, FormatTeachingPosition(axis!, position.Value)))
            .Where(position => search.Length == 0 || position.Key.Contains(search, StringComparison.OrdinalIgnoreCase) || position.Value.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!_teachingPositions.SequenceEqual(positions))
        {
            _teachingPreviewName = string.Empty;
            _teachingPositions = positions;
            OnPropertyChanged(nameof(TeachingPositions));
        }
        OnPropertyChanged(nameof(TeachingPreviewName));
        OnPropertyChanged(nameof(TeachingPreviewValue));
        OnPropertyChanged(nameof(TeachingPositionCountText));
        OnPropertyChanged(nameof(TeachingAxisText));
        _copyTeachingPreviewCommand.RaiseCanExecuteChanged();
    }

    private void CopyTeachingPreview()
    {
        string name = _teachingPreviewName;
        RefreshTeachingPositions();
        if (!CanCopyTeachingPreview || name != _teachingPreviewName) return;
        StepTeachingName = string.Empty;
        StepTeachingName = name;
    }

    // R5B0 · R5D5 · R5X4: 스텝 값 맞는 범위 힌트. 계산은 ICaptureFitCheck.HintsAsync(드라이런)라 프로젝트 복사본으로 백그라운드에서 돌린다.
    // 겹친 호출은 이전 것을 취소하고, 늦게 온 결과는 선택이 바뀌었으면 버린다. 힌트는 저장된 스텝 기준이고, 범위 밖 판정만 초안 칸 값으로 한다.
    internal Action<string>? StepValueHintApplied { get; set; }

    private RunStepValueHint? ActiveStepValueHint => _stepValueHint is { } hint && SelectedSequence?.Id == hint.SequenceId && SelectedStep?.Id == hint.StepId ? hint : null;
    internal static string FormatHintNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private bool TryGetStepValueHintCurrent(out double current) =>
        double.TryParse(SelectedStepDraft?.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out current) && double.IsFinite(current);

    public bool HasStepValueHint => ActiveStepValueHint is not null;
    public bool IsStepValueHintOutOfRange => ActiveStepValueHint is { } hint && TryGetStepValueHintCurrent(out double current) && (current < hint.Min || current > hint.Max);
    public bool CanApplyStepValueHint => !_disposed && IsStepDraftEditable && IsStepValueHintOutOfRange;
    internal static string FormatStepValueRange(RunStepValueHint hint) =>
        Format(hint.Unit == "s" ? "R5B0.RangeSeconds" : "R5B0.RangeMm", FormatHintNumber(hint.Min), FormatHintNumber(hint.Max));

    internal string StepValueHintCaptureName(SequenceDefinition sequence, RunStepValueHint hint)
    {
        string targetId = sequence.Steps.FirstOrDefault(step => step.Id == hint.CaptureStepId && step.Action == SequenceStepAction.TriggerCamera)?.TargetId ?? string.Empty;
        if (targetId.Length == 0) return string.Empty;
        return _project.Layouts.SelectMany(layout => layout.Components)
            .FirstOrDefault(component => component.Kind == LayoutComponentKind.Camera && component.BehaviorBindingId == targetId)?.Name ?? targetId;
    }
    public string StepValueHintText
    {
        get
        {
            if (ActiveStepValueHint is not { } hint) return string.Empty;
            string range = FormatStepValueRange(hint);
            // 카탈로그는 값 앞뒤 공백을 지우므로 구분 " · "은 코드에서 붙인다.
            return IsStepValueHintOutOfRange ? range + " · " + OpenVisionLanguageService.T("R5B0.OutOfRange") : range;
        }
    }
    public string StepValueHintButtonText => ActiveStepValueHint is { } hint ? FormatStepValueHintButton(hint) : string.Empty;

    internal static string FormatStepValueHintButton(RunStepValueHint hint) =>
        Format(hint.Unit == "s" ? "R5B0.ApplySeconds" : "R5B0.ApplyMm", FormatHintNumber(hint.Suggested));

    internal RunStepValueHint? CachedHintForStep(SequenceStepEditorItem step) =>
        ReferenceEquals(SelectedStep, step) ? ActiveStepValueHint : null;

    // R5Z52 · R5ZF4: 자동 생성 "검사 위치 이동" 값의 도출 근거 툴팁. 칸 값이 자동 생성이 지금 정하는 값과 0.06 mm 이상 다르면 근거 없이 옮긴 값 안내만 남긴다.
    public string StepValueSourceTip
    {
        get
        {
            if (SelectedSequence is not { UnitId: { Length: > 0 } unitId } || SelectedStep is not { } step
                || !step.Id.StartsWith("auto.", StringComparison.Ordinal) || !step.Id.EndsWith(".inspect-move", StringComparison.Ordinal)
                || !TryGetStepValueHintCurrent(out double current)) return string.Empty;
            UnitSequenceTargetSource? source;
            try { source = UnitSequenceGenerator.AxisTargetSource(_project, unitId, step.Id); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return string.Empty; }
            if (source is null) return string.Empty;
            if (Math.Abs(current - source.Value) > 0.06) return Format("R5ZF4.Moved", FormatHintNumber(source.Value));
            return OpenVisionLanguageService.T(source.Kind switch
            {
                UnitSequenceTargetSourceKind.FieldRange => "R5Z52.FieldRange",
                UnitSequenceTargetSourceKind.SensorStop => "R5Z52.SensorStop",
                UnitSequenceTargetSourceKind.FixedProduct => "R5Z52.FixedProduct",
                _ => "R5Z52.Default"
            });
        }
    }

    private void RaiseStepValueHintChanged()
    {
        OnPropertyChanged(nameof(StepValueSourceTip));
        OnPropertyChanged(nameof(HasStepValueHint));
        OnPropertyChanged(nameof(StepValueHintText));
        OnPropertyChanged(nameof(IsStepValueHintOutOfRange));
        OnPropertyChanged(nameof(CanApplyStepValueHint));
        OnPropertyChanged(nameof(StepValueHintButtonText));
        _applyStepValueHintCommand.RaiseCanExecuteChanged();
    }

    private void ScheduleStepValueHintRefresh() => _ = RefreshStepValueHintAsync();

    internal async Task RefreshStepValueHintAsync()
    {
        _stepValueHintCancellation?.Cancel();
        _stepValueHintCancellation = null;
        // 실행 중에는 계산하지 않고 마지막 힌트를 둔다(단추는 IsStepDraftEditable로 막힌다).
        if (_disposed || !IsEditable) return;
        var sequence = SelectedSequence;
        var step = SelectedStep;
        if (sequence is null || step is null || step.Action is not (SequenceStepAction.MoveAxis or SequenceStepAction.Delay)
            || !sequence.Steps.Any(item => item.Action == SequenceStepAction.TriggerCamera))
        {
            _stepValueHint = null;
            RaiseStepValueHintChanged();
            return;
        }
        using var cancellation = new CancellationTokenSource();
        _stepValueHintCancellation = cancellation;
        string sequenceId = sequence.Id, stepId = step.Id;
        RunStepValueHint? found = null;
        try
        {
            found = await ReadStepValueHintAsync(sequence, stepId, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
        finally { if (ReferenceEquals(_stepValueHintCancellation, cancellation)) _stepValueHintCancellation = null; }
        if (_disposed || cancellation.IsCancellationRequested || SelectedSequence?.Id != sequenceId || SelectedStep?.Id != stepId) return;
        _stepValueHint = found;
        RaiseStepValueHintChanged();
    }

    internal async Task<RunStepValueHint?> ReadStepValueHintAsync(SequenceDefinition sequence, string stepId, CancellationToken cancellation)
    {
        if (!sequence.Steps.Any(step => step.Action == SequenceStepAction.TriggerCamera)) return null;
        try
        {
            var store = new ProjectDocumentStore();
            var copy = store.Load(store.Serialize(_project));
            if (OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ICaptureFitCheck>() is not { } captureFit) return null;
            var hints = await Task.Run(() => captureFit.HintsAsync(copy, cancellation), cancellation);
            return hints.FirstOrDefault(hint => hint.SequenceId == sequence.Id && hint.StepId == stepId);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
        catch (Exception error) { Trace.TraceWarning("Step value hint failed: " + error.Message); return null; }
    }

    private void ApplyStepValueHint()
    {
        if (BlockIfEditLocked()) return;
        if (!CanApplyStepValueHint || ActiveStepValueHint is not { } hint || SelectedStepDraft is not { } draft || !TryGetStepValueHintCurrent(out double previous)) return;
        string suggested = FormatHintNumber(hint.Suggested);
        string original = draft.Parameter;
        draft.Parameter = suggested;
        if (!TryApplyStepDraft())
        {
            draft.Parameter = original; // 반영하지 못했으면 초안에 힌트 값이 남아 사용자가 쓰지 않은 값이 보이지 않게 되돌린다.
            return;
        }
        StepValueHintApplied?.Invoke(Format("R5X4.Notice", SelectedStep?.DisplayName ?? string.Empty, FormatHintNumber(previous), suggested, hint.Unit));
    }

    internal bool TryApplyStepDraft(bool preserveRouteSelection = false)
    {
        RefreshStepDraftState();
        if (!CanApplyStepDraft || SelectedStepDraft is not { } draft || SelectedStep is not { } step) return !HasPendingStepDraft;
        return RunCommitted(() =>
        {
            _isApplyingStepDraft = true;
            try { step.ApplyDraft(draft.CopyDefinition()); }
            finally { _isApplyingStepDraft = false; }
            ReloadStepDraft(preserveRouteSelection);
        });
    }

    // spec5 7.10 [자동 이름으로]: 초안의 이름을 자동 규칙으로 다시 만들고 편집 1건으로 반영한다.
    internal bool UseAutoName()
    {
        if (BlockIfEditLocked() || SelectedStepDraft is not { } draft) return false;
        draft.UseAutoName();
        return TryApplyStepDraft();
    }

    internal void DiscardStepDraft(bool preserveRouteSelection = false)
    {
        if (_disposed || !IsEditable || IsStepTestBusy) return;
        ReloadStepDraft(preserveRouteSelection);
    }

    /// <summary>실행이 시작돼 편집이 잠긴 뒤에도 남은 초안을 원값으로 되돌린다(DiscardStepDraft는 잠금 중 막힌다).</summary>
    internal void DropStepDraft()
    {
        if (!_disposed) ReloadStepDraft();
    }

    /// <summary>
    /// 시안 v24 V9-b 확인 대화상자의 "항목: 이전 → 초안" 줄. 이름 · 대상 · 타임아웃 · 값 · 다음 경로 중 바뀐 것만.
    /// 보이는 이름으로 쓴다(스텝 · 장치 ID는 쓰지 않는다).
    /// </summary>
    internal IReadOnlyList<string> PendingStepDraftChanges()
    {
        if (!HasPendingStepDraft || SelectedStepDraft is not { } draft || SelectedStep is not { } applied) return [];
        var lines = new List<string>();
        void Add(string labelKey, string before, string after)
        {
            if (string.Equals(before, after, StringComparison.Ordinal)) return;
            static string Show(string value) => value.Length == 0 ? "—" : value;
            lines.Add($"{OpenVisionLanguageService.T(labelKey)}: {Show(before)} → {Show(after)}");
        }
        Add("Sequence.Name", applied.Name, draft.Name);
        Add("Sequence.Target", applied.TargetDisplayName, draft.TargetDisplayName);
        Add("Sequence.StepTimeout", FormatStepTimeout(applied.TimeoutMs) + " s", StepTimeoutText + " s");
        Add("Sequence.WaitForHandoffAcknowledgement",
            OpenVisionLanguageService.T(applied.WaitForHandoffAcknowledgement ? "Sim.Conditions.On" : "Sim.Conditions.Off"),
            OpenVisionLanguageService.T(draft.WaitForHandoffAcknowledgement ? "Sim.Conditions.On" : "Sim.Conditions.Off"));
        Add("Sequence.Value", applied.Parameter, draft.Parameter);
        Add("Sequence.Next", applied.StepListNextText, draft.StepListNextText);
        return lines;
    }

    /// <summary>시안 v24 V9-b: 사용자가 시퀀스 · 스텝을 바꿔 고를 때 다른 곳(장비 배치 속성 열)의 적용하지 않은 변경도 먼저 확인한다. MainViewModel이 건다.</summary>
    internal Func<bool>? ResolveOtherPendingDrafts { get; set; }

    /// <remarks>
    /// 사용자의 고르기(시퀀스 · 스텝 · 개요 스텝)에서만 부른다. <see cref="ResolvePendingStepDraft"/>는 장비 속성 초안을 적용하는 도중
    /// (배치가 바뀌어 대상 목록을 다시 만들 때)에도 불리므로, 거기서 장비 초안을 다시 물으면 적용 중인 초안을 되묻게 된다.
    /// </remarks>
    private bool ResolvePendingDraftsForSelection(bool preserveRouteSelection = false) =>
        (_isResolvingStepDraft || ResolveOtherPendingDrafts?.Invoke() != false) && ResolvePendingStepDraft(preserveRouteSelection);

    internal bool ResolvePendingStepDraft(bool preserveRouteSelection = false)
    {
        if (!HasPendingStepDraft) return true;
        if (_isResolvingStepDraft || _disposed || !IsEditable || IsStepTestBusy) return false;
        _isResolvingStepDraft = true;
        try
        {
            switch (PendingStepDraftPrompt())
            {
                case PlacementDraftDecision.Apply: return TryApplyStepDraft(preserveRouteSelection);
                case PlacementDraftDecision.Discard: DiscardStepDraft(preserveRouteSelection); return true;
                default: return false;
            }
        }
        finally { _isResolvingStepDraft = false; }
    }

    /// <summary>하단 독 [선택 스텝 테스트]: 시안처럼 항상 눌리고, 고른 스텝이 없으면 안내만 띄운다.</summary>
    internal void TestSelectedStepFromDock()
    {
        if (_disposed || !IsEditable) return;
        if (SelectedStep is null) { StepValueHintApplied?.Invoke(Format("Seq.SelectStepFirst")); return; }
        if (TestSelectedStepCommand.CanExecute(null)) TestSelectedStepCommand.Execute(null);
    }

    internal async Task TestStepRangeAsync()
    {
        if (!CanStartRange || SelectedSequence is not { } sequence
            || OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<IRecipeDryRun>() is not { } runner) return;
        if (HasPendingStepDraft)
        {
            ShowStepRangeResult?.Invoke(OpenVisionLanguageService.T("Sequence.Range.Pending"));
            return;
        }
        var project = _project;
        long revision = DraftRevision;
        var selected = _multiSelectedIds.ToArray();
        var trial = SequenceRangeTrial.Prepare(project, sequence, selected, out var problem);
        if (trial is null)
        {
            ShowStepRangeResult?.Invoke(problem!);
            return;
        }

        bool Current() => !_disposed && IsEditable && !HasPendingStepDraft && ReferenceEquals(project, _project)
            && ReferenceEquals(sequence, SelectedSequence) && revision == DraftRevision && selected.SequenceEqual(_multiSelectedIds)
            && CanRunStepRange?.Invoke() == true;
        using var cancellation = new CancellationTokenSource();
        _stepTestCancellation = cancellation;
        IsStepTestBusy = true;
        try
        {
            if (ConfirmStepRange?.Invoke(trial.Review) != true || _disposed || cancellation.IsCancellationRequested) return;
            if (!Current())
            {
                ShowStepRangeResult?.Invoke(OpenVisionLanguageService.T("Sequence.Range.Changed"));
                return;
            }
            var result = await Task.Run(() => trial.RunAsync(runner, cancellation.Token), cancellation.Token);
            if (!_disposed && !cancellation.IsCancellationRequested && CanRunStepRange?.Invoke() == true)
                ShowStepRangeResult?.Invoke(Current() ? result : OpenVisionLanguageService.T("Sequence.Range.Changed"));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_stepTestCancellation, cancellation)) _stepTestCancellation = null;
            if (!_disposed) IsStepTestBusy = false;
        }
    }

    internal async Task TestSelectedStepAsync()
    {
        if (!CanTestSelectedStep || !ResolvePendingStepDraft() || SelectedSequence is null || SelectedStep is null) return;
        if (!CanTestSelectedStep) return;
        var project = new ProjectDocumentStore().Load(new ProjectDocumentStore().Serialize(_project));
        string sequenceId = SelectedSequence.Id, stepId = SelectedStep.Id, targetId = SelectedStep.TargetId;
        string? deviceId = project.Devices.FirstOrDefault(device => device.ChannelIds.Contains(targetId))?.Id;
        var layout = project.Simulation.ActiveLayoutId is { Length: > 0 } layoutId
            ? project.Layouts.FirstOrDefault(candidate => candidate.Id == layoutId)
            : project.Layouts.Count == 1 ? project.Layouts[0] : null;
        string componentId = layout?.Components.FirstOrDefault(component => component.BehaviorBindingId == targetId
            || (deviceId is not null && component.BehaviorBindingId == deviceId))?.Id ?? string.Empty;
        using var cancellation = new CancellationTokenSource();
        var trace = CanShowStepTrialScene?.Invoke() == true ? new StepTrialTrace() : null;
        _stepTrialSceneRequested = trace is not null;
        StepTrialSceneSnapshots = null;
        IProgress<SimulationSnapshot> started = new Progress<SimulationSnapshot>(snapshot =>
        {
            if (!ReferenceEquals(_stepTestCancellation, cancellation) || cancellation.IsCancellationRequested) return;
            IsStepTestRunning = true;
            if (trace is null || CanShowStepTrialScene?.Invoke() != true) return;
            var source = new SceneSnapshotStore();
            source.Publish(snapshot);
            StepTrialSceneSnapshots = source;
            SetProperty(ref _isProcessSceneVisible, true, nameof(IsProcessSceneVisible));
        });
        _stepTestCancellation = cancellation;
        _stepTestErrorText = string.Empty;
        IsStepTestBusy = true;
        StepTestResult = null;
        try
        {
            var path = StepTrialProjectPath?.Invoke();
            var cameraId = SelectedStep.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult
                ? SelectedStep.TargetId : null;
            var result = await Task.Run(async () =>
            {
                var judgments = cameraId is not null ? ImageSetJudgmentPreparer.Prepare(project, path, cameraId) : null;
                return await (StepPreview ?? throw new InvalidOperationException("Step trial module is not loaded.")).RunAsync(project, sequenceId, stepId, componentId,
                    maximumTicks: Math.Max(1, 6000 / Math.Max(1, project.Simulation.FixedStepMilliseconds)),
                    cancellationToken: cancellation.Token, projectPath: path, imageSetJudgments: judgments,
                    onStarted: snapshot => { trace?.Record(snapshot); started.Report(snapshot); },
                    onStepSnapshot: trace is null ? null : trace.Record);
            }, cancellation.Token);
            if (result is { IsCompleted: true, FinalSnapshot: { } final } && trace is not null
                && StepTrialSceneSnapshots is { } source && !cancellation.IsCancellationRequested)
                await ReplayStepTrialSceneAsync(source, trace, final, cancellation.Token);
            else
                StepTrialSceneSnapshots = null;
            if (!_disposed && !cancellation.IsCancellationRequested && SelectedSequence?.Id == sequenceId && SelectedStep?.Id == stepId)
            {
                StepTestResult = result;
                StepTestImage = ReadStepTrialImage(result.Acquisition, path);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_stepTestCancellation, cancellation)) _stepTestCancellation = null;
            _stepTrialSceneRequested = false;
            if (cancellation.IsCancellationRequested || StepTestResult is not { IsCompleted: true })
                StepTrialSceneSnapshots = null;
            IsStepTestRunning = false;
            IsStepTestBusy = false;
        }
        if (!cancellation.IsCancellationRequested && StepTestResult is not null)
            StepValueHintApplied?.Invoke(Format("Seq.StepTest.Toast", StepTestStatusText));
    }

    internal void LeaveStepTrialScene()
    {
        if (_stepTrialSceneRequested || HasStepTrialScene) CancelStepTrial();
    }

    private void CancelStepTrial()
    {
        _stepTestCancellation?.Cancel();
        StepTrialSceneSnapshots = null;
        IsStepTestRunning = false;
    }

    private async Task ReplayStepTrialSceneAsync(SceneSnapshotStore source, StepTrialTrace trace,
        SimulationSnapshot final, CancellationToken cancellationToken)
    {
        const int replayMilliseconds = 750;
        var clock = Stopwatch.StartNew();
        var firstTick = trace.Frames[0].TickIndex;
        var tickSpan = Math.Max(1, final.TickIndex - firstTick);
        foreach (var frame in trace.Frames.Skip(1).Where(frame => frame.TickIndex < final.TickIndex).Append(final))
        {
            double due = replayMilliseconds * (frame.TickIndex - firstTick) / (double)tickSpan;
            double remaining = due - clock.Elapsed.TotalMilliseconds;
            if (remaining > 0) await Task.Delay(TimeSpan.FromMilliseconds(remaining), cancellationToken);
            if (!ReferenceEquals(StepTrialSceneSnapshots, source) || cancellationToken.IsCancellationRequested) return;
            source.Publish(frame);
        }
    }

    private sealed class StepTrialTrace
    {
        private const int FrameLimit = 48;
        private int _stride = 1;
        public List<SimulationSnapshot> Frames { get; } = [];

        public void Record(SimulationSnapshot snapshot)
        {
            if (snapshot.TickIndex % _stride != 0) return;
            if (Frames.Count == FrameLimit)
            {
                for (int index = Frames.Count - 1; index > 0; index -= 2) Frames.RemoveAt(index);
                _stride *= 2;
            }
            if (snapshot.TickIndex % _stride == 0) Frames.Add(snapshot);
        }
    }

    private static BitmapSource? ReadStepTrialImage(VirtualCameraAcquisitionResult? acquisition, string? projectPath)
    {
        if (acquisition?.FrameEvidence is not { PixelFormat: "Gray8" or "HeightMapFloat32LE" } frame) return null;
        byte[]? pixels = frame.PixelFormat == "HeightMapFloat32LE"
            ? acquisition.NumericalInput?.CopyPreview() : acquisition.NumericalInput?.CopyBytes();
        if (pixels is null && frame.PixelFormat == "Gray8" && !string.IsNullOrWhiteSpace(projectPath))
        {
            pixels = ImageSetJudgmentPreparer.ReadTrialPixels(projectPath, frame);
        }
        if (pixels is null || pixels.LongLength != (long)frame.Width * frame.Height) return null;
        var image = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Gray8, null, pixels, frame.Width);
        image.Freeze();
        return image;
    }

    private void AddUnitSequence()
    {
        if (BlockIfEditLocked()) return;
        if (_disposed || !IsEditable || IsStepTestBusy || !ResolvePendingStepDraft()) return;
        var unit = _project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => !_project.Sequences.Any(sequence => sequence.UnitId == unit.Id));
        if (unit is null) return;
        string id = "sequence." + unit.Id;
        for (int ordinal = 2; _project.Sequences.Any(sequence => sequence.Id == id); ordinal++) id = "sequence." + unit.Id + "." + ordinal;
        var definition = new SequenceDefinition { Id = id, Name = Format("Sequence.UnitSequenceName", unit.Name), UnitId = unit.Id, WatchdogTimeoutMs = 0 };
        definition.Steps.Add(new SequenceStepDefinition { Id = "complete", Name = OpenVisionLanguageService.T("Sequence.Complete"), Action = SequenceStepAction.Complete });
        _project.Sequences.Add(definition);
        Sequences.Add(definition);
        SelectedSequence = definition;
        OnPropertyChanged(nameof(HasSequences));
        DefinitionChanged?.Invoke(this, new SequenceEditorChangedEventArgs(true));
    }

    private void Validate()
    {
        var previousIssueKey = SelectedValidationIssue is null
            ? null
            : GetIssueKey(SelectedValidationIssue);
        ValidationMessages.Clear();
        ValidationIssues.Clear();
        if (SelectedSequence is null)
        {
            ValidationSummary = OpenVisionLanguageService.T(
                "Sequence.NoSequenceSelected",
                "선택한 시퀀스 없음",
                "No sequence selected");
            StructuralEditStatus = OpenVisionLanguageService.T(
                "Sequence.SelectSequenceHint",
                "시퀀스를 선택해 단계를 편집하세요.",
                "Select a sequence to edit steps.");
            UpdateValidationComparison(0, string.Empty);
            RefreshTaskGroups();
            return;
        }

        SequenceCompilationResult result = new SequenceCompiler().Compile(
            SelectedSequence,
            _targetCatalog.BuildCompilationTargets(_project),
            _project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == SelectedSequence.UnitId)?.RepeatCount ?? 1);
        foreach (SequenceCompilationError error in result.Errors)
        {
            ValidationMessages.Add($"{error.Code} [{error.StepId ?? "sequence"}]: {error.Message}");
            var step = SelectedSequence.Steps.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, error.StepId, StringComparison.Ordinal));
            string issueText = SequenceStepEditorItem.IssueText(error);
            if (error.Code == SequenceCompilationErrorCode.NextStepNotFound && step?.NextStepId is { } nextStepId
                && !string.IsNullOrWhiteSpace(nextStepId))
                issueText += $" ({nextStepId})";
            ValidationIssues.Add(new SequenceValidationIssue(
                error.Code,
                SelectedSequence.Id,
                error.StepId,
                step?.TargetId,
                ResolveValidationProperty(error.Code),
                issueText));
        }

        _selectedValidationIssue = ValidationIssues.FirstOrDefault(issue =>
            string.Equals(GetIssueKey(issue), previousIssueKey, StringComparison.Ordinal));
        OnPropertyChanged(nameof(SelectedValidationIssue));

        _stepEditors.SetValidation(result.Errors);
        _stepEditors.SetReachability(SelectedSequence);

        ValidationSummary = result.IsSuccess
            ? Format("Sequence.ValidSummary", StepCount)
            : Format("Sequence.InvalidSummary", result.Errors.Count);
        StructuralEditStatus = SequenceDefinitionEditor.IsStrictLinear(SelectedSequence)
            ? OpenVisionLanguageService.T(
                "Sequence.StructuralLinear",
                "선형 경로: 설계 모드에서 추가·삭제·순서 변경을 사용할 수 있습니다.",
                "Linear path: add, remove, and reorder are available in Design mode.")
            : OpenVisionLanguageService.T(
                "Sequence.StructuralBranched",
                "분기 경로: 고른 일반 스텝 뒤에 추가할 수 있고, 삭제 · 순서 변경은 잠겨 있습니다.",
                "Branched path: you can add after a selected regular step; delete and reorder are locked.");
        UpdateValidationComparison(
            result.Errors.Count,
            string.Join("|", ValidationIssues.Select(GetIssueKey)));
        RefreshTaskGroups();
        CommandManager.InvalidateRequerySuggested();
    }

    private void ResetValidationComparison()
    {
        _hasValidationSnapshot = false;
        _lastValidationSignature = string.Empty;
        _lastValidationErrorCount = 0;
        _validationComparisonText = string.Empty;
        _selectedValidationIssue = null;
        OnPropertyChanged(nameof(SelectedValidationIssue));
        OnPropertyChanged(nameof(ValidationComparisonText));
    }

    private void UpdateValidationComparison(int errorCount, string signature)
    {
        var key = !_hasValidationSnapshot
            ? "Sequence.ValidationInitial"
            : string.Equals(signature, _lastValidationSignature, StringComparison.Ordinal)
                ? "Sequence.ValidationUnchanged"
                : errorCount < _lastValidationErrorCount
                    ? "Sequence.ValidationImproved"
                    : errorCount > _lastValidationErrorCount
                        ? "Sequence.ValidationRegressed"
                        : "Sequence.ValidationChanged";
        var previousCount = _lastValidationErrorCount;
        _validationComparisonText = key switch
        {
            "Sequence.ValidationInitial" => Format(key, errorCount),
            "Sequence.ValidationUnchanged" => Format(key, errorCount),
            _ => Format(key, previousCount, errorCount)
        };
        _lastValidationErrorCount = errorCount;
        _lastValidationSignature = signature;
        _hasValidationSnapshot = true;
        OnPropertyChanged(nameof(ValidationComparisonText));
    }

    private static string GetIssueKey(SequenceValidationIssue issue) =>
        $"{issue.Code}|{issue.StepId}|{issue.TargetId}|{issue.PropertyName}|{issue.Message}";

    private static string ResolveValidationProperty(SequenceCompilationErrorCode code) => code switch
    {
        SequenceCompilationErrorCode.DefinitionRequired
            or SequenceCompilationErrorCode.SequenceIdRequired => "Sequence.Id",
        SequenceCompilationErrorCode.NoSteps => "Sequence.Steps",
        SequenceCompilationErrorCode.InvalidWatchdogTimeout => "Sequence.WatchdogTimeoutMs",
        SequenceCompilationErrorCode.StepIdRequired
            or SequenceCompilationErrorCode.DuplicateStepId => "Step.Id",
        SequenceCompilationErrorCode.UnsupportedAction => "Step.Action",
        SequenceCompilationErrorCode.TargetIdRequired
            or SequenceCompilationErrorCode.UnexpectedTargetId
            or SequenceCompilationErrorCode.UnknownSignal
            or SequenceCompilationErrorCode.UnknownAxis
            or SequenceCompilationErrorCode.UnknownCamera => "Step.TargetId",
        SequenceCompilationErrorCode.UnexpectedWorkpieceComponentId
            or SequenceCompilationErrorCode.UnknownWorkpieceComponent => "Step.WorkpieceComponentId",
        SequenceCompilationErrorCode.InvalidBooleanParameter
            or SequenceCompilationErrorCode.InvalidNumericParameter
            or SequenceCompilationErrorCode.UnexpectedParameter
            or SequenceCompilationErrorCode.InvalidSignalKind => "Step.Parameter",
        SequenceCompilationErrorCode.InvalidTimeout => "Step.TimeoutMs",
        SequenceCompilationErrorCode.UnknownSubsequence
            or SequenceCompilationErrorCode.SubsequenceCycle => "Step.TargetId",
        SequenceCompilationErrorCode.NextStepNotFound
            or SequenceCompilationErrorCode.MissingSuccessor
            or SequenceCompilationErrorCode.CompleteStepHasTransition => "Step.NextStepId",
        SequenceCompilationErrorCode.ErrorStepNotFound => "Step.ErrorStepId",
        SequenceCompilationErrorCode.FailureStepRequired
            or SequenceCompilationErrorCode.FailureStepNotFound
            or SequenceCompilationErrorCode.FailureStepNotAllowed => "Step.FailureStepId",
        SequenceCompilationErrorCode.RecipeIdRequired => "Step.Parameter",
        SequenceCompilationErrorCode.ExpectedTargetIdRequired => "Step.ExpectedTargetId",
        SequenceCompilationErrorCode.ExpectedStateRequired => "Step.ExpectedState",
        _ => "Step"
    };

    private static string Format(string key, params object[] args) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);

    private static int NextStepOrdinal(SequenceDefinition sequence)
    {
        var ids = sequence.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        var ordinal = 1;
        while (ids.Contains($"step-{ordinal}"))
        {
            ordinal++;
        }

        return ordinal;
    }

    internal void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stepValueHintCancellation?.Cancel();
        BranchExitRevealRequested = null;
        _branchExits = [];
        QuickEdit.Dispose();
        BulkStepEdit.Dispose();
        StepValueHintApplied = null;
        _axisStepTargetId = string.Empty;
        AxisStepAdded = null;
        _cameraStepTargetId = string.Empty;
        CameraStepAdded = null;
        _signalStepTargetId = string.Empty;
        _signalStepTemplateId = string.Empty;
        SignalStepAdded = null;
        _subsequenceStepTargetId = string.Empty;
        SubsequenceStepAdded = null;
        _unitStepTargetId = string.Empty;
        _unitStepTemplateId = string.Empty;
        UnitStepAdded = null;
        _transferStepOwnerId = string.Empty;
        _transferStepTargetId = string.Empty;
        _transferStepDestinationId = string.Empty;
        TransferStepAdded = null;
        _workpieceStepTargetId = string.Empty;
        _workpieceStepTemplateId = string.Empty;
        WorkpieceStepAdded = null;
        RobotStepKindAdded = null;
        RefreshSignalStepAuthoring(refreshTargets: true);
        RefreshSubsequenceStepAuthoring(refreshTargets: true);
        RefreshUnitStepAuthoring(refreshTargets: true);
        RefreshTransferStepAuthoring(refreshTargets: true);
        RefreshWorkpieceStepAuthoring(refreshTargets: true);
        RefreshCameraStepAuthoring(refreshTargets: true);
        RefreshAxisStepAuthoring(refreshTargets: true);
        CanSelectOverviewSequence = null;
        SelectOverviewSequence = null;
        ProcessLanes.Clear();
        _expandedTaskGroups.Clear();
        _taskSequenceId = null;
        _changeFlowZoomCommand.RaiseCanExecuteChanged();
        _selectOverviewStepCommand.RaiseCanExecuteChanged();
        _beginRouteDestinationSelectionCommand.RaiseCanExecuteChanged();
        _cancelRouteDestinationSelectionCommand.RaiseCanExecuteChanged();
        CancelStepTrial();
        DetachStepDraft();
        _stepEditors.DefinitionChanged -= OnStepDefinitionChanged;
        _stepEditors.Dispose();
        InvalidateCommands();
    }
}

/// <summary>스텝 삭제 확인 요청: 지울 스텝 이름, 다음 스텝 연결 수, 오류·실패 연결이 걸려 비워질 스텝 이름.
/// StopsFeed = 지우면 그 시퀀스에 제품 투입 스텝이 하나도 남지 않는다(FeedStepRule.RemovesLastFeed).</summary>
internal sealed record StepDeletePrompt(string StepName, int NextLinks, IReadOnlyList<string> ErrorReferrerNames, int Count = 1, bool StopsFeed = false);
