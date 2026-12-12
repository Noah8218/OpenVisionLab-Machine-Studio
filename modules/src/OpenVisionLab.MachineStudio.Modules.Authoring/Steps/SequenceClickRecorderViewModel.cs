using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SequenceRecordedActionOption(string Caption, int Value);

public sealed class SequenceRecordedDraftEntry : ViewModelBase
{
    private SequenceRecordedActionOption _action;
    private string _targetText;

    internal SequenceRecordedDraftEntry(LayoutComponentDefinition part, SequenceDraftAction[] actions, double? target)
    {
        ComponentId = part.Id;
        Name = part.Name;
        Actions = actions.Select(action => new SequenceRecordedActionOption(SequenceDraftActions.Caption(action), (int)action)).ToArray();
        _action = Actions[0];
        _targetText = target?.ToString("0.######", CultureInfo.CurrentCulture) ?? string.Empty;
    }

    public string ComponentId { get; }
    public string Name { get; }
    public IReadOnlyList<SequenceRecordedActionOption> Actions { get; }
    public SequenceRecordedActionOption SelectedAction
    {
        get => _action;
        set { if (value is not null && SetProperty(ref _action, value)) OnPropertyChanged(nameof(HasMoveTarget)); }
    }
    public bool HasMoveTarget => _action.Value == (int)SequenceDraftAction.MoveWait;
    public string TargetText { get => _targetText; set => SetProperty(ref _targetText, value ?? string.Empty); }
    internal SequenceDraftAction Action => (SequenceDraftAction)_action.Value;
}

/// <summary>Pending scene clicks belong to the original unit and recipe snapshot until review, cancellation, or a confirmed replacement.</summary>
public sealed class SequenceClickRecorderViewModel : ViewModelBase
{
    private readonly SequenceEditorViewModel _editor;
    private readonly Func<bool> _canRecord;
    private readonly ProjectDocumentStore _store = new();
    private MachineProjectDocument? _project;
    private SequenceDefinition? _sequence;
    private string? _source;
    private long _sourceRevision;
    private string _status = string.Empty;

    internal SequenceClickRecorderViewModel(SequenceEditorViewModel editor, Func<bool> canRecord)
    {
        _editor = editor;
        _canRecord = canRecord;
        OpenCommand = new RelayCommand(_ =>
        {
            if (IsActive) ReviewRequested?.Invoke();
            else if (!Start()) Notify?.Invoke(Status);
        });
        ChooseDeviceCommand = new RelayCommand(_ =>
        {
            if (IsActive && ChooseDevice?.Invoke(Candidates) is { } part) TryConsumeSceneClick(part);
        });
        UndoCommand = new RelayCommand(_ => { if (IsActive && Entries.Count > 0) Entries.RemoveAt(Entries.Count - 1); },
            _ => IsActive && Entries.Count > 0);
        CancelCommand = new RelayCommand(_ => RequestCancel(), _ => IsActive);
        RemoveCommand = new RelayCommand(item => { if (item is SequenceRecordedDraftEntry row) Entries.Remove(row); });
        Entries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ButtonText));
            CommandManager.InvalidateRequerySuggested();
        };
    }

    public bool IsActive => _project is not null;
    public ObservableCollection<SequenceRecordedDraftEntry> Entries { get; } = [];
    public ICommand UndoCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand ChooseDeviceCommand { get; }
    public string ButtonText => IsActive
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Record.Pending"), Entries.Count)
        : OpenVisionLanguageService.T("Seq.Record.Start");
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    internal SequenceEditorViewModel Editor => _editor;

    /// <summary>
    /// 시안 r47RecordCancel: 미적용 기록이 있을 때 [취소]가 "클릭 기록을 취소할까요?"를 묻는다. 인자는 버릴 기록 수이고 true면 버린다.
    /// 비어 있으면(화면 없는 시험) 묻지 않고 버린다.
    /// </summary>
    internal Func<int, bool>? ConfirmDiscard { get; set; }
    internal Action? ReviewRequested { get; set; }
    internal Action<string>? Notify { get; set; }
    internal Func<IReadOnlyList<LayoutComponentDefinition>, LayoutComponentDefinition?>? ChooseDevice { get; set; }

    /// <summary>
    /// 시안 r47RecordStart: 기록을 시작하면 장면 도구를 선택 도구로 돌린다. 이동 도구에서는 누를 때(끌기 준비)와 뗄 때 고르기가 두 번 와서
    /// 장치 한 번 클릭이 두 번 기록됐다.
    /// </summary>
    internal Action? Started { get; set; }
    internal IReadOnlyList<LayoutComponentDefinition> Candidates =>
        _sequence?.UnitId is { } unit && _project is { } project
            ? SequenceDraftActions.Parts(project, unit).Where(part => SequenceDraftActions.Options(part.Kind).Length > 0).ToArray()
            : [];

    internal bool Start()
    {
        if (IsActive) return true;
        if (!_canRecord() || !_editor.CanOpenSequenceDraft() || _editor.SelectedSequence is not { UnitId: { Length: > 0 } unit } sequence ||
            !SequenceDraftActions.Parts(_editor.Project, unit).Any(part => SequenceDraftActions.Options(part.Kind).Length > 0))
        {
            Status = OpenVisionLanguageService.T("Seq.Record.SelectUnit");
            return false;
        }
        _project = _editor.Project;
        _sequence = sequence;
        _source = _store.Serialize(_project);
        _sourceRevision = _editor.DraftRevision;
        Status = OpenVisionLanguageService.T("Seq.Record.SceneHint");
        NotifyActivation();
        Started?.Invoke();
        return true;
    }

    internal bool TryConsumeSceneClick(LayoutComponentDefinition part)
    {
        if (!IsActive) return false;
        if (!CanContinue()) return true;
        if (part.UnitId != _sequence!.UnitId)
        {
            Status = OpenVisionLanguageService.T("Seq.Record.ForeignUnit");
            return true;
        }
        if (Entries.Count >= 160)
        {
            Status = OpenVisionLanguageService.T("Seq.Record.Limit");
            return true;
        }
        var actions = SequenceDraftActions.Options(part.Kind);
        if (actions.Length == 0)
        {
            Status = OpenVisionLanguageService.T("Seq.Record.Unsupported");
            return true;
        }
        var axis = _project!.Axes.FirstOrDefault(item => item.Id == part.BehaviorBindingId);
        Entries.Add(new(part, actions, axis?.HomePosition));
        Status = OpenVisionLanguageService.T("Seq.Record.SceneHint");
        return true;
    }

    internal bool TryReview(string? anchorId, SequenceInsertBranchPath path, out SequenceDraftInsertion? plan, out string error)
    {
        plan = null;
        if (!CanContinue())
        {
            error = Status;
            return false;
        }
        if (_sequence!.Steps.Any(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)) && anchorId is null)
        {
            error = OpenVisionLanguageService.T("Seq.Insert.AnchorRequired");
            return false;
        }
        var steps = new List<SequenceStepDefinition>();
        foreach (var row in Entries)
        {
            var component = Candidates.FirstOrDefault(part => part.Id == row.ComponentId);
            var numeric = row.HasMoveTarget && NumericExpression.TryEvaluate(row.TargetText, out var goal) ? goal : (double?)null;
            var built = component is null ? [] : SequenceDraftActions.Build(_project!, component, row.Action, numeric);
            if (built.Count == 0)
            {
                error = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Record.InvalidAction"), row.Name);
                return false;
            }
            steps.AddRange(built);
        }
        return SequenceDraftInsertion.TryCreate(_project!, _sequence, anchorId, path, steps, out plan, out error, _sourceRevision);
    }

    internal bool Apply(SequenceDraftInsertion plan)
    {
        if (!CanContinue() || !_editor.TryApplySequenceDraft(plan, OpenVisionLanguageService.T("Seq.Record.EditName"), OpenVisionLanguageService.T("Seq.Record.Applied"))) return false;
        Cancel();
        return true;
    }

    /// <summary>하단 도크 [기록 취소]. 미적용 기록이 있으면 먼저 확인하고, [계속 기록]이면 그대로 둔다.</summary>
    internal void RequestCancel()
    {
        if (!IsActive) return;
        if (Entries.Count > 0 && ConfirmDiscard?.Invoke(Entries.Count) == false) return;
        Cancel();
    }

    internal void Cancel()
    {
        _project = null;
        _sequence = null;
        _source = null;
        Entries.Clear();
        Status = string.Empty;
        NotifyActivation();
    }

    private bool CanContinue()
    {
        if (!IsActive) return false;
        if (!_canRecord())
        {
            Status = OpenVisionLanguageService.T("Shell.EditLockedToast");
            return false;
        }
        if (!ReferenceEquals(_editor.Project, _project) || !ReferenceEquals(_editor.SelectedSequence, _sequence) || _editor.DraftRevision != _sourceRevision ||
            _store.Serialize(_project!) != _source)
        {
            Status = OpenVisionLanguageService.T("Seq.Record.Stale");
            return false;
        }
        return true;
    }

    private void NotifyActivation()
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(ButtonText));
        CommandManager.InvalidateRequerySuggested();
    }
}
