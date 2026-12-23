using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>spec5:1093 · 1470 R454: 자동 생성이 꺼진 유닛에 복제한 장치가 들어왔을 때 창에서 고른 동작.</summary>
internal enum TouchedSequenceChoice { Close, AppendSteps, Regenerate }

/// <summary>판정 분기 만들기가 실패했을 때 호출 전으로 되돌릴 문서 상태와 되돌리기 · 다시 실행 기록(LayoutEditHistory 내부 값).</summary>
internal sealed record LayoutRollbackPoint(LayoutAuthoringState State, object History);
internal sealed record EquipmentMenuAddState(string UnitId, LayoutAuthoringState DeviceOnly, IReadOnlySet<string> PreviousStepIds);

/// <summary>spec5:1470 R454 창 본문을 만들 재료: 넣은 장치 이름, 손댄 유닛 이름과 그 이유(true = 손으로 고친 상태, false = 자동 생성 결과와 다름).</summary>
internal sealed record TouchedSequencePrompt(IReadOnlyList<string> Names, IReadOnlyList<(string UnitName, bool EditedByHand)> Units,
    IReadOnlyList<string>? AnchorNames = null, int? AppendCount = null, UnitSequenceGenerationPreview? GenerationPreview = null);

/// <summary>
/// Owns the transactional state around layout authoring history and clipboard
/// commands. The shell supplies cross-workflow presentation and runtime hooks.
/// 확정 때 자동 시퀀스 생성을 같은 기록 한 건으로 묶는다.
/// </summary>
internal sealed class LayoutAuthoringHistoryViewModel : IDisposable
{
    private readonly MachineLayoutViewModel _layout;
    private readonly Func<MachineProjectDocument> _projectProvider;
    private readonly Func<bool> _isEditable;
    private readonly Func<bool> _isApplyingProject;
    private readonly Func<bool> _resolvePendingPlacementDraft;
    private readonly Action _markProjectChanged;
    private readonly Action _updateRunToolAvailability;
    private readonly Action<string?> _refreshDefinitionPresentation;
    private readonly Action _notifyHostCommandsChanged;
    private readonly Action<string> _setStatusMessage;
    private readonly Action<string, string> _log;
    private readonly Action _onDefinitionChanged;
    private readonly Func<string?, UnitSequenceGenerationOutcome>? _generateSequences;
    private readonly Action<string, string?, Action?>? _showActionNotice;
    private readonly Action<LayoutComponentKind>? _addFixComponent;
    private readonly Action<string>? _addCameraForUnit;
    private readonly Func<long>? _projectRevision;
    /// <summary>화면 Rev(수정 번호) 읽기 · 되돌리기 뒤 복원. 둘 다 있어야 되돌리기 · 다시 하기가 Rev를 스냅샷 값으로 돌린다(없으면 Rev는 편집처럼 오른다).</summary>
    private readonly Func<long>? _displayRevision;
    private readonly Action<long>? _restoreDisplayRevision;
    private readonly Action<UnitGuidanceFix>? _applyGuidanceFix;
    private readonly Action<string, string, DeviceStepMatrixTarget?>? _showStepTableNotice;
    private readonly Action<string, string, Action, DeviceStepMatrixTarget?>? _showRepairAndStepTableNotice;
    private readonly Func<TouchedSequencePrompt, TouchedSequenceChoice>? _chooseTouchedSequence;

    private readonly LayoutEditHistory _history;
    private readonly LayoutComponentClipboard _clipboard = new();
    private LayoutAuthoringState? _currentState;
    private bool _isRestoring;
    private bool _skipGeneration;
    /// <summary>유닛 설정 [적용] 동안만 값이 있는 첫 알림 앞머리("유닛 설정 적용 · "). CommitCore가 읽는다.</summary>
    private string? _noticePrefix;
    private bool _disposed;
    private ICommand? _undoCommand;
    private ICommand? _redoCommand;
    private ICommand? _undoKeyCommand;
    private ICommand? _redoKeyCommand;
    private ICommand? _copyCommand;
    private ICommand? _duplicateCommand;
    private ICommand? _pasteCommand;

    public LayoutAuthoringHistoryViewModel(
        MachineLayoutViewModel layout,
        Func<MachineProjectDocument> projectProvider,
        Func<bool> isEditable,
        Func<bool> isApplyingProject,
        Action markProjectChanged,
        Action updateRunToolAvailability,
        Action<string?> refreshDefinitionPresentation,
        Action notifyHostCommandsChanged,
        Action<string> setStatusMessage,
        Action<string, string> log,
        Action onDefinitionChanged,
        Func<bool>? resolvePendingPlacementDraft = null,
        Func<string?, UnitSequenceGenerationOutcome>? generateSequences = null,
        Action<string, string?, Action?>? showActionNotice = null,
        Action<LayoutComponentKind>? addFixComponent = null,
        Func<TouchedSequencePrompt, TouchedSequenceChoice>? chooseTouchedSequence = null,
        Action<UnitGuidanceFix>? applyGuidanceFix = null,
        Action<string, string, DeviceStepMatrixTarget?>? showStepTableNotice = null,
        Action<string, string, Action, DeviceStepMatrixTarget?>? showRepairAndStepTableNotice = null,
        Action<string>? addCameraForUnit = null, Func<long>? projectRevision = null,
        Func<long>? displayRevision = null, Action<long>? restoreDisplayRevision = null)
    {
        _displayRevision = displayRevision;
        _restoreDisplayRevision = restoreDisplayRevision;
        _showStepTableNotice = showStepTableNotice;
        _showRepairAndStepTableNotice = showRepairAndStepTableNotice;
        _applyGuidanceFix = applyGuidanceFix;
        _chooseTouchedSequence = chooseTouchedSequence;
        _showActionNotice = showActionNotice;
        _addFixComponent = addFixComponent;
        _addCameraForUnit = addCameraForUnit;
        _projectRevision = projectRevision;
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _history = layout.EditHistory;
        _projectProvider = projectProvider ?? throw new ArgumentNullException(nameof(projectProvider));
        _isEditable = isEditable ?? throw new ArgumentNullException(nameof(isEditable));
        _isApplyingProject = isApplyingProject ?? throw new ArgumentNullException(nameof(isApplyingProject));
        _resolvePendingPlacementDraft = resolvePendingPlacementDraft ?? (() => true);
        _markProjectChanged = markProjectChanged ?? throw new ArgumentNullException(nameof(markProjectChanged));
        _updateRunToolAvailability = updateRunToolAvailability ?? throw new ArgumentNullException(nameof(updateRunToolAvailability));
        _refreshDefinitionPresentation = refreshDefinitionPresentation ?? throw new ArgumentNullException(nameof(refreshDefinitionPresentation));
        _notifyHostCommandsChanged = notifyHostCommandsChanged ?? throw new ArgumentNullException(nameof(notifyHostCommandsChanged));
        _setStatusMessage = setStatusMessage ?? throw new ArgumentNullException(nameof(setStatusMessage));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _onDefinitionChanged = onDefinitionChanged ?? throw new ArgumentNullException(nameof(onDefinitionChanged));
        _generateSequences = generateSequences;

        _layout.PropertyChanged += OnLayoutPropertyChanged;
        _layout.DefinitionChanged += OnLayoutDefinitionChanged;
    }

    internal IReadOnlyList<string> EditNames(bool redo) => _history.EditNames(redo);

    public ICommand UndoCommand => _undoCommand ??= new RelayCommand(
        _ => { if (_resolvePendingPlacementDraft()) Undo(); },
        _ => CanEdit && _history.CanUndo,
        useCommandManagerRequery: false);

    public ICommand RedoCommand => _redoCommand ??= new RelayCommand(
        _ => { if (_resolvePendingPlacementDraft()) Redo(); },
        _ => CanEdit && _history.CanRedo,
        useCommandManagerRequery: false);

    // Ctrl+Z / Ctrl+Y 전용: 항상 켜 두고 잠금이면 조용히, 되돌릴 것이 없으면 Undo()/Redo()가 토스트로 알린다.
    public ICommand UndoKeyCommand => _undoKeyCommand ??= new RelayCommand(
        _ => { if (CanEdit && _resolvePendingPlacementDraft()) Undo(); },
        useCommandManagerRequery: false);

    public ICommand RedoKeyCommand => _redoKeyCommand ??= new RelayCommand(
        _ => { if (CanEdit && _resolvePendingPlacementDraft()) Redo(); },
        useCommandManagerRequery: false);

    private void NotifyNothing(string key)
    {
        var text = OpenVisionLanguageService.T(key);
        if (_showActionNotice is not null) _showActionNotice(text, null, null);
        else _setStatusMessage(text);
    }

    public ICommand CopyCommand => _copyCommand ??= new RelayCommand(
        _ => { if (_resolvePendingPlacementDraft()) CopySelection(); },
        _ => CanEdit && _layout.HasSelection && _layout.Definition is not null,
        useCommandManagerRequery: false);

    public ICommand DuplicateCommand => _duplicateCommand ??= new RelayCommand(
        _ => { if (_resolvePendingPlacementDraft()) DuplicateSelection(); },
        _ => CanEdit && _layout.HasSelection && _layout.Definition is not null,
        useCommandManagerRequery: false);

    public ICommand PasteCommand => _pasteCommand ??= new RelayCommand(
        _ => { if (_resolvePendingPlacementDraft()) PasteSelection(); },
        _ => CanEdit && _clipboard.HasContent && _layout.Definition is not null,
        useCommandManagerRequery: false);

    private bool CanEdit => !_disposed && _isEditable() && !_isApplyingProject();

    // 캐시 상태에는 시퀀스 조각을 두지 않는다: 캐시로 되돌리는 경로가 그 사이 고친 스텝을 지우지 않게 한다.
    // includeStations: 스테이션 · 유닛 목록을 바꾸는 편집의 변경 전 상태. 캐시에는 목록을 두지 않으므로 항상 새로 잡는다.
    // 변경 전 상태로 쓰이므로 Rev는 캐시를 만든 때가 아니라 부른 때(편집 직전) 값을 담는다.
    public LayoutAuthoringState CaptureCurrentState(bool refresh = false, bool includeStations = false) =>
        (includeStations ? CaptureState(includeStations: true) with { SequenceJson = null }
        : refresh ? CaptureState() with { SequenceJson = null } : _currentState ??= CaptureState() with { SequenceJson = null })
        with { DisplayRevision = _displayRevision?.Invoke() };

    public void Reset()
    {
        _history.Clear();
        _clipboard.Clear();
        _currentState = CaptureState() with { SequenceJson = null };
    }

    /// <summary>시도가 실패하면 그 시도 전 그대로 돌아오게 문서(배치 · 시퀀스 · 유닛 목록)와 되돌리기 · 다시 실행 기록을 잡아 둔다.</summary>
    internal LayoutRollbackPoint CaptureRollbackPoint() => new(CaptureState(includeStations: true), _history.CaptureCheckpoint());

    /// <summary>
    /// 잡아 둔 시점으로 되돌린다. 기록은 항상 그 시점의 목록 · 기록 수로 되돌리고(시도 안에서 남긴 기록과 지워진 다시 실행 기록 포함),
    /// 문서는 내용이 달라졌을 때만 다시 쓴다. 중첩(묶음 편집 안)이어도 기록 수가 시점 값으로 돌아오므로 바깥 묶음 계산이 깨지지 않는다.
    /// Rev · 변경 표시는 호출한 쪽이 맡는다(여기서는 올리지 않는다).
    /// </summary>
    internal void Rollback(LayoutRollbackPoint point)
    {
        _history.RestoreCheckpoint(point.History);
        var current = CaptureState(includeStations: true);
        if (current.DefinitionJson == point.State.DefinitionJson && current.SequenceJson == point.State.SequenceJson && current.StationsJson == point.State.StationsJson)
        {
            _notifyHostCommandsChanged();
            return;
        }

        var wasRestoring = _isRestoring;
        _isRestoring = true;
        try
        {
            _history.Restore(_projectProvider(), point.State);
            _refreshDefinitionPresentation(null);
            _layout.SelectMany(point.State.SelectedComponentIds, point.State.PrimaryComponentId);
            _currentState = point.State with { SequenceJson = null, StationsJson = null, AutomaticRunJson = null };
            _updateRunToolAvailability();
        }
        finally
        {
            _isRestoring = wasRestoring;
            _notifyHostCommandsChanged();
        }
    }

    public void Commit(LayoutAuthoringState before) => CommitWithTowerNotice(before, null);

    internal void CommitWithTowerNotice(LayoutAuthoringState before, Func<string?>? towerNoticeAfterCommit)
    {
        ArgumentNullException.ThrowIfNull(before);
        CommitCore(before, explicitUnitId: null, noticeAfterCommit: towerNoticeAfterCommit);
        _notifyHostCommandsChanged();
    }

    /// <summary>시퀀스 조각까지 바꾸는 변경 직전의 시퀀스 상태. 변경 뒤 Commit(before, sequenceBefore)에 넘겨 되돌리기 한 번에 스텝까지 되살린다.</summary>
    internal string CaptureSequences() => _history.CaptureSequences(_projectProvider());

    internal void Commit(LayoutAuthoringState before, string sequenceBefore, Func<UnitSequenceGenerationOutcome>? generate = null, Func<string?>? noticeAfterCommit = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        CommitCore(before, explicitUnitId: null, sequenceBefore, generate, noticeAfterCommit);
        _notifyHostCommandsChanged();
    }

    internal void CommitDeviceRemoval(LayoutAuthoringState before, string sequenceBefore, IReadOnlyDictionary<string, string[]> removedUnitStepNames)
    {
        CommitCore(before, explicitUnitId: null, sequenceBefore, showRegenerationNotice: true, removedUnitStepNames: removedUnitStepNames);
        _notifyHostCommandsChanged();
    }

    internal TouchedSequenceChoice ChoosePaletteSequenceEdit(string unitId, string componentName)
    {
        if (_chooseTouchedSequence is null) return TouchedSequenceChoice.Close;
        var project = _projectProvider();
        var unit = project.Stations.SelectMany(station => station.Units).Single(item => item.Id == unitId);
        var sequence = project.Sequences.Single(item => item.UnitId == unitId);
        var store = new ProjectDocumentStore();
        MachineProjectDocument copy;
        try { copy = store.Load(store.Serialize(project)); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Seq.GenPreviewFailed"), null, null);
            return TouchedSequenceChoice.Close;
        }
        AppendDefaultSteps(copy, unitId, [componentName], skipExistingFeed: true);
        int appendCount = copy.Sequences.Single(item => item.UnitId == unitId).Steps.Count - sequence.Steps.Count;
        var preview = UnitSequenceGenerationWorkflow.Preview(project, unitId);
        var anchor = FindAnchorStep(sequence.Steps)?.Name;
        return _chooseTouchedSequence(new([componentName], [(unit.Name, unit.SequenceGeneration is not null)],
            anchor is null ? null : [anchor], appendCount, preview));
    }

    internal void CommitPaletteGeneration(LayoutAuthoringState before, string sequenceBefore, string? unitId,
        Func<string?> towerNoticeAfterCommit, string? automaticPaletteUnitId = null, LayoutComponentDefinition? firstAxis = null)
    {
        CommitCore(before, unitId, sequenceBefore,
            generate: firstAxis is null ? null : () => UnitSequenceGenerationWorkflow.Apply(_projectProvider(), unitId, firstAxis: firstAxis),
            noticeAfterCommit: towerNoticeAfterCommit,
            showPaletteNotice: true, automaticPaletteUnitId: automaticPaletteUnitId, afterConfirmedGeneration: CompleteGeneration);
        _notifyHostCommandsChanged();
    }

    /// <summary>
    /// 라이브러리 · 라인 형태 추가와 명시적 시퀀스 생성이 자동 생성 결과를 확정하기 직전에 부르는 마무리(호스트가 정한다, 없으면 null).
    /// 같은 편집 기록 안에서 불리고 자동 실행 정의를 바꾸면 CommitCore가 변경 전 정의를 함께 담아 실행 취소가 되돌린다.
    /// </summary>
    internal Func<UnitSequenceGenerationOutcome, UnitSequenceGenerationOutcome>? CompleteGeneration { get; set; }

    /// <summary>[기본 스텝 자동 연결]이 꺼진 라이브러리 추가: 자동 생성 없이 장치만 기록 한 건으로 확정한다.</summary>
    internal void CommitDeviceOnly(LayoutAuthoringState before)
    {
        _skipGeneration = true;
        try { Commit(before); }
        finally { _skipGeneration = false; }
    }

    internal void ApplyAlignment(LayoutAlignmentReview review) => ApplyPlacement(review.Title, () => _layout.ApplyAlignment(review));

    internal void ApplyPlacement(string title, Action apply)
    {
        using var edit = _history.BeginEdit(title);
        var skipBefore = _skipGeneration;
        _skipGeneration = true;
        try { apply(); }
        finally { _skipGeneration = skipBefore; }
    }

    internal void CommitWithoutGeneration(LayoutAuthoringState before, string sequenceBefore, EquipmentMenuAddState? menuAdd = null, string? editName = null)
    {
        _skipGeneration = true;
        try
        {
            CommitCore(before, explicitUnitId: null, sequenceBefore, menuAdd: menuAdd, editName: editName);
            _notifyHostCommandsChanged();
        }
        finally { _skipGeneration = false; }
    }

    internal void CommitEquipmentMenuAdd(LayoutAuthoringState before, string sequenceBefore, EquipmentMenuAddState menuAdd,
        Func<string?>? noticeAfterCommit = null)
    {
        CommitCore(before, explicitUnitId: null, sequenceBefore, noticeAfterCommit: noticeAfterCommit, menuAdd: menuAdd);
        _notifyHostCommandsChanged();
    }

    /// <summary>레이아웃 변경 없이 한 유닛의 시퀀스 생성만 기록 한 건으로 확정한다. 편집할 수 없는 상태면 false.</summary>
    internal bool TryCommitSequenceGeneration(string unitId, Func<UnitSequenceGenerationOutcome, UnitSequenceGenerationOutcome>? afterConfirmedGeneration = null)
    {
        if (!CanEdit) return false;
        CommitCore(CaptureCurrentState(refresh: true), unitId, afterConfirmedGeneration: afterConfirmedGeneration);
        _notifyHostCommandsChanged();
        return true;
    }

    /// <summary>레이아웃 변경 없이 생성 상태(켜짐/꺼짐)만 바꾸는 편집을 시퀀스 조각 차이로 기록 한 건에 담는다. 편집할 수 없는 상태면 false.</summary>
    internal bool TryCommitSequenceStateChange(Action change, MachineUnitDefinition? receiver = null, Func<string?>? noticeAfterCommit = null, string? editName = null)
    {
        if (!CanEdit) return false;
        var before = CaptureCurrentState(refresh: true);
        if (receiver is not null) before = before with { UnitReceiveFrom = new(receiver.Id, receiver.ReceiveFromUnitId) };
        var sequenceBefore = _history.CaptureSequences(_projectProvider());
        change();
        CommitCore(before, explicitUnitId: null, sequenceBefore, noticeAfterCommit: noticeAfterCommit, editName: editName);
        _notifyHostCommandsChanged();
        return true;
    }

    /// <summary>스텝 편집(삭제 등)을 시퀀스 조각 차이로 기록 한 건에 담는다. 자동 시퀀스 생성은 돌리지 않아 편집이 덮어써지지 않는다. 편집할 수 없는 상태면 false.</summary>
    internal bool TryCommitSequenceEdit(Action change, string? editName = null, MachineUnitDefinition? receiver = null)
    {
        if (!CanEdit) return false;
        var skipBefore = _skipGeneration;
        _skipGeneration = true;
        try
        {
            var project = _projectProvider();
            if (project.Sequences.Count != 0 || CompleteGeneration is null) return TryCommitSequenceStateChange(change, receiver, editName: editName);
            // 자동 연결을 끈 새 레시피에서 위치 티칭으로 처음 만든 시퀀스도 실행 대상과 함께 되돌린다.
            var before = CaptureCurrentState(refresh: true) with { AutomaticRunJson = LayoutEditHistory.CaptureAutomaticRun(project) };
            var sequenceBefore = _history.CaptureSequences(project);
            change();
            if (project.Sequences is [{ UnitId: { } unitId }]) CompleteGeneration(new([unitId], []));
            CommitCore(before, explicitUnitId: null, sequenceBefore, editName: editName);
            _notifyHostCommandsChanged();
            return true;
        }
        finally { _skipGeneration = skipBefore; }
    }

    /// <summary>change 안의 편집 여러 건을 되돌리기 한 건으로 묶는다. 편집할 수 없는 상태면 false.</summary>
    private bool _inBundle;
    private Action? _bundleGuidance;

    internal bool TryCommitBundle(Action change)
    {
        if (!CanEdit) return false;
        if (_inBundle) { change(); return true; }
        var start = _history.RecordedCount;
        var sequenceBefore = _history.CaptureSequences(_projectProvider());
        _inBundle = true;
        Action? guidance;
        try
        {
            change();
            guidance = _history.RecordedCount > start ? _bundleGuidance : null;
            _history.CollapseLast(_history.RecordedCount - start, sequenceBefore, _history.CaptureSequences(_projectProvider()));
        }
        finally
        {
            _inBundle = false;
            _bundleGuidance = null;
        }
        _notifyHostCommandsChanged();
        guidance?.Invoke();
        return true;
    }

    public void InvalidateCommands()
    {
        RaiseCanExecuteChanged(_undoCommand);
        RaiseCanExecuteChanged(_redoCommand);
        RaiseCanExecuteChanged(_copyCommand);
        RaiseCanExecuteChanged(_duplicateCommand);
        RaiseCanExecuteChanged(_pasteCommand);
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not nameof(MachineLayoutViewModel.SelectedItem) and
            not nameof(MachineLayoutViewModel.SelectionCount))
        {
            return;
        }

        if (_currentState is not null && !_isRestoring)
        {
            _currentState = _currentState with
            {
                SelectedComponentIds = _layout.SelectedItems.Select(item => item.Id).ToArray(),
                PrimaryComponentId = _layout.SelectedItem?.Id
            };
        }
    }

    private void OnLayoutDefinitionChanged(object? sender, EventArgs args)
    {
        if (!_isRestoring)
        {
            var prior = _history.LastEdit;
            CommitWithoutNotification(CaptureCurrentState());
            if (_layout.IsNudgeInProgress && !ReferenceEquals(prior, _history.LastEdit)) MergeNudgeRecord(prior);
        }

        _markProjectChanged();
        _updateRunToolAvailability();
        _onDefinitionChanged();
        _notifyHostCommandsChanged();
    }

    // 같은 장치를 다른 편집 없이 앞 누름 1초 안에 다시 누르면 실행 취소 기록 하나로 합친다(spec5:673). 1초 넘게 쉬면 새 기록.
    internal static Func<long> NudgeClockMs { get; set; } = () => Environment.TickCount64;
    private object? _lastNudgeEdit;
    private long _lastNudgeAtMs;
    private string? _lastNudgeItemId;

    private void MergeNudgeRecord(object? prior)
    {
        var now = NudgeClockMs();
        var itemId = _layout.SelectedItem?.Id;
        if (prior is not null && ReferenceEquals(prior, _lastNudgeEdit) && itemId == _lastNudgeItemId && now - _lastNudgeAtMs <= 1000)
        {
            _history.MergeLastTwo();
        }

        _lastNudgeEdit = _history.LastEdit;
        _lastNudgeAtMs = now;
        _lastNudgeItemId = itemId;
    }

    private void CommitWithoutNotification(LayoutAuthoringState before) => CommitCore(before, explicitUnitId: null);

    /// <summary>가장 최근 확정(CommitCore)에서 자동 생성이 돌려준 결과. 생성을 돌리지 않았으면 null. 라이브러리 추가 알림(c3KeepNote)이 확정 직후 읽는다.</summary>
    internal UnitSequenceGenerationOutcome? LastGenerationOutcome { get; private set; }

    /// <summary>다음 확정(CommitCore)에서 생성 알림 첫 줄 끝에 " · " 없이 이어 붙일 문장. 호출한 쪽이 확정 직전에 정하고 확정 뒤 비운다.</summary>
    internal string? PendingNoticeSuffix { get; set; }

    /// <summary>직전 확정에서 PendingNoticeSuffix가 생성 알림에 붙었는지. 붙지 못했으면 호출한 쪽이 별도 알림으로 보여 준다.</summary>
    internal bool NoticeSuffixApplied { get; private set; }

    // 자동 시퀀스 생성을 레이아웃 변경과 같은 기록 한 건으로 묶는다. 시퀀스 조각의 before는 생성 직전에 새로 잡는다(캐시는 그 사이 고친 스텝을 모른다).
    private void CommitCore(LayoutAuthoringState before, string? explicitUnitId, string? sequenceBefore = null,
        Func<UnitSequenceGenerationOutcome>? generate = null, Func<string?>? noticeAfterCommit = null,
        bool showPaletteNotice = false, string? automaticPaletteUnitId = null, bool showRegenerationNotice = false,
        IReadOnlyDictionary<string, string[]>? removedUnitStepNames = null,
        Func<UnitSequenceGenerationOutcome, UnitSequenceGenerationOutcome>? afterConfirmedGeneration = null,
        EquipmentMenuAddState? menuAdd = null, string? editName = null)
    {
        var project = _projectProvider();
        sequenceBefore ??= _history.PendingSequenceBefore is { } pending && ReferenceEquals(pending.Project, project) ? pending.Json : _history.CaptureSequences(project);
        bool creatingRobotPreset = explicitUnitId is not null && project.Stations.SelectMany(station => station.Units)
            .Any(unit => unit.Id == explicitUnitId && unit.SequenceGeneration is { InspectBeforeRobotPick: true, Baseline.Count: 0 })
            && !project.Sequences.Any(sequence => sequence.UnitId == explicitUnitId && sequence.Steps.Count > 0);
        var outcome = _skipGeneration ? null : generate is not null ? generate() : _generateSequences?.Invoke(explicitUnitId);
        if (afterConfirmedGeneration is not null && outcome is not null)
        {
            string originalAutomaticRun = LayoutEditHistory.CaptureAutomaticRun(project);
            outcome = afterConfirmedGeneration(outcome);
            if (LayoutEditHistory.CaptureAutomaticRun(project) != originalAutomaticRun)
                before = before with { AutomaticRunJson = before.AutomaticRunJson ?? originalAutomaticRun };
        }
        LastGenerationOutcome = outcome;
        if (_inBundle) _bundleGuidance = null;
        NoticeSuffixApplied = false;
        var noticeSuffix = PendingNoticeSuffix; // 한 번만 쓴다: 이 확정이 소비하고 비운다.
        PendingNoticeSuffix = null;
        if (outcome is { ChangedUnitIds.Count: > 0 })
        {
            var selectedIds = _layout.SelectedItems.Select(item => item.Id).ToArray();
            var primaryId = _layout.SelectedItem?.Id;
            // 다시 읽는 동안 DefinitionChanged가 다시 와도 기록을 하나 더 남기거나 생성을 다시 돌리지 않게 막는다.
            var wasRestoring = _isRestoring;
            _isRestoring = true;
            try
            {
                _markProjectChanged();
                _refreshDefinitionPresentation(primaryId);
                _layout.SelectMany(selectedIds, primaryId);
            }
            finally
            {
                _isRestoring = wasRestoring;
            }
        }

        // 변경 전 상태가 유닛 목록을 담았으면 변경 후도 담아야 다시 실행이 유닛을 되살린다.
        var after = CaptureState(includeStations: before.StationsJson is not null);
        if (before.Inputs is not null) after = after with { Inputs = InspectionInputMembership.Capture(project) };
        if (before.UnitReceiveFrom is { } receive)
        {
            var receiver = project.Stations.SelectMany(station => station.Units).First(unit => unit.Id == receive.Key);
            after = after with { UnitReceiveFrom = new(receive.Key, receiver.ReceiveFromUnitId) };
        }
        if (before.AutomaticRunJson is not null)
            after = after with { AutomaticRunJson = LayoutEditHistory.CaptureAutomaticRun(project) };
        before = before with { SequenceJson = sequenceBefore };
        if (menuAdd is { } menu && project.Sequences
            .Any(sequence => sequence.UnitId == menu.UnitId && sequence.Steps.Any(step => !menu.PreviousStepIds.Contains(step.Id))))
        {
            // 두 건으로 남기므로 장치만 넣은 중간 상태는 한 번 고친 Rev(변경 전 + 1)로 본다.
            var deviceOnly = menu.DeviceOnly with { DisplayRevision = before.DisplayRevision + 1 };
            _history.Record(before, deviceOnly, _history.PendingEditName);
            _history.Record(deviceOnly, after, _history.PendingEditName);
        }
        else _history.Record(before, after, editName ?? _history.PendingEditName);
        _currentState = after with { SequenceJson = null, StationsJson = null, UnitReceiveFrom = null, AutomaticRunJson = null, Inputs = null };
        var editNotice = noticeAfterCommit?.Invoke();
        if (outcome is null)
        {
            if (editNotice is not null) _showActionNotice?.Invoke(editNotice, null, null);
            return;
        }
        // 유닛 설정 [적용] 중이면 첫 알림에만 앞머리를 붙인다(상태 줄 · 로그 · 알림 단추가 같은 문자열을 쓴다).
        IReadOnlyList<string> notices = outcome.Notices.Count > 0 && _noticePrefix is { } noticePrefix ? outcome.Notices.Select((text, index) => index == 0 ? noticePrefix + text : text).ToList() : outcome.Notices;
        if (notices.Count > 0 && !string.IsNullOrEmpty(noticeSuffix))
        {
            notices = notices.Select((text, index) => index == 0 ? text + " " + noticeSuffix : text).ToList();
            NoticeSuffixApplied = true;
        }

        string? robotPresetNotice = creatingRobotPreset && outcome.ChangedUnitIds.Contains(explicitUnitId!)
            && project.Sequences.Any(sequence => sequence.UnitId == explicitUnitId && sequence.Steps.Any(step =>
                step.Id == "auto.robot-pick.branch" && step.Action == SequenceStepAction.BranchInspection
                && !string.IsNullOrEmpty(step.FailureStepId)))
            ? OpenVisionLanguageService.T("LineForm.RobotPrePickInspection") : null;
        foreach (var notice in notices) _log("Sequence", notice);
        if (robotPresetNotice is not null) _log("Sequence", robotPresetNotice);
        if (notices.Count > 0) _setStatusMessage(notices[0]);
        // spec5:921 R5J1: 넣지 못한 장치가 있으면 같은 첫 줄에 [컨베이어 넣기] · [배출 위치 넣기]를 단 알림을 띄운다. 누르면 라이브러리와 같은 길(TryAdd)이라 자동 생성 · Ctrl+Z 한 번.
        if (outcome.FixAddKind is { } fixKind && outcome.Notices.Count > 0 && _showActionNotice is not null && _addFixComponent is not null)
        {
            var label = OpenVisionLanguageService.T(fixKind == LayoutComponentKind.Conveyor ? "R5J1.Fix.Conveyor" : fixKind == LayoutComponentKind.Camera ? "R5V11.Fix.Camera" : "R5J1.Fix.ExitPosition");
            Action repair = () => _addFixComponent(fixKind);
            if (fixKind == LayoutComponentKind.Camera && _addCameraForUnit is not null)
            {
                var document = _projectProvider();
                var revision = _projectRevision?.Invoke();
                // Some legacy history edits write recipe fields without advancing the session revision.
                var authoredState = new ProjectDocumentStore().SerializeForEvidence(document);
                repair = () => AddCameraFromNotice(document, revision, authoredState, outcome.CameraFixUnitId);
            }
            if (fixKind is LayoutComponentKind.Conveyor or LayoutComponentKind.ExitPosition && _showRepairAndStepTableNotice is not null)
                _showRepairAndStepTableNotice(WithEditNotice(notices[0]), label, repair, outcome.UnusedTarget);
            else
                _showActionNotice(WithEditNotice(notices[0]), label, repair);
        }
        // spec5:1116 R5Z10: 촬영 위치가 축 범위 밖으로 잘렸고 격자를 옮기면 잘림이 없어지면 그 알림 줄에 [축 범위 안으로 격자 옮기기]를 단다(shortcut: 알림 단추가 하나뿐이라 R5J1 단추가 있으면 그쪽이 먼저).
        else if (outcome.ClippedUnitId is { } clippedUnitId && outcome.ClippedNotice is { } clippedNotice && _showActionNotice is not null)
            _showActionNotice(WithEditNotice(clippedNotice), OpenVisionLanguageService.T("R5Z10.Fix"), () => TryMoveClippedGrid(clippedUnitId));
        // spec5:1795 R5ZM0: 위 두 단추가 없을 때 안내 문장의 지시(카메라 · 투입 위치 · NG 배출 위치)를 하는 단추를 단다. 본문은 그 지시 문장 조각만(원문은 위 로그 · 상태 줄에 남았다).
        else if (outcome.GuidanceFix is { } guidanceFix && _showActionNotice is not null && _applyGuidanceFix is not null)
        {
            // R6B10 · R5Z63: 시야 고치기는 카메라 위치 X를 옮기고, X가 그대로이고 시야 중심 Y만 옮기면 그 문구(RunCheck.Fix 키 재사용, {0} 이름 · {2} 값)를 쓴다.
            var guidanceLabel = guidanceFix.View is { } view
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(view.YOnly ? "RunCheck.Fix.SetViewCenterY" : "RunCheck.Fix.SetCameraX"),
                    view.CameraName, string.Empty, (view.YOnly ? view.NewCenterY!.Value : view.NewX).ToString("0.###", CultureInfo.InvariantCulture))
                : guidanceFix.Kind == UnitGuidanceFixKind.CameraMountEnd
                    ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunCheck.Fix.MountCameraOnEndAxis"), guidanceFix.MountAxisName)
                    : OpenVisionLanguageService.T(guidanceFix.Kind switch
                {
                    UnitGuidanceFixKind.Camera => "R5V11.Fix.Camera",
                    UnitGuidanceFixKind.FeedOutside => "R5ZM0.Fix.FeedOutside",
                    UnitGuidanceFixKind.ConfirmRegenerate => "SequenceGeneration.ReviewRegenerate",
                    _ => "R5ZM0.Fix.NgExit"
                });
            var message = WithEditNotice(guidanceFix.Notice);
            void ShowGuidance() => _showActionNotice(message, guidanceLabel, () => _applyGuidanceFix(guidanceFix));
            // Later devices in the same edit can supply a missing exit or camera.
            if (_inBundle) _bundleGuidance = ShowGuidance;
            else ShowGuidance();
        }
        // spec5:1517 R5ZP2: 쓰이지 않은 장치가 있는데 위 단추가 모두 없으면 본문은 "넣지 못한 장치 n개: 이름 (id), …" 한 줄 + [장치별 스텝 표로]만 두고, 전체 글(생성 문장 · 이유 · 안내)은 [자세히 ▾]로 접는다. 상태 줄 · 로그는 위에서 전체 글 그대로 남았다.
        else if (outcome.UnusedHeadline is { } unusedHeadline && outcome.FixAddKind is null && outcome.ClippedUnitId is null && outcome.GuidanceFix is null && _showStepTableNotice is not null)
        {
            var headline = (_noticePrefix ?? string.Empty) + unusedHeadline;
            if (!string.IsNullOrEmpty(noticeSuffix)) headline += " " + noticeSuffix; // NoticeSuffixApplied가 이미 true라 앞머리 · 이어 붙인 문장은 본문에도 둔다.
            _showStepTableNotice(headline, WithEditNotice(string.Join(Environment.NewLine, notices), includePlacements: false), outcome.UnusedTarget);
        }
        else if (robotPresetNotice is not null)
            _showActionNotice?.Invoke(WithEditNotice(string.Empty), null, null);
        else if (removedUnitStepNames is { Count: > 0 } && DeviceRemovalSummary(project, removedUnitStepNames) is { } removalSummary)
            _showActionNotice?.Invoke(WithEditNotice(removalSummary), null, null);
        else if (notices.Count > 0 && (showPaletteNotice || (showRegenerationNotice || _noticePrefix is not null) && outcome.ChangedUnitIds.Count > 0))
            _showActionNotice?.Invoke(WithEditNotice(notices[0]), null, null);
        else if (automaticPaletteUnitId is not null && PaletteKeepNotice(project, automaticPaletteUnitId) is { } keepNotice)
            _showActionNotice?.Invoke(WithEditNotice(keepNotice), null, null);
        else if (editNotice is not null || outcome.PlacementNotices.Count > 0)
            _showActionNotice?.Invoke(WithEditNotice(string.Empty), null, null);

        string WithEditNotice(string text, bool includePlacements = true)
        {
            var lines = new List<string>();
            if (text.Length > 0) lines.Add(text);
            if (editNotice is not null) lines.Add(editNotice);
            if (robotPresetNotice is not null) lines.Add(robotPresetNotice);
            if (includePlacements) lines.AddRange(outcome.PlacementNotices.Select(notice => notice.Text));
            return string.Join(Environment.NewLine, lines);
        }
    }

    private static string? DeviceRemovalSummary(MachineProjectDocument project, IReadOnlyDictionary<string, string[]> removedUnitStepNames)
    {
        var lines = new List<string>();
        foreach (var unit in project.Stations.SelectMany(station => station.Units))
        {
            if (!removedUnitStepNames.TryGetValue(unit.Id, out var before)) continue;
            var after = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unit.Id)?.Steps.Select(step => step.Name).ToArray() ?? [];
            var delta = UnitSequenceGenerationWorkflow.StepChange(before, after, out var details);
            if (details.Length == 0) continue;
            var headline = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SequenceGeneration.Regenerated"), unit.Name);
            lines.Add(headline + delta + details);
        }
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    private static string? PaletteKeepNotice(MachineProjectDocument project, string unitId)
    {
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId);
        if (unit?.SequenceGeneration is not { Enabled: true, Baseline.Count: > 0 } generation
            || project.Sequences.FirstOrDefault(item => item.UnitId == unitId) is not { } sequence) return null;
        var merge = UnitSequenceGenerator.Merge(generation.Baseline, sequence.Steps, generation.Baseline);
        if (merge.EditedFieldCount + merge.ManualStepCount == 0) return null;
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SequenceGeneration.StateKeepHint"),
            merge.EditedFieldCount, merge.ManualStepCount);
    }

    private void AddCameraFromNotice(MachineProjectDocument document, long? revision, string authoredState, string? unitId)
    {
        if (!CanEdit)
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null);
            return;
        }
        bool IsCurrent() => ReferenceEquals(_projectProvider(), document) && revision == _projectRevision?.Invoke() && unitId is not null
            && document.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == unitId)
            && !document.Layouts.SelectMany(layout => layout.Components).Any(part => part.UnitId == unitId && part.Kind == LayoutComponentKind.Camera)
            && new ProjectDocumentStore().SerializeForEvidence(document) == authoredState;
        if (IsCurrent() && !_resolvePendingPlacementDraft()) return;
        if (!IsCurrent())
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("R5V11.StaleCameraFix"), null, null);
            return;
        }
        _addCameraForUnit?.Invoke(unitId!);
    }

    /// <summary>
    /// spec5:1116 R5Z10 [축 범위 안으로 격자 옮기기]: 유닛의 고정 제품 X · Y를 바꾸는 편집 1건. 자동 생성이 켜진 유닛이면 같은 기록에서 시퀀스를 다시 만든다(CommitCore의 자동 생성).
    /// 누른 사이 상태가 바뀌어 옮겨도 잘림이 남으면 바꾸지 않고 알린다. 편집할 수 없는 상태(실행 중 포함)면 false.
    /// </summary>
    internal bool TryMoveClippedGrid(string unitId)
    {
        if (!CanEdit) { _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null); return false; }
        var project = _projectProvider();
        if (UnitSequenceGenerationWorkflow.FitClippedGrid(project, unitId) is not { } move)
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("R5Z10.CannotMove"), null, null);
            return false;
        }

        var editName = OpenVisionLanguageService.T("R5Z10.EditName");
        string? notice = null;
        bool committed;
        using (_history.BeginEdit(editName))
            committed = TryCommitSequenceStateChange(() => notice = UnitSequenceGenerationWorkflow.WriteGridMove(project, unitId, move));
        if (committed && notice is not null) _showActionNotice?.Invoke(notice, null, null);
        return committed;
    }

    /// <summary>
    /// spec5:1105 R5Q1b [유닛 설정] [적용]의 고정 지그 변경(켜짐 · 얹을 곳): 유닛 필드 + (지그를 축에 얹으면) 고정 카메라 옮김 + 자동 생성이 켜진 유닛의 시퀀스 다시 만들기(CommitCore)를 기록 한 건으로 묶는다.
    /// 값이 현재와 같으면 false(변경 없음). 편집할 수 없는 상태(실행 중 포함)면 잠김 알림 뒤 false.
    /// </summary>
    internal bool TryApplyFixedJig(string unitId, bool enabled, string? axisId)
    {
        var name = _projectProvider().Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId)?.Name ?? string.Empty;
        return TryApplyUnitSettings(unitId, name, enabled, null, null, axisId);
    }

    /// <summary>
    /// spec5:1105 R5Q1b [유닛 설정] [적용]: 이름 · 고정 지그(켜짐 · 얹을 곳) · 고정 제품 X · Y를 기록 한 건으로 쓴다(Ctrl+Z 한 번에 이름까지 돌아온다).
    /// x · y가 null이면 바꾸지 않는다(비교에서도 뺀다). 숫자는 0.0005 이내면 같은 값이다. 아무것도 바뀌지 않으면 기록 없이 false.
    /// 알림은 "유닛 설정 적용 · "으로 시작한다(CommitCore가 _noticePrefix를 붙인다).
    /// </summary>
    internal bool TryApplyUnitSettings(string unitId, string name, bool enabled, double? x, double? y, string? axisId, string? receiveFromEdit = null, Func<bool>? confirmRegeneration = null)
    {
        if (!CanEdit) { _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null); return false; }
        var project = _projectProvider();
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId);
        if (unit is null) return false;
        static bool Same(double? current, double? requested) => requested is not { } value || current is { } now && Math.Abs(now - value) <= 0.0005;
        var settingsChanged = !string.Equals(unit.Name, name, StringComparison.Ordinal) || (unit.FixedJigEnabled ?? false) != enabled
            || !string.Equals(unit.FixedJigAxisId, axisId, StringComparison.Ordinal) || !Same(unit.FixedProductX, x) || !Same(unit.FixedProductY, y);
        var receiveChanged = receiveFromEdit is not null && receiveFromEdit != (unit.ReceiveFromUnitId ?? string.Empty);
        if (!settingsChanged && !receiveChanged) return false;
        if (receiveChanged && !UnitSequenceGenerationWorkflow.CanSetReceiveFrom(project, unitId, receiveFromEdit)) return false;
        if (!receiveChanged && confirmRegeneration is not null && !confirmRegeneration()) return false;
        var priorPrefix = _noticePrefix;
        var editName = OpenVisionLanguageService.T("R5Q1b.EditName");
        _noticePrefix = editName + " · ";
        string? notice = null;
        var skipBefore = _skipGeneration;
        // Explicit feed selection keeps the authored sequence and prevents auto-generation from inferring a different source.
        _skipGeneration |= receiveChanged;
        bool committed;
        using (_history.BeginEdit(editName))
        try
        {
            committed = TryCommitSequenceStateChange(() =>
            {
                if (receiveChanged) UnitSequenceGenerationWorkflow.WriteReceiveFrom(project, unit, receiveFromEdit,
                    project.Sequences.Where(sequence => sequence.UnitId == unitId), name);
                if (settingsChanged) notice = UnitSequenceGenerationWorkflow.WriteUnitSettings(project, unitId, name, enabled, x, y, axisId);
            }, receiveChanged ? unit : null, () => notice);
        }
        finally { _skipGeneration = skipBefore; _noticePrefix = priorPrefix; }
        if (!committed) return false;
        // 이름 · 고정 제품 값만 바뀌거나 카메라만 옮기고 시퀀스는 그대로면 CommitCore가 화면을 다시 읽지 않으므로 여기서 같은 방식으로 다시 읽는다(단추 글자 · 유닛 이름 갱신).
        if (LastGenerationOutcome is not { ChangedUnitIds.Count: > 0 })
        {
            var selectedIds = _layout.SelectedItems.Select(item => item.Id).ToArray();
            var primaryId = _layout.SelectedItem?.Id;
            var wasRestoring = _isRestoring;
            _isRestoring = true;
            try
            {
                _markProjectChanged();
                _refreshDefinitionPresentation(primaryId);
                _layout.SelectMany(selectedIds, primaryId);
            }
            finally { _isRestoring = wasRestoring; }
        }

        return true;
    }

    private void Undo()
    {
        if (_disposed)
        {
            return;
        }

        var leaving = _displayRevision?.Invoke();
        if (_history.TryUndo(out var state, _history.CaptureSequences(_projectProvider()), leaving) && state is not null)
        {
            // 시안 undoRedo: 스냅샷을 그대로 되살리므로 Rev도 그 편집 전 값이다. 모르는 기록이면 한 단계 아래로 본다.
            Restore(state, EditNotice("R5E7.UndoneFormat", _history.LastNavigatedName),
                leaving is { } current ? state.DisplayRevision ?? Math.Max(1, current - 1) : null);
        }
        else if (CanEdit)
        {
            NotifyNothing("R5E7.NothingToUndo");
        }
    }

    private void Redo()
    {
        if (_disposed)
        {
            return;
        }

        var leaving = _displayRevision?.Invoke();
        if (_history.TryRedo(out var state, leaving) && state is not null)
        {
            Restore(state, EditNotice("R5E7.RedoneFormat", _history.LastNavigatedName),
                leaving is { } current ? state.DisplayRevision ?? current + 1 : null);
        }
        else if (CanEdit)
        {
            NotifyNothing("R5E7.NothingToRedo");
        }
    }

    private void CopySelection()
    {
        if (_disposed)
        {
            return;
        }

        var definition = _layout.Definition;
        var componentIds = _layout.SelectedItems
            .Where(item => item.Component is not null)
            .Select(item => item.Id)
            .ToArray();
        if (definition is null || componentIds.Length == 0)
        {
            return;
        }

        var copiedCount = _clipboard.Copy(_projectProvider(), definition, componentIds);
        _setStatusMessage($"Copied {copiedCount} layout component(s)");
        _notifyHostCommandsChanged();
    }

    private void DuplicateSelection()
    {
        // spec5:682 이력 이름은 붙여넣기 뒤 선택이 바뀌기 전에 원본 기준으로 정한다. 확정(동기 기록) 호출 동안만 붙인다.
        var sources = _layout.SelectedItems.Where(item => item.Component is not null).Select(item => item.Component!).ToArray();
        var editName = _history.PendingEditName;
        if (sources.Length > 1)
        {
            editName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.EditName.DuplicateMany", "{0}개 장치 복제", "Duplicate {0} devices"), sources.Length);
        }
        else if (sources.Length == 1)
        {
            var name = string.IsNullOrWhiteSpace(sources[0].Name) ? sources[0].Id : sources[0].Name;
            editName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.EditName.Duplicate", "{0} 복제", "Duplicate {0}"), name);
        }

        using (_history.BeginEdit(editName))
        {
            CopySelection();
            PasteSelection(duplicate: true);
        }
    }

    internal (Func<string> Summary, Action? Apply) ReviewArray(int copies, double pitch)
    {
        static string Stale() => OpenVisionLanguageService.T("Layout.Array.Stale");
        if (!CanEdit || _layout.Definition is not { } layout || _layout.SelectionCount != 1 ||
            _layout.SelectedItem?.Component is not { } source) return (Stale, null);

        var project = _projectProvider();
        var store = new ProjectDocumentStore();
        var snapshot = store.Serialize(project);
        var preview = store.Load(snapshot);
        var clipboard = new LayoutComponentClipboard();
        clipboard.Copy(project, layout, [source.Id]);
        var plan = clipboard.PasteArray(preview, preview.Layouts.Single(item => item.Id == layout.Id), copies, pitch);
        if (!plan.IsSuccess)
        {
            var key = plan.ArrayFailure switch
            {
                LayoutArrayFailure.Overlap => "Layout.Array.Overlap",
                LayoutArrayFailure.OutOfRange => "Layout.Array.Range",
                LayoutArrayFailure.InvalidInput => "Layout.Array.Invalid",
                _ => "Layout.Array.Failed"
            };
            return (() => OpenVisionLanguageService.T(key), null);
        }

        var name = source.Name;
        string Summary() => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.Array.Preview"),
            name, copies, plan.ArrayOriginX + pitch, plan.ArrayOriginX + copies * pitch, Environment.NewLine);
        return (Summary, Apply);

        void Apply()
        {
            if (!CanEdit || _layout.SelectionCount != 1 || _layout.SelectedItem?.Component != source ||
                _projectProvider() != project || _layout.Definition != layout || store.Serialize(project) != snapshot)
            {
                _setStatusMessage(Stale());
                return;
            }

            var before = CaptureCurrentState(refresh: true);
            var result = clipboard.PasteArray(project, layout, copies, pitch);
            if (!result.IsSuccess)
            {
                _setStatusMessage(OpenVisionLanguageService.T("Layout.Array.Failed"));
                return;
            }

            using (_history.BeginEdit(OpenVisionLanguageService.T("Layout.Array.Title")))
                FinishPaste(before, layout, result, duplicate: true);
        }
    }

    private void PasteSelection(bool duplicate = false)
    {
        if (_disposed)
        {
            return;
        }

        if (!_clipboard.HasContent || _layout.Definition is not { } targetLayout)
        {
            return;
        }

        var before = CaptureCurrentState();
        var project = _projectProvider();
        var result = _clipboard.Paste(project, targetLayout, duplicate);
        if (!result.IsSuccess)
        {
            _history.Restore(project, before);
            _refreshDefinitionPresentation(null);
            _layout.SelectMany(before.SelectedComponentIds, before.PrimaryComponentId);
            _currentState = before;
            _setStatusMessage("Copied components were not pasted because their definitions were invalid");
            if (result.Error is { } error)
            {
                _log("Layout", $"Paste rejected · {error.Code}: {error.Message}");
            }
            return;
        }

        FinishPaste(before, targetLayout, result, duplicate);
    }

    private void FinishPaste(LayoutAuthoringState before, MachineLayoutDefinition targetLayout, LayoutPasteResult result, bool duplicate)
    {
        _markProjectChanged();
        _updateRunToolAvailability();
        _refreshDefinitionPresentation(null);
        _layout.SelectMany(result.ComponentIds, result.ComponentIds[^1]);
        string? stepNotice = null;
        if (duplicate && _generateSequences is not null) stepNotice = CommitDuplicateWithSequences(before, targetLayout, result.ComponentIds);
        else Commit(before);
        _setStatusMessage($"Pasted {result.ComponentIds.Count} layout component(s)");
        if (stepNotice is not null) _setStatusMessage(stepNotice);
        if (duplicate && SceneViewportInteractionWorkflow.PusherPlacementNotice(targetLayout, result.ComponentIds.ToArray(), 0, 0, pasted: true) is { } pusherNotice) _setStatusMessage(pusherNotice);
        _log("Layout", $"Pasted {result.ComponentIds.Count} component(s) with cloned behavior bindings");
    }

    // 복제 한 번 = 기록 한 건(장치 + 스텝). 센서가 끼면 스텝을 만들지 않는다. 손대지 않은 생성 시퀀스는 CommitCore의 자동 재생성이 다시 만들고,
    // 비어 있는 유닛은 명시 생성, 손댄 시퀀스(생성 켜짐)는 기존 병합이 새 스텝만 붙인다. 돌려주는 값은 알림 문구(없으면 null).
    private string? CommitDuplicateWithSequences(LayoutAuthoringState before, MachineLayoutDefinition layout, IReadOnlyList<string> componentIds)
    {
        var pasted = layout.Components.Where(part => componentIds.Contains(part.Id)).ToList();
        if (pasted.Any(part => part.Kind == LayoutComponentKind.DigitalSensor))
        {
            _skipGeneration = true;
            try { Commit(before); }
            finally { _skipGeneration = false; }
            return OpenVisionLanguageService.T("Layout.Duplicate.SensorNoSteps");
        }

        var project = _projectProvider();
        var units = project.Stations.SelectMany(station => station.Units).ToList();
        var unitIds = pasted.Select(part => part.UnitId).Where(id => !string.IsNullOrEmpty(id)).Distinct().Cast<string>().ToList();
        var oldStepIds = project.Sequences.Where(sequence => unitIds.Contains(sequence.UnitId ?? "")).SelectMany(sequence => sequence.Steps).Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        bool Touched(string id) => !LibraryDefaultSteps.Untouched(project, id);
        bool touched = unitIds.Any(Touched);
        // 자동 생성이 꺼진(손댄) 유닛: 창으로 묻는다. 창 연결이 없으면 예전 동작(알림만).
        var offIds = _chooseTouchedSequence is null ? new List<string>() : unitIds.Where(id => Touched(id) && units.FirstOrDefault(unit => unit.Id == id)?.SequenceGeneration is not { Enabled: true }).ToList();
        if (pasted.Count > 1 && offIds.Count == 0)
        {
            CommitWithoutGeneration(before, CaptureSequences());
            return null;
        }

        var choice = TouchedSequenceChoice.Close;
        if (offIds.Count > 0) choice = _chooseTouchedSequence!(new TouchedSequencePrompt(
            pasted.Where(part => offIds.Contains(part.UnitId ?? "")).Select(part => part.Name).ToList(),
            offIds.Select(id => units.First(unit => unit.Id == id)).Select(unit => (unit.Name, unit.SequenceGeneration is not null)).ToList(),
            offIds.Select(id => FindAnchorStep(project.Sequences.FirstOrDefault(sequence => sequence.UnitId == id)?.Steps)?.Name).OfType<string>().ToList()));
        // 생성 상태가 없고 시퀀스가 비어 있는 유닛은 라이브러리 추가와 같은 생성 경로로 만든다(CommitCore가 마지막 한 유닛을 명시 생성).
        var empty = unitIds.Where(id => units.FirstOrDefault(unit => unit.Id == id) is { SequenceGeneration: null }
            && project.Sequences.FirstOrDefault(sequence => sequence.UnitId == id)?.Steps is not { Count: > 0 } and not [{ Action: SequenceStepAction.Complete }]).ToList();
        var sequenceBefore = CaptureSequences();
        if (choice == TouchedSequenceChoice.AppendSteps)
        {
            foreach (var id in offIds) AppendDefaultSteps(project, id, pasted.Where(part => part.UnitId == id).Select(part => part.Name).ToList());
            var selectedIds = _layout.SelectedItems.Select(item => item.Id).ToArray();
            var primaryId = _layout.SelectedItem?.Id;
            var wasRestoring = _isRestoring;
            _isRestoring = true;
            try
            {
                _markProjectChanged();
                _refreshDefinitionPresentation(primaryId);
                _layout.SelectMany(selectedIds, primaryId);
            }
            finally { _isRestoring = wasRestoring; }
        }

        // 다시 만들기는 기존 유닛 시퀀스 다시 만들기(명시 생성)로 복제와 같은 기록 한 건에 담는다.
        var explicitIds = choice == TouchedSequenceChoice.Regenerate ? empty.Concat(offIds).ToList() : empty;
        foreach (var id in explicitIds.SkipLast(1)) _generateSequences!(id);
        CommitCore(before, explicitIds.Count > 0 ? explicitIds[^1] : null, sequenceBefore, showRegenerationNotice: true);
        _notifyHostCommandsChanged();

        // spec5:1108 R5A2: [닫기]로 장치만 넣은 경우, 스텝에 쓰이지 않는다는 알림에 [지금 순서에 붙이기]를 단다.
        if (choice == TouchedSequenceChoice.Close && offIds.Count > 0 && _showActionNotice is not null)
        {
            var targets = pasted.Where(part => offIds.Contains(part.UnitId ?? "")).Select(part => (part.Id, UnitId: part.UnitId!, part.Name)).ToList();
            _showActionNotice(
                string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5A2.NotUsed2"), string.Join(", ", targets.Select(target => target.Name))),
                OpenVisionLanguageService.T("Layout.Duplicate.Touched.Append"),
                () => AppendNoticeDevices(targets));
            return null;
        }

        if (!touched || (offIds.Count > 0 && choice != TouchedSequenceChoice.AppendSteps)) return null;
        int added = project.Sequences.Where(sequence => unitIds.Contains(sequence.UnitId ?? "")).SelectMany(sequence => sequence.Steps).Count(step => !oldStepIds.Contains(step.Id));
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.Duplicate.KeptSteps"), added);
    }

    // R5A2 알림 [지금 순서에 붙이기]: 장치가 사라졌으면 "장치를 찾지 못했습니다", 실행 중(편집 불가)이면 거절한다. 붙이기는 되돌리기 한 건.
    internal bool AppendNoticeDevices(IReadOnlyList<(string Id, string UnitId, string Name)> targets)
    {
        if (!CanEdit) { _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null); return false; }
        var live = targets.Where(target => _layout.Definition?.Components.Any(part => part.Id == target.Id) == true).ToList();
        if (live.Count == 0) { _showActionNotice?.Invoke(OpenVisionLanguageService.T("R5A2.NotFound2"), null, null); return false; }
        return TryCommitSequenceStateChange(() =>
        {
            var project = _projectProvider();
            foreach (var group in live.GroupBy(target => target.UnitId)) AppendDefaultSteps(project, group.Key, group.Select(target => target.Name).ToList());
            var wasRestoring = _isRestoring;
            _isRestoring = true;
            try
            {
                _markProjectChanged();
                _refreshDefinitionPresentation(_layout.SelectedItem?.Id);
            }
            finally { _isRestoring = wasRestoring; }
        });
    }

    // 복제한 장치마다 [스텝 넣기] 창과 같은 기본 스텝(첫 동작) 하나를 「앵커」 스텝 뒤에 차례로 붙인다(FindAnchorStep).
    // 선형 편집기는 분기 시퀀스를 거절하므로 연결(NextStepId)을 직접 바꾼다(MainViewModel.InsertPusherStepsInNgPath와 같은 방식).
    internal static void AppendDefaultSteps(MachineProjectDocument project, string unitId, IReadOnlyList<string> deviceNames,
        bool skipExistingFeed = false, string? namedFeedPositionId = null)
    {
        if (project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unitId) is not { } sequence) return;
        SequenceStepDefinition? appended = null;
        foreach (var name in deviceNames)
        {
            // R5ZK1 · R5ZT4: 디지털 I/O는 앵커 자리 대신 분기 갈래 · 첫 촬영 앞 규칙을 먼저 본다.
            if (project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.UnitId == unitId && part.Name == name && part.Kind == LayoutComponentKind.DigitalIo) is { } ioPart
                && LibraryDefaultSteps.TryInsertIo(project, sequence, ioPart)) continue;
            var part = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item.UnitId == unitId && item.Name == name);
            if (part is null) continue;
            if (skipExistingFeed && part.Kind == LayoutComponentKind.FeedPosition &&
                sequence.Steps.Any(step => step.Action == SequenceStepAction.FeedUnitWorkpiece)) continue;
            var chain = LibraryDefaultSteps.BuildKindSteps(project, sequence, part);
            if (chain.Count == 0) continue;
            if (part.Id == namedFeedPositionId)
                foreach (var feed in chain.Where(step => step.Action == SequenceStepAction.FeedUnitWorkpiece))
                    feed.TargetId = part.Id;
            var steps = sequence.Steps;

            // 시안 r57SpliceStepsForPart: 「앵커」 스텝 뒤에 붙이고(스텝이 없으면 맨 앞), 다음 장치는 방금 붙인 마지막 스텝 뒤에 이어 붙인다. 분기는 만들지 않는다.
            var anchor = appended ?? FindAnchorStep(steps);
            var tail = chain[^1];
            tail.NextStepId = anchor is null ? steps.FirstOrDefault()?.Id : anchor.NextStepId;
            if (tail.Action == SequenceStepAction.WaitVisionResult)
            {
                if (tail.NextStepId is null) continue;
                tail.FailureStepId = tail.NextStepId;
            }
            if (anchor is not null) anchor.NextStepId = chain[0].Id;
            steps.InsertRange(anchor is null ? 0 : steps.IndexOf(anchor) + 1, chain);
            appended = tail;
        }
    }

    // 시안 r67DefaultAfterStep: 첫 판정 대기(WaitVisionResult) → 첫 센서 · 신호 대기(WaitSignal) → 끝에서 둘째 → 마지막 → 없으면 null(맨 앞).
    // shortcut: wait 앵커는 WaitSignal만, 고정시간 Wait · 축 완료 대기로 넓힐 수 있음, 명세가 넓히면 확장
    // shortcut: 앱의 Wait(고정 시간) · WaitAxisDone은 시안의 wait로 보지 않는다. 시안 wait가 이 둘까지 포함하면 조건을 넓힌다.
    internal static SequenceStepDefinition? FindAnchorStep(IReadOnlyList<SequenceStepDefinition>? steps) =>
        steps is not { Count: > 0 } ? null
        : steps.FirstOrDefault(step => step.Action == SequenceStepAction.WaitVisionResult)
        ?? steps.FirstOrDefault(step => step.Action == SequenceStepAction.WaitSignal)
        ?? (steps.Count >= 2 ? steps[^2] : steps[^1]);

    // shortcut: 이름은 장면에서 고르기 · 관계 셀렉트 4종만 남기고 나머지 편집은 "배치 편집"으로 표시, 다른 편집도 PendingEditName을 채우면 이름이 붙는다
    private static string EditNotice(string formatKey, string? name = null) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(formatKey), name ?? OpenVisionLanguageService.T("R5E7.EditFallback"));

    // displayRevision: 복원 뒤 화면 Rev. 변경 표시(_markProjectChanged)가 Rev를 하나 올린 다음 이 값으로 되돌린다. null이면 올린 값 그대로 둔다.
    internal Func<Action>? PrepareCameraRestore { get; set; }

    private void Restore(LayoutAuthoringState state, string status, long? displayRevision = null)
    {
        _isRestoring = true;
        try
        {
            var project = _projectProvider();
            var refreshCamera = PrepareCameraRestore?.Invoke();
            if (_history.GetPositionOnlyRestore(project, state, _layout) is { } positions)
                _layout.RestoreSelectedPositions(positions, _onDefinitionChanged);
            else
            {
                _history.Restore(project, state);
                _refreshDefinitionPresentation(null);
                _layout.SelectMany(state.SelectedComponentIds, state.PrimaryComponentId);
            }
            refreshCamera?.Invoke();
            _currentState = state with { SequenceJson = null, StationsJson = null, UnitReceiveFrom = null, AutomaticRunJson = null, Inputs = null };
            _markProjectChanged();
            if (displayRevision is { } revision) _restoreDisplayRevision?.Invoke(revision);
            _updateRunToolAvailability();
            _setStatusMessage(status);
            _log("Layout", status);
        }
        finally
        {
            _isRestoring = false;
            _notifyHostCommandsChanged();
        }
    }

    private LayoutAuthoringState CaptureState(bool includeStations = false) =>
        _history.Capture(
            _projectProvider(),
            _layout.SelectedItems.Select(item => item.Id),
            _layout.SelectedItem?.Id,
            includeStations);

    private static void RaiseCanExecuteChanged(ICommand? command)
    {
        if (command is RelayCommand relayCommand)
        {
            relayCommand.RaiseCanExecuteChanged();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _layout.PropertyChanged -= OnLayoutPropertyChanged;
        _layout.DefinitionChanged -= OnLayoutDefinitionChanged;
        InvalidateCommands();
    }
}
