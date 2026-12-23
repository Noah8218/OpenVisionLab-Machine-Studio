using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal enum TeachingAction { UseValue, Register, Relink, RelinkAndUse, Keep }
internal sealed record TeachingMethod(TeachingAction Action, string Label);

/// <summary>한 이동 스텝의 수정안. 시험은 복사본에서만 실행하고 실제 변경은 창에서 적용을 선택한 뒤 한 번만 기록한다.</summary>
internal sealed class TeachingMoveReview : ViewModelBase
{
    private readonly MachineProjectDocument _project;
    private readonly VirtualAxisDefinition _axis;
    private readonly SequenceDefinition _sequence;
    private readonly SequenceStepDefinition _step;
    private readonly TeachingMove _move;
    private readonly string _axisId;
    private readonly string _componentId;
    private readonly string _name;
    private readonly string _parameter;
    private readonly double _goal;
    private readonly string _unit;
    private readonly AxisKind _axisKind;
    private readonly Dictionary<string, double> _positions;
    private readonly Func<bool> _canEdit;
    private readonly RelayCommand _apply;
    private readonly AsyncRelayCommand _retest;
    private TeachingMethod _method;
    private string? _existing;
    private CancellationTokenSource? _trial;
    private string _result = string.Empty;

    private TeachingMoveReview(MachineProjectDocument project, VirtualAxisDefinition axis, SequenceDefinition sequence, SequenceStepDefinition step, TeachingMove move,
        string componentId, double goal, Func<bool> canEdit, Action<TeachingMoveReview> accept)
    {
        _project = project;
        _axis = axis;
        _axisId = axis.Id;
        _componentId = componentId;
        _unit = axis.Unit;
        _axisKind = axis.Kind;
        _positions = new(axis.TeachingPositions ?? [], StringComparer.Ordinal);
        _sequence = sequence;
        _step = step;
        _move = move;
        _name = step.TeachingPositionName!;
        _parameter = step.Parameter;
        _goal = goal;
        _canEdit = canEdit;
        var mounted = ScreenNames.ActiveLayout(project)?.Components
            .Where(item => componentId.Length > 0 && item.MountedOnComponentId == componentId)
            .Select(item => !string.IsNullOrEmpty(item.BehaviorBindingId) && project.Devices.Any(device => device.Id == item.BehaviorBindingId)
                ? ScreenNames.Device(project, item.BehaviorBindingId)
                : string.IsNullOrWhiteSpace(item.Name) || item.Name == item.Id ? T("ScreenName.UnnamedDevice") : item.Name) ?? [];
        Heading = string.Join(" · ", new[] { move.Text, ScreenNames.AxisName(project, axis.Id) }.Concat(mounted));
        ExistingNames = _positions.Where(pair => ValidName(pair.Key) && InRange(pair.Value)).Select(pair => pair.Key).ToArray();
        var methods = new List<TeachingMethod>();
        if (_positions.ContainsKey(_name)) methods.Add(new(TeachingAction.UseValue, T("TeachReview.Use")));
        else
        {
            methods.Add(new(TeachingAction.Register, T("TeachReview.Register")));
            if (ExistingNames.Count > 0)
            {
                methods.Add(new(TeachingAction.Relink, T("TeachReview.Relink")));
                methods.Add(new(TeachingAction.RelinkAndUse, T("TeachReview.RelinkAndUse")));
            }
        }
        methods.Add(new(TeachingAction.Keep, T("TeachReview.Keep")));
        Methods = methods;
        _method = methods[0];
        _apply = new RelayCommand(_ => { if (CanApply) accept(this); }, _ => CanApply);
        _retest = new AsyncRelayCommand(_ => RunTrialAsync(), _ => CanApply && Preview is not null, _ => Result = T("TeachReview.TrialFailed"));
    }

    public string Heading { get; }
    public IReadOnlyList<TeachingMethod> Methods { get; }
    public IReadOnlyList<string> ExistingNames { get; }
    public TeachingMethod Method
    {
        get => _method;
        set
        {
            if (!Methods.Contains(value) || !SetProperty(ref _method, value)) return;
            OnPropertyChanged(nameof(ChooseExisting));
            UpdatePlan();
        }
    }

    public bool ChooseExisting => Method.Action is TeachingAction.Relink or TeachingAction.RelinkAndUse;
    public string? Existing
    {
        get => _existing;
        set
        {
            if ((value is null || ExistingNames.Contains(value)) && SetProperty(ref _existing, value)) UpdatePlan();
        }
    }

    public string Impact
    {
        get
        {
            if (Method.Action == TeachingAction.Keep) return T("TeachReview.Unchanged");
            if (ChooseExisting && Existing is null) return T("TeachReview.Pick");
            if (Plan() is not { } plan) return T("TeachReview.Invalid");
            string name = _name == plan.Name ? _name : $"{_name} → {plan.Name}";
            var change = F("TeachReview.Impact", name, plan.Taught, _goal, plan.Target, Math.Abs(plan.Target - _goal), _axis.ResolveUnit());
            return plan.Taught == plan.Target ? change : change + " · " + T("Changeover.GoalDiffers");
        }
    }

    public string Result { get => _result; private set => SetProperty(ref _result, value); }
    public ICommand ApplyCommand => _apply;
    public ICommand RetestCommand => _retest;
    private static ISequenceStepPreview? Preview => MachineModules.Current.Get<ISequenceStepPreview>();
    private bool CanApply => _trial is null && Plan() is not null && _canEdit();

    internal static TeachingMoveReview? Create(MachineProjectDocument project, RevisionChange row, TeachingMove move,
        Func<bool> canEdit, Action<TeachingMoveReview> accept)
    {
        if (row.DeviceId is not { } axisId || row.PositionName is not { } name || !move.NeedsReview
            || !row.LinkedMoves.Any(item => ReferenceEquals(item, move))
            || project.Axes.Where(axis => axis.Id == axisId).ToArray() is not [var axis]
            || project.Sequences.Where(sequence => sequence.Id == move.SequenceId).ToArray() is not [var sequence]
            || sequence.Steps.Where(step => step.Id == move.StepId).ToArray() is not [var step]
            || step.Action != SequenceStepAction.MoveAxis || step.TargetId != axisId || step.TeachingPositionName != name
            || RevisionChange.MoveGoal(step) is not { } goal) return null;
        var layout = ScreenNames.ActiveLayout(project);
        var stages = layout?.Components.Where(item => item.BehaviorBindingId == axisId
            && item.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage).ToArray() ?? [];
        if (stages.Length > 1 || stages.Length == 1 && (string.IsNullOrWhiteSpace(stages[0].Id)
            || layout!.Components.Count(item => item.Id == stages[0].Id) != 1)) return null;
        return new(project, axis, sequence, step, move, stages.FirstOrDefault()?.Id ?? string.Empty, goal, canEdit, accept);
    }

    private static bool ValidName(string name) => name.Length is > 0 and <= 60 && name == name.Trim()
        && !name.Contains(';') && !name.Contains('=');

    private bool InRange(double value)
    {
        double min = _axis.SoftLimitMin ?? 0, max = _axis.SoftLimitMax ?? 300;
        return double.IsFinite(value) && double.IsFinite(min) && double.IsFinite(max) && min < max && value >= min && value <= max;
    }

    private (string Name, double Taught, double Target)? Plan()
    {
        if (Method.Action == TeachingAction.Keep) return null;
        string? name = ChooseExisting ? Existing : _name;
        if (name is null || !ValidName(name)) return null;
        var value = Method.Action == TeachingAction.Register ? _goal : _positions.GetValueOrDefault(name, double.NaN);
        var target = Method.Action == TeachingAction.Relink ? _goal : value;
        return InRange(value) && InRange(target) && TeachingPath.IsMoveInRange(_axis, target, _step, _sequence.Steps)
            && (Method.Action != TeachingAction.UseValue || value != _goal)
            ? (name, value, target) : null;
    }

    private void UpdatePlan()
    {
        CancelTrial();
        Result = string.Empty;
        OnPropertyChanged(nameof(Impact));
        _apply.RaiseCanExecuteChanged();
        _retest.RaiseCanExecuteChanged();
    }

    private bool IsCurrent() => _canEdit() && _axis.Id == _axisId && _axis.Unit == _unit && _axis.Kind == _axisKind
        && _project.Axes.Where(axis => axis.Id == _axisId).ToArray() is [var axis] && ReferenceEquals(axis, _axis)
        && _project.Sequences.Where(sequence => sequence.Id == _move.SequenceId).ToArray() is [var sequence] && ReferenceEquals(sequence, _sequence)
        && sequence.Steps.Where(step => step.Id == _move.StepId).ToArray() is [var step] && ReferenceEquals(step, _step)
        && step.Action == SequenceStepAction.MoveAxis && step.TargetId == _axisId && step.Parameter == _parameter && step.TeachingPositionName == _name
        && (axis.TeachingPositions?.Count ?? 0) == _positions.Count
        && (axis.TeachingPositions is null || axis.TeachingPositions.All(pair => _positions.TryGetValue(pair.Key, out double value) && value == pair.Value));

    internal bool TryApply(MachineProjectDocument project, Func<Action, bool> commit)
    {
        if (!ReferenceEquals(project, _project) || _trial is not null || !IsCurrent() || Plan() is not { } plan) return false;
        return commit(() => Apply(_axis, _step, plan));
    }

    private void Apply(VirtualAxisDefinition axis, SequenceStepDefinition step, (string Name, double Taught, double Target) plan)
    {
        if (Method.Action == TeachingAction.Register)
            axis.TeachingPositions = new Dictionary<string, double>(axis.TeachingPositions ?? [], StringComparer.Ordinal) { { plan.Name, plan.Taught } };
        step.TeachingPositionName = plan.Name;
        if (plan.Target != _goal) step.Parameter = plan.Target.ToString("R", CultureInfo.InvariantCulture);
    }

    internal void CancelTrial()
    {
        _trial?.Cancel();
        _trial = null;
    }

    internal async Task RunTrialAsync()
    {
        if (!CanApply || !IsCurrent() || Plan() is not { } plan || Preview is not { } preview) return;
        using var trial = new CancellationTokenSource();
        _trial = trial;
        Result = T("TeachReview.Running");
        _apply.RaiseCanExecuteChanged();
        try
        {
            var store = new ProjectDocumentStore();
            string json = store.Serialize(_project);
            var before = store.Load(json);
            var after = store.Load(json);
            Apply(after.Axes.Single(axis => axis.Id == _axisId),
                after.Sequences.Single(sequence => sequence.Id == _move.SequenceId).Steps.Single(step => step.Id == _move.StepId), plan);
            Task<SequenceStepPreviewResult> Run(MachineProjectDocument copy) => Task.Run(() =>
                preview.RunAsync(copy, _move.SequenceId, _move.StepId, _componentId, cancellationToken: trial.Token), trial.Token);
            var prior = await Run(before);
            trial.Token.ThrowIfCancellationRequested();
            var proposed = await Run(after);
            trial.Token.ThrowIfCancellationRequested();
            if (!IsCurrent() || store.Serialize(_project) != json)
            {
                Result = T("Revision.TargetUnavailable");
                return;
            }
            var first = Reached(prior, _goal);
            var second = Reached(proposed, plan.Target);
            var status = first && second && plan.Taught == plan.Target ? "TeachReview.Resolved" : "TeachReview.Check";
            Result = F("TeachReview.Result", T(first ? "TeachReview.Reached" : "TeachReview.NotReached"),
                T(second ? "TeachReview.Reached" : "TeachReview.NotReached"), T(status));
        }
        finally
        {
            if (ReferenceEquals(_trial, trial)) _trial = null;
            _apply.RaiseCanExecuteChanged();
        }
    }

    private bool Reached(SequenceStepPreviewResult result, double target) =>
        result.IsCompleted && result.Action == SequenceStepAction.MoveAxis && result.TargetId == _axisId
        && result.FinalSnapshot?.Axes.Where(axis => axis.Id == _axisId).ToArray() is
            [{ State: AxisState.Idle or AxisState.Stopped, Velocity: 0, DriveAlarmActive: false } observed]
        // 프로필의 이동 거리 기준과 같다. 가감속 수식으로 구한 끝점에는 반올림 오차가 남을 수 있다.
        && Math.Abs(observed.Position - target) < 1e-9;

    private static string F(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, T(key), values);
    private static string T(string key) => OpenVisionLanguageService.T(key);
}
