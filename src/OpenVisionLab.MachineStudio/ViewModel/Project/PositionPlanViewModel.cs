using System.Globalization;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class PositionPlanViewModel : ViewModelBase
{
    private readonly MachineProjectDocument _project;
    private readonly string _session;
    private SimulationSnapshot _snapshot;
    private long _revision;
    private string _source = "";
    private string _position = "";
    private string _approach = "";
    private string _retract = "";
    private string _status = "";
    private bool _insertPath;
    private bool _concurrent;
    private bool _updateMoves = true;
    private bool _applied;
    private bool _hasUnreviewedChanges;
    private bool _restoringSelection;
    private bool _sending;
    private PlanSequence? _sequence;
    private PlanAnchor? _anchor;
    private PlanFrame? _frame;
    private Action? _commit;

    public PositionPlanViewModel(MainViewModel main)
    {
        Main = main;
        _project = main.CurrentProject;
        _session = main._projectLifecycle.SessionId;
        _snapshot = main._simulationSession.Engine.CurrentSnapshot;
        CaptureCommand = new(_ => Capture());
        RecordAndEditCommand = new(_ => RecordAndEditAsync(), _ => Manual && !Sending, _ => Status = T("Unavailable"));
        LoadCommand = new(_ => Load(), _ => ExistingPosition is not null);
        ReviewCommand = new(_ => Review());
        CancelCommand = new(_ => Reset());
        ApplyCommand = new(_ => Apply(), _ => _commit is not null && Editable);
        UndoCommand = new(_ => Undo(), _ => _applied && Editable && Main.UndoLayoutEditCommand.CanExecute(null));
        Reset();
    }

    public MainViewModel Main { get; }
    public SceneSnapshotStore Preview { get; } = new();
    public IReadOnlyList<PlanAxis> Axes { get; private set; } = [];
    public IReadOnlyList<string> Registered { get; private set; } = [];
    public string? ExistingPosition { get; set; }
    public string Position { get => _position; set { if (SetProperty(ref _position, value)) Changed(); } }
    public string Approach { get => _approach; set { if (SetProperty(ref _approach, value)) Changed(); } }
    public string Retract { get => _retract; set { if (SetProperty(ref _retract, value)) Changed(); } }
    public bool InsertPath { get => _insertPath; set { if (SetProperty(ref _insertPath, value)) Changed(); } }
    public bool Concurrent { get => _concurrent; set { if (SetProperty(ref _concurrent, value)) Changed(); } }
    public bool UpdateMoves { get => _updateMoves; set { if (SetProperty(ref _updateMoves, value)) Changed(); } }
    public bool Applied => _applied;
    public bool Editing => !_applied && !Sending;
    public bool Sending => _sending;
    public bool Manual => Main.IsRunMode && Main._simulationSession.Engine.CurrentSnapshot.ControlOwner == SimulationControlOwner.Manual;
    public IReadOnlyList<PlanSequence> Sequences { get; private set; } = [];
    public PlanSequence? Sequence
    {
        get => _sequence;
        set
        {
            if (_restoringSelection || !SetProperty(ref _sequence, value)) return;
            OnPropertyChanged(nameof(Anchors));
            Anchor = Anchors.FirstOrDefault();
            Changed();
        }
    }
    public IReadOnlyList<PlanAnchor> Anchors => Sequence?.Anchors ?? [];
    public PlanAnchor? Anchor { get => _anchor; set { if (!_restoringSelection && SetProperty(ref _anchor, value)) Changed(); } }
    public IReadOnlyList<PlanFrame> Frames { get; private set; } = [];
    public PlanFrame? Frame
    {
        get => _frame;
        set
        {
            if (!SetProperty(ref _frame, value)) return;
            ShowFrame(value?.Positions);
            OnPropertyChanged(nameof(PreviewItem));
            OnPropertyChanged(nameof(PreviewLinks));
        }
    }
    // 미리보기만 강조한다. 편집 장면의 선택 장치와 표시 범위는 바꾸지 않는다.
    public LayoutItem? PreviewItem
    {
        get
        {
            if (Frame is null) return null;
            var matches = Main.Layout.SceneItems.Where(item =>
                item.Kind is LayoutItemKind.LinearStage or LayoutItemKind.RotaryStage or LayoutItemKind.Axis &&
                Frame.AxisIds.Contains(item.BehaviorBindingId ?? item.Id)).Take(2).ToArray();
            return matches is [var match] ? match : null;
        }
    }
    public string PreviewLinks => Frame?.Links ?? "";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public int ChangedPositionCount { get; private set; }
    public int ChangedMoveCount { get; private set; }
    public bool IsReviewSuggested => _hasUnreviewedChanges && Editable;
    public string ImpactHeading { get; private set; } = "";
    public string ReadinessHeading => T(Frames.Count > 0 ? "Readiness" : "CurrentPath");
    public string Impact { get; private set; } = "";
    public string Readiness { get; private set; } = "";
    public RelayCommand CaptureCommand { get; }
    public AsyncRelayCommand RecordAndEditCommand { get; }
    public RelayCommand LoadCommand { get; }
    public RelayCommand ReviewCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand UndoCommand { get; }

    private bool CurrentRecipe => Main.CurrentProject == _project && _session == Main._projectLifecycle.SessionId &&
        _revision == Main._projectLifecycle.Revision && Main.CanNavigateSequenceUnits &&
        !Main.HasPendingPropertyInput && !Main.SequenceEditor.HasPendingStepDraft && (!Main.HasActiveSimulationRun || Manual) &&
        !Main._simulationSession.RunControl.IsBusy && !Main.IsValidationBusy &&
        !Main.IsStationUnitEditorOpen && !Main.IsBulkMoveEditorOpen && !Main.Layout.IsHintPicking && !Main.Layout.IsHintDragging &&
        Main.Layout.SelectedComponentEditor?.Teaching?.IsBatchReview != true;
    private bool Editable => CurrentRecipe && !Sending && !Main.HasActiveSimulationRun && Main.IsSceneEditable && !Main.IsEditLockedByRun &&
        Main._layoutAuthoring.CanApplyDefinitionChange;

    private string Source() => JsonSerializer.Serialize(new { _project.Axes, _project.Sequences });
    private string AxisName(string id) => ScreenNames.AxisName(_project, id) is { Length: > 0 } name && name != id
        ? name : T("Axis", _project.Axes.FindIndex(axis => axis.Id == id) + 1);

    private void Reset()
    {
        _revision = Main._projectLifecycle.Revision;
        _source = Source();
        _applied = _insertPath = _concurrent = false;
        _updateMoves = true;
        Registered = _project.Axes.SelectMany(axis => (axis.TeachingPositions ?? []).Keys).Distinct().ToArray();
        _position = _project.Sequences.SelectMany(item => item.Steps).FirstOrDefault(step =>
            step.Action == SequenceStepAction.MoveAxis && Registered.Contains(step.TeachingPositionName))?.TeachingPositionName ?? T("Inspect");
        _approach = T("Approach");
        _retract = T("Retract");
        ExistingPosition = Registered.Contains(_position) ? _position : Registered.FirstOrDefault();
        Sequences = _project.Sequences.Select(sequence => new PlanSequence(sequence.Id, ScreenNames.Sequence(_project, sequence.Id),
            [new PlanAnchor(null, T("Front")), .. sequence.Steps.Where(step => step.Action is not
                (SequenceStepAction.None or SequenceStepAction.Complete or SequenceStepAction.BranchInspection or
                 SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange or SequenceStepAction.Loop))
                .Select(step => new PlanAnchor(step.Id, ScreenNames.Step(sequence, step.Id)))])).ToArray();
        _sequence = Sequences.FirstOrDefault(item => item.Id == Main.SequenceEditor.SelectedSequence?.Id) ?? Sequences.FirstOrDefault();
        _anchor = Anchors.FirstOrDefault(item => item.Id == Main.SequenceEditor.SelectedStep?.Id) ?? Anchors.FirstOrDefault();
        LoadRows(showChanges: false);
        // ItemsSource를 바꾸면 ComboBox가 먼저 선택을 비운다. 이 알림이 복원할 시퀀스와 삽입 기준을 지우지 않도록 한다.
        _restoringSelection = true;
        try
        {
            RaiseAllPropertiesChanged();
            OnPropertyChanged(nameof(Sequence));
            OnPropertyChanged(nameof(Anchor));
        }
        finally { _restoringSelection = false; }
    }

    private void Load()
    {
        if (ExistingPosition is null || _applied) return;
        Position = ExistingPosition;
        LoadRows(showChanges: true);
        OnPropertyChanged(nameof(Axes));
    }

    private void LoadRows(bool showChanges)
    {
        Axes = _project.Axes.Select(axis =>
        {
            var current = Current(_snapshot, axis);
            var row = new PlanAxis(axis, AxisName(axis.Id), current,
                new PlanPoint(T("Approach"), axis, Approach, axis.HomePosition),
                new PlanPoint(T("Inspect"), axis, Position, current ?? axis.HomePosition),
                new PlanPoint(T("Retract"), axis, Retract, axis.HomePosition));
            row.PropertyChanged += (_, _) => Changed();
            foreach (var point in row.Points) point.PropertyChanged += (_, _) => Changed();
            return row;
        }).ToArray();
        if (showChanges) Changed();
        else
        {
            // 처음 열거나 취소했을 때 기존 등록값과 스텝의 차이를 새 편집으로 표시하지 않는다.
            InvalidateReview();
            Status = "";
            ChangedPositionCount = ChangedMoveCount = 0;
            Impact = Axes.Count == 0 ? "" : T("ImpactHint");
            NotifyReview(T("Impact"));
        }
        ShowFrame(null);
        if (Axes.Count == 0) Status = T("NoAxis");
        else if (Manual) Status = T("Manual");
        else if (!Editable) Status = T("Locked");
    }

    private double? Current(SimulationSnapshot snapshot, VirtualAxisDefinition axis) =>
        Main.AreSimulationObservationsCurrent && snapshot.ProjectId == _project.Id &&
        snapshot.Axes.FirstOrDefault(item => item.Id == axis.Id) is
            { State: AxisState.Idle or AxisState.Stopped, Velocity: 0, DriveAlarmActive: false } value &&
        TeachingPath.InRange(axis, value.Position) ? value.Position : null;

    private void Capture()
    {
        if (_applied) return;
        var snapshot = Main._simulationSession.Engine.CurrentSnapshot;
        var selected = Axes.Where(row => row.Included).Select(row => (row, value: Current(snapshot, row.Axis))).ToArray();
        if (!Editable || selected.Length == 0 || selected.Any(entry => entry.value is null))
        {
            Status = T("Unavailable");
            return;
        }
        foreach (var (row, value) in selected) row.Inspect.Target = Number(value!.Value);
        Status = T("Captured", selected.Length);
    }

    internal async Task RecordAndEditAsync()
    {
        if (!Manual || Sending || !CurrentRecipe) return;
        var snapshot = Main._simulationSession.Engine.CurrentSnapshot;
        var selected = Axes.Where(row => row.Included).Select(row => (row, value: Current(snapshot, row.Axis))).ToArray();
        if (selected.Length == 0 || selected.Any(entry => entry.value is null) || snapshot.AutomaticRun.IsActive ||
            snapshot.Sequences.Any(sequence => sequence.Status == OpenVisionLab.Machine.Sequence.Runtime.SequenceExecutionStatus.Running))
        {
            Status = T("Unavailable");
            return;
        }
        _sending = true;
        OnPropertyChanged(nameof(Editing));
        try
        {
            Status = T("Unavailable");
            if (!await Main.ManualEquipment.PauseInspectorControlAsync() || !CurrentRecipe || !Manual) return;
            var paused = Main._simulationSession.Engine.CurrentSnapshot;
            if (paused.RunMode != SimulationRunMode.Paused || paused.RuntimeGeneration != snapshot.RuntimeGeneration ||
                selected.Any(entry => Current(paused, entry.row.Axis) != entry.value)) return;
            foreach (var (row, value) in selected) row.Inspect.Target = Number(value!.Value);
            await Main.BeginDesignModeTransitionAsync(new(paused.ProjectId, paused.RuntimeGeneration));
            if (!CurrentRecipe || !Main.IsSceneEditable) { Status = T("Locked"); return; }
            _snapshot = Main._simulationSession.Engine.CurrentSnapshot;
            Status = T("Captured", selected.Length);
        }
        finally
        {
            _sending = false;
            OnPropertyChanged(nameof(Editing));
            OnPropertyChanged(nameof(IsReviewSuggested));
            OnPropertyChanged(nameof(Manual));
            RecordAndEditCommand.RaiseCanExecuteChanged();
        }
    }

    private void Changed()
    {
        if (_applied) return;
        Status = "";
        InvalidateReview();
        var draft = ReadDraft(out var error);
        if (draft is null) Impact = error;
        else if (InsertPath) Impact += Environment.NewLine + T("CheckInsert");
        NotifyReview(draft is null ? T("CheckInput") : null,
            hasUnreviewedChanges: draft is not null && (ChangedPositionCount > 0 || ChangedMoveCount > 0 || InsertPath));
    }

    private void InvalidateReview()
    {
        // 입력만 바뀌는 동안에는 원본 경로를 다시 검사하거나 미리보기를 만들 필요가 없다.
        if (Frames.Count > 0 || Readiness.Length == 0)
            Readiness = Issues(_project.Axes, _project.Sequences);
        _commit = null;
        Frame = null;
        Frames = [];
    }

    private void NotifyReview(string? heading = null, bool hasUnreviewedChanges = false)
    {
        _hasUnreviewedChanges = hasUnreviewedChanges;
        OnPropertyChanged(nameof(IsReviewSuggested));
        ImpactHeading = heading ?? T(Applied ? "AppliedCount" : Frames.Count > 0 ? "ReviewCount" : "DraftCount",
                ChangedPositionCount, ChangedMoveCount);
        OnPropertyChanged(nameof(Frames));
        OnPropertyChanged(nameof(Impact));
        OnPropertyChanged(nameof(ChangedPositionCount));
        OnPropertyChanged(nameof(ChangedMoveCount));
        OnPropertyChanged(nameof(ImpactHeading));
        OnPropertyChanged(nameof(Readiness));
        OnPropertyChanged(nameof(ReadinessHeading));
        ApplyCommand.RaiseCanExecuteChanged();
        UndoCommand.RaiseCanExecuteChanged();
    }

    // 원본의 인덱스는 검토할 때 같은 순서로 복사한 시퀀스에만 사용한다.
    private sealed record MoveChange(int SequenceIndex, int StepIndex, double Target);
    private sealed record PointChange(PlanAxis Row, string Name, double Target, TeachingMotionProfile Profile);
    private sealed record Draft(string[] Names, List<PointChange> Points, List<MoveChange> Moves);

    private Draft? ReadDraft(out string error)
    {
        ChangedPositionCount = ChangedMoveCount = 0;
        Impact = "";
        var selected = Axes.Where(row => row.Included).ToArray();
        string[] names = InsertPath ? [Approach.Trim(), Position.Trim(), Retract.Trim()] : [Position.Trim()];
        if (selected.Length == 0)
        {
            error = Axes.Count == 0 ? T("NoAxis") : T("Select");
            return null;
        }
        if (names.Any(name => name.Length is 0 or > 60 || name.Contains(';') || name.Contains('=')) ||
            names.Distinct().Count() != names.Length)
        {
            error = T("InvalidName");
            return null;
        }

        var points = new List<PointChange>();
        var moves = new List<MoveChange>();
        var details = new List<string>();
        var targets = new Dictionary<(string Axis, string Position), PointChange>();
        foreach (var row in selected)
        {
            var axis = row.Axis;
            for (int n = 0; n < names.Length; n++)
            {
                string name = names[n];
                var point = InsertPath ? row.Points[n] : row.Inspect;
                if (!point.TryRead(axis, out double target, out var profile))
                {
                    error = T("InvalidPoint", row.Name, name, row.Limits,
                        $"{axis.MaxVelocity} {point.VelocityUnit}", $"{axis.MaxAcceleration} {point.AccelerationUnit}", point.LengthUnit);
                    return null;
                }

                var entry = new PointChange(row, name, target, profile);
                targets[(axis.Id, name)] = entry;
                double previous = 0;
                bool exists = axis.TeachingPositions?.TryGetValue(name, out previous) == true;
                var priorProfile = axis.TeachingProfiles?.GetValueOrDefault(name);
                if (!exists || previous != target || priorProfile != profile)
                    points.Add(entry);
                string position = exists && previous == target ? Number(target)
                    : $"{(exists ? Number(previous) : "—")} → {Number(target)}";
                details.Add($"{row.Name} · {name}   {position} {point.LengthUnit}");
                if (priorProfile != profile)
                    details.Add(T("Profile", priorProfile is null ? T("Default") : Profile(priorProfile, point), Profile(profile, point)));
            }
        }

        for (int i = 0; UpdateMoves && i < _project.Sequences.Count; i++)
        {
            var sequence = _project.Sequences[i];
            for (int j = 0; j < sequence.Steps.Count; j++)
            {
                var step = sequence.Steps[j];
                if (step.Action != SequenceStepAction.MoveAxis || !string.IsNullOrWhiteSpace(step.MaterialPositionId) ||
                    step.TeachingPositionName is not { } name || !targets.TryGetValue((step.TargetId, name), out var point))
                    continue;
                if (double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var goal) &&
                    goal == point.Target) continue;
                if (!TeachingPath.IsMoveInRange(point.Row.Axis, point.Target, step, sequence.Steps))
                {
                    error = $"{ScreenNames.Sequence(_project, sequence.Id)} · {ScreenNames.Step(sequence, step.Id)} · {T("OutOfRange")}";
                    return null;
                }

                moves.Add(new MoveChange(i, j, point.Target));
                details.Add($"  {ScreenNames.Sequence(_project, sequence.Id)} · {ScreenNames.Step(sequence, step.Id)}   {step.Parameter} → {Number(point.Target)} {point.Row.Inspect.LengthUnit}");
            }
        }

        if (!UpdateMoves) details.Add(T("KeepTargets"));
        ChangedPositionCount = points.Count;
        ChangedMoveCount = moves.Count;
        Impact = string.Join(Environment.NewLine, details);
        error = "";
        return new Draft(names, points, moves);
    }

    private void Review()
    {
        if (_applied) return;
        InvalidateReview();
        if (!Editable || _source != Source())
        {
            Impact = T("Locked");
            ChangedPositionCount = ChangedMoveCount = 0;
            Status = "";
            NotifyReview(T("CheckInput"));
            return;
        }
        var draft = ReadDraft(out var error);
        if (draft is null)
        {
            Impact = error;
            Status = "";
            NotifyReview(T("CheckInput"));
            return;
        }

        string[] names = draft.Names;
        var proposed = new List<VirtualAxisDefinition>();
        foreach (var row in Axes.Where(row => row.Included))
        {
            var axis = JsonSerializer.Deserialize<VirtualAxisDefinition>(JsonSerializer.Serialize(row.Axis))!;
            foreach (var point in draft.Points.Where(point => point.Row == row))
            {
                (axis.TeachingPositions ??= [])[point.Name] = point.Target;
                (axis.TeachingProfiles ??= [])[point.Name] = point.Profile;
            }
            proposed.Add(axis);
        }
        var sequences = JsonSerializer.Deserialize<List<SequenceDefinition>>(JsonSerializer.Serialize(_project.Sequences))!;
        var changedSequences = new HashSet<int>();
        foreach (var move in draft.Moves)
        {
            sequences[move.SequenceIndex].Steps[move.StepIndex].Parameter = move.Target.ToString("R", CultureInfo.InvariantCulture);
            changedSequences.Add(move.SequenceIndex);
        }

        if (InsertPath)
        {
            int index = sequences.FindIndex(item => item.Id == Sequence?.Id);
            if (index < 0 || Anchor is null || !Anchors.Contains(Anchor) ||
                !TeachingPath.Insert(sequences[index], Anchor.Id, proposed, names, Concurrent,
                    (id, name) => name is null ? T("Wait", AxisName(id)) : $"{AxisName(id)} · {name}", out var capture) ||
                new SequenceCompiler().Compile(sequences[index], new SequenceAuthoringTargetCatalog().BuildCompilationTargets(_project)).Errors.Count != 0)
            {
                NotifyReview();
                Status = T("InvalidSequence");
                return;
            }
            changedSequences.Add(index);
            Impact = $"{Sequence!.Label} · {Anchor.Label} · {T(Concurrent ? "Together" : "Serial")}{Environment.NewLine}" +
                $"{string.Join(" → ", names)} · {(capture is null ? T("MovesOnly") : ScreenNames.Step(sequences[index], capture.Id))}{Environment.NewLine}" + Impact;
        }
        var candidates = _project.Axes.Select(axis => proposed.FirstOrDefault(item => item.Id == axis.Id) ?? axis).ToArray();
        Readiness = Issues(candidates, sequences);
        Frames = BuildFrames(proposed, names, draft.Moves);
        NotifyReview();
        Frame = Frames.FirstOrDefault();
        if (draft.Points.Count > 0 || changedSequences.Count > 0)
        {
            _commit = () =>
            {
                foreach (var axis in proposed)
                {
                    var original = _project.Axes.Single(item => item.Id == axis.Id);
                    original.TeachingPositions = axis.TeachingPositions;
                    original.TeachingProfiles = axis.TeachingProfiles;
                }
                // ReloadSequencesIfReplaced raises DefinitionChanged. Keep the owning sequence so the edit has one revision.
                foreach (int index in changedSequences) _project.Sequences[index].Steps = sequences[index].Steps;
            };
            Status = T("Reviewed");
            ApplyCommand.RaiseCanExecuteChanged();
        }
        else Status = T("Unchanged");
    }

    private void Apply()
    {
        if (_commit is null) return;
        if (!Editable || _source != Source() || !Main._layoutAuthoring.TryCommitSequenceEdit(_commit,
                T("History", ChangedPositionCount, ChangedMoveCount)))
        {
            Changed();
            Status = T("Locked");
            return;
        }
        _commit = null;
        _applied = true;
        Main.MarkProjectChanged();
        Main.RefreshDefinitionPresentation(Main.Layout.SelectedItem?.Id);
        Main.InvalidateCommands();
        _source = Source();
        _revision = Main._projectLifecycle.Revision;
        Status = T("Applied");
        OnPropertyChanged(nameof(Editing));
        NotifyReview();
    }

    private void Undo()
    {
        if (!_applied || !Editable || _source != Source() || !Main.UndoLayoutEditCommand.CanExecute(null)) return;
        Main.UndoLayoutEditCommand.Execute(null);
        Reset();
        Status = T("Undone");
    }

    private IReadOnlyList<PlanFrame> BuildFrames(List<VirtualAxisDefinition> axes, string[] names, IReadOnlyList<MoveChange> moves)
    {
        var frames = new List<PlanFrame>();
        Dictionary<string, double> positions = [];
        foreach (var name in names)
        {
            var labels = new List<string>();
            var axisIds = new List<string>();
            foreach (var axis in axes)
            {
                var value = axis.TeachingPositions![name];
                positions[axis.Id] = value;
                labels.Add($"{AxisName(axis.Id)} {Number(value)} {AxisDisplay.Unit(axis)}");
                axisIds.Add(axis.Id);
                if (Concurrent && InsertPath && axis != axes[^1]) continue;
                var links = new List<string>();
                foreach (var move in moves)
                {
                    var sequence = _project.Sequences[move.SequenceIndex];
                    var step = sequence.Steps[move.StepIndex];
                    if (step.TeachingPositionName == name && axisIds.Contains(step.TargetId))
                        links.Add($"{ScreenNames.Sequence(_project, sequence.Id)} · {ScreenNames.Step(sequence, step.Id)}");
                }
                frames.Add(new($"{frames.Count + 1}. {name} · {string.Join(" / ", labels)}",
                    new Dictionary<string, double>(positions), axisIds.ToArray(), string.Join(Environment.NewLine, links)));
                axisIds.Clear();
                labels.Clear();
            }
        }
        return frames;
    }

    private void ShowFrame(IReadOnlyDictionary<string, double>? positions)
    {
        var axes = Axes.Select(row => new AxisSnapshot(row.Axis.Id, row.Name, AxisState.Idle,
            positions?.GetValueOrDefault(row.Axis.Id, row.Current ?? row.Axis.HomePosition) ?? row.Current ?? row.Axis.HomePosition, 0));
        Preview.Publish(new SimulationSnapshot(TimeSpan.Zero, 0, _snapshot.RunMode, _snapshot.ControlOwner, 1, axes, 0, [], []));
    }

    private string Issues(IEnumerable<VirtualAxisDefinition> axes, IEnumerable<SequenceDefinition> sequences)
    {
        var issues = TeachingPath.Inspect(axes, sequences).Select(issue =>
        {
            var step = issue.Sequence is { } sequence && issue.StepId is { } id
                ? $"{ScreenNames.Sequence(_project, sequence.Id)} · {ScreenNames.Step(sequence, id)} · " : "";
            return $"{step}{AxisName(issue.AxisId)} · {issue.Position ?? "—"} · {T(issue.Problem.ToString())}";
        }).ToList();
        return issues.Count == 0 ? T("NoIssues") : string.Join(Environment.NewLine, issues);
    }

    private static string Profile(TeachingMotionProfile profile, PlanPoint point) =>
        $"{Number(profile.Velocity)} {point.VelocityUnit} · {Number(profile.Acceleration)} {point.AccelerationUnit} · ±{Number(profile.Tolerance)} {point.LengthUnit}";
    private static string Number(double value) => value.ToString("R", CultureInfo.CurrentCulture);
    private static string T(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("PositionPlan." + key), args);
}

internal sealed record PlanSequence(string Id, string Label, IReadOnlyList<PlanAnchor> Anchors);
internal sealed record PlanAnchor(string? Id, string Label);
internal sealed record PlanFrame(string Label, IReadOnlyDictionary<string, double> Positions, IReadOnlyList<string> AxisIds, string Links);

internal sealed class PlanAxis(VirtualAxisDefinition axis, string name, double? current, PlanPoint approach, PlanPoint inspect, PlanPoint retract) : ViewModelBase
{
    private bool _included = true;
    public VirtualAxisDefinition Axis { get; } = axis;
    public string Name { get; } = name;
    public double? Current { get; } = current;
    public string Limits => AxisDisplay.Range(Axis);
    public string Caption => $"{Name} · {(Current?.ToString("G", CultureInfo.CurrentCulture) ?? "—")} {Inspect.LengthUnit}   ({Limits})";
    public bool Included { get => _included; set => SetProperty(ref _included, value); }
    public IReadOnlyList<PlanPoint> Points { get; } = [approach, inspect, retract];
    public IReadOnlyList<PlanPoint> InspectionOnly { get; } = [inspect];
    public PlanPoint Inspect => Points[1];
}

internal sealed class PlanPoint : ViewModelBase
{
    private string _target;
    private string _velocity;
    private string _acceleration;
    private string _tolerance;

    public PlanPoint(string role, VirtualAxisDefinition axis, string name, double fallback)
    {
        Role = role;
        LengthUnit = AxisDisplay.Unit(axis);
        var profile = axis.TeachingProfiles?.GetValueOrDefault(name);
        _target = (axis.TeachingPositions?.GetValueOrDefault(name, fallback) ?? fallback).ToString("R", CultureInfo.CurrentCulture);
        _velocity = (profile?.Velocity ?? axis.MaxVelocity).ToString("R", CultureInfo.CurrentCulture);
        _acceleration = (profile?.Acceleration ?? axis.MaxAcceleration).ToString("R", CultureInfo.CurrentCulture);
        _tolerance = (profile?.Tolerance ?? axis.FollowingErrorLimit ?? VirtualAxisDefinition.DefaultFollowingErrorLimit).ToString("R", CultureInfo.CurrentCulture);
    }

    public string Role { get; }
    public string LengthUnit { get; }
    public string VelocityUnit => $"{LengthUnit}/s";
    public string AccelerationUnit => $"{LengthUnit}/s²";
    public string Target { get => _target; set => SetProperty(ref _target, value); }
    public string Velocity { get => _velocity; set => SetProperty(ref _velocity, value); }
    public string Acceleration { get => _acceleration; set => SetProperty(ref _acceleration, value); }
    public string Tolerance { get => _tolerance; set => SetProperty(ref _tolerance, value); }

    public bool TryRead(VirtualAxisDefinition axis, out double target, out TeachingMotionProfile profile)
    {
        static double Parse(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var result) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result) ? result : double.NaN;
        target = Parse(Target);
        profile = new(Parse(Velocity), Parse(Acceleration), Parse(Tolerance));
        return TeachingPath.InRange(axis, target) && profile.IsValidFor(axis.MaxVelocity, axis.MaxAcceleration);
    }
}
