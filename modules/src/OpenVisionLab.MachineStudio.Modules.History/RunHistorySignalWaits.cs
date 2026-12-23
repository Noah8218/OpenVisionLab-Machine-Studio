using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record RecordedWaitDetail(string RunId, string? SequenceId, string? StepId, RunSignalWaitDependency? Signal,
    double? ObservedSeconds = null);

public sealed record RecordedWaitPath(string Text, string Limit, RecordedWaitDetail Wait, RecordedWaitDetail Signal,
    RecordedWaitDetail Writer, RecordedWaitDetail? Timeout);

public sealed record RecordedWaitPair(string Title, string Time, IReadOnlyList<RecordedWaitPath> Paths)
{
    public RecordedWaitPath First => Paths[0];
    public RecordedWaitPath Second => Paths[1];
}

public sealed partial class RunAnalysisViewModel
{
    private RecordedWaitDetail? _selectedWaitDetail;
    private RelayCommand? _selectRecordedWaitDetailCommand;
    private RelayCommand? _openRecordedWaitStepCommand;

    public IReadOnlyList<RecordedWaitPair> RecordedSignalWaits
    {
        get
        {
            if (Selected?.Record is not { SignalWaits: { Count: > 0 } waits } run) return [];
            var cards = new List<RecordedWaitPair>();
            foreach (var wait in waits)
            {
                if (wait is null || wait.Cycle() is not { Count: > 0 } cycle) continue;
                string title = MutualSignalWaitPresentation.TitleText(cycle.Count, cycle.Any(edge => edge.TimeoutStepId is not null),
                    cycle.Any(edge => edge.RemainingSeconds is not null));
                cards.Add(new(title, string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.ObservedAt"), wait.SecondsSinceRunStart),
                    cycle.Select((edge, i) => RecordedPath(run, _appliedRecipe, wait, edge, cycle[(i + 1) % cycle.Count].UnitId)).ToArray()));
            }
            return cards;
        }
    }

    public string RecordedWaitStatus
    {
        get
        {
            if (Selected?.Record is not { } run) return T("RunHistory.SignalWait.Unavailable");
            if (run.FaultSequenceId is { } sequence && run.FaultStepId is { } step &&
                run.ConditionSteps?.Where(s => s.SequenceId == sequence && s.StepId == step &&
                    s.End == RunConditionStepEnd.TimedOut && s.StopTime is not null).Take(2).ToArray() is [var wait] &&
                _appliedRecipe is { } recipe && FindWaitStep(recipe, new(run.Id, sequence, step, null)) is
                    { Action: SequenceStepAction.WaitSignal, TargetId: var target } definition &&
                wait.AlarmTargetId == target && wait.TargetIds.Contains(target) &&
                SequenceStepNameBuilder.Signal(definition.Parameter) is bool expected &&
                wait.StopTime is { } stop && stop >= wait.StartTime)
            {
                var lines = new List<string>();
                var alarm = run.SceneEvents?.Where(scene => scene.Kind == "alarm" &&
                    Math.Abs(scene.SimulationSeconds - stop.TotalSeconds) < 1e-7).Take(2).ToArray();
                var actual = alarm is [var scene] ? ArchivedRunSceneViewModel.ReadSceneSignals(scene, recipe)?
                    .SingleOrDefault(value => value.Id == target) : null;
                lines.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.TimeoutVisit"),
                    ScreenNames.Sequence(recipe, sequence), ScreenNames.Step(recipe, sequence, step),
                    (stop - wait.StartTime).TotalMilliseconds));
                lines.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.SignalDetail"),
                    ScreenNames.Signal(recipe, target), actual is null ? T("RunHistory.Missing") : OnOff(actual.Value), OnOff(expected)));
                var writers = recipe.Sequences.SelectMany(s => s.Steps
                    .Where(w => w.Action == SequenceStepAction.SetSignal && w.TargetId == target &&
                        SequenceStepNameBuilder.Signal(w.Parameter) == expected)
                    .Select(w => (Sequence: s, Step: w))).Take(2).ToArray();
                if (writers is [var writer])
                {
                    lines.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.WriterCandidate"),
                        ScreenNames.Sequence(recipe, writer.Sequence.Id), ScreenNames.Step(writer.Sequence, writer.Step.Id)));
                }
                else lines.Add(T("RunHistory.SignalWait.CheckSource"));
                return string.Join(Environment.NewLine, lines);
            }
            return run.SignalWaits switch
            {
                null => T("RunHistory.SignalWait.Unavailable"),
                { Count: 0 } => T("RunHistory.SignalWait.NoneRecorded"),
                var waits when waits.Any(wait => wait is null || wait.Cycle().Count == 0) => T("RunHistory.SignalWait.Unavailable"),
                _ => string.Empty
            };
        }
    }

    public string RecordedWaitDetailText
    {
        get
        {
            if (_selectedWaitDetail is { Signal: { } signal } detail)
            {
                string state = string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.SignalDetail"),
                    MutualSignalWaitPresentation.SignalName(_appliedRecipe, signal.SignalId), OnOff(signal.ObservedValue), OnOff(signal.ExpectedValue));
                if (detail.ObservedSeconds is not { } seconds || !double.IsFinite(seconds) || seconds < 0) return state;
                return state + Environment.NewLine + string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.WriterAt"),
                    seconds, ScreenNames.Sequence(_appliedRecipe, signal.WriterSequenceId),
                    ScreenNames.Step(_appliedRecipe, signal.WriterSequenceId, signal.WriterStepId));
            }
            if (_selectedWaitDetail is not { } selected) return string.Empty;
            var step = FindWaitStep(_appliedRecipe, selected);
            return string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.StepDetail"),
                ScreenNames.Step(_appliedRecipe, selected.SequenceId, selected.StepId),
                step is null ? T("RunHistory.Missing") : ScreenNames.StepAction(step.Action));
        }
    }

    public bool HasRecordedWaitStepSelected => _selectedWaitDetail?.StepId is not null;

    public RelayCommand SelectRecordedWaitDetailCommand => _selectRecordedWaitDetailCommand ??= new(parameter =>
    {
        if (parameter is RecordedWaitDetail detail && detail.RunId == Selected?.Record.Id)
        {
            _selectedWaitDetail = detail;
            NotifyRecordedWaitDetail();
        }
    }, parameter => parameter is RecordedWaitDetail detail && detail.RunId == Selected?.Record.Id);

    public RelayCommand OpenRecordedWaitStepCommand => _openRecordedWaitStepCommand ??= new(_ =>
    {
        if (CanOpenRecordedWaitStep() && _selectedWaitDetail is { SequenceId: { } sequence, StepId: { } step })
            OpenStep?.Invoke(sequence, step);
    }, _ => CanOpenRecordedWaitStep());

    private bool CanOpenRecordedWaitStep() => !IsBusy && _canApply() && IsSameRecipe && OpenStep is not null
        && _selectedWaitDetail is { } detail && detail.RunId == Selected?.Record.Id
        && FindWaitStep(_appliedRecipe, detail) is { } archived && FindWaitStep(_project(), detail) is { } current
        && archived.Action == current.Action && archived.TargetId == current.TargetId && archived.Parameter == current.Parameter;

    private static SequenceStepDefinition? FindWaitStep(MachineProjectDocument? project, RecordedWaitDetail detail) =>
        project?.Sequences.FirstOrDefault(sequence => sequence.Id == detail.SequenceId)?.Steps.FirstOrDefault(step => step.Id == detail.StepId);

    private static RecordedWaitPath RecordedPath(MachineRunRecord run, MachineProjectDocument? recipe,
        RunSignalWaitRecord observation, RunSignalWaitDependency edge, string peer) => new(
        MutualSignalWaitPresentation.PathText(recipe, edge.UnitId, edge.SequenceId, edge.WaitStepId, edge.SignalId,
            edge.ObservedValue, edge.ExpectedValue, peer, edge.WriterSequenceId, edge.WriterStepId),
        RecordedWaitTiming(run, observation, edge),
        new(run.Id, edge.SequenceId, edge.WaitStepId, null), new(run.Id, null, null, edge, observation.SecondsSinceRunStart),
        new(run.Id, edge.WriterSequenceId, edge.WriterStepId, null),
        edge.TimeoutStepId is { } timeout ? new(run.Id, edge.SequenceId, timeout, null) : null);

    private static string RecordedWaitTiming(MachineRunRecord run, RunSignalWaitRecord observation, RunSignalWaitDependency edge)
    {
        // 관측은 실행 시작 기준이고, 스텝 방문의 StartTime/EndTime은 시뮬레이션 시계 원값이다.
        double observed = run.StartedSimulationSeconds + observation.SecondsSinceRunStart;
        var candidates = run.ConditionSteps?.Where(step => step.SequenceId == edge.SequenceId && step.StepId == edge.WaitStepId
            && step.StartTime.TotalSeconds >= run.StartedSimulationSeconds && step.StartTime.TotalSeconds <= observed
            && (step.EndTime is null || observed < step.EndTime.Value.TotalSeconds)).Take(2).ToArray();
        string timing = double.IsFinite(observed) && candidates is [var step] && !string.IsNullOrWhiteSpace(step.ProductId)
            ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.ElapsedAtObservation"), observed - step.StartTime.TotalSeconds)
            : T("RunHistory.SignalWait.StartUnrecorded");
        return edge.RemainingSeconds is { } remaining
            ? timing + " · " + string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.TimeLimit"), remaining)
            : timing;
    }

    private static string OnOff(bool value) => T(value ? "Shell.SignalOn" : "Shell.SignalOff");

    private void NotifyRecordedWaitDetail()
    {
        OnPropertyChanged(nameof(RecordedWaitDetailText));
        OnPropertyChanged(nameof(HasRecordedWaitStepSelected));
        _openRecordedWaitStepCommand?.RaiseCanExecuteChanged();
    }
}
