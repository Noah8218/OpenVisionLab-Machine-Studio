using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record RecordedWaitDetail(string RunId, string? SequenceId, string? StepId, RunSignalWaitDependency? Signal);

public sealed record RecordedWaitPath(string Text, string Limit, RecordedWaitDetail Wait, RecordedWaitDetail Signal,
    RecordedWaitDetail Writer, RecordedWaitDetail? Timeout);

public sealed record RecordedWaitPair(string Title, string Time, RecordedWaitPath First, RecordedWaitPath Second);

public sealed partial class RunAnalysisViewModel
{
    private RecordedWaitDetail? _selectedWaitDetail;
    private RelayCommand? _selectRecordedWaitDetailCommand;
    private RelayCommand? _openRecordedWaitStepCommand;

    public IReadOnlyList<RecordedWaitPair> RecordedSignalWaits => Selected is { } run && run.Record.SignalWaits is { Count: > 0 } waits
        ? waits.Select(wait => new RecordedWaitPair(
            MutualSignalWaitPresentation.TitleText(wait.First.TimeoutStepId, wait.Second.TimeoutStepId,
                wait.First.RemainingSeconds is not null || wait.Second.RemainingSeconds is not null),
            string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.ObservedAt"), wait.SecondsSinceRunStart),
            RecordedPath(run.Record, _appliedRecipe, wait, wait.First, wait.Second.UnitId),
            RecordedPath(run.Record, _appliedRecipe, wait, wait.Second, wait.First.UnitId))).ToArray() : [];

    public string RecordedWaitStatus => Selected?.Record.SignalWaits switch
    {
        null => T("RunHistory.SignalWait.Unavailable"),
        { Count: 0 } => T("RunHistory.SignalWait.NoObservation"),
        _ => string.Empty
    };

    public string RecordedWaitDetailText
    {
        get
        {
            if (_selectedWaitDetail is { Signal: { } signal })
                return string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.SignalDetail"),
                    MutualSignalWaitPresentation.SignalName(_appliedRecipe, signal.SignalId), OnOff(signal.ObservedValue), OnOff(signal.ExpectedValue));
            if (_selectedWaitDetail is not { } selected) return string.Empty;
            var step = FindWaitStep(_appliedRecipe, selected);
            return string.Format(CultureInfo.CurrentCulture, T("RunHistory.SignalWait.StepDetail"),
                ScreenNames.Step(_appliedRecipe, selected.SequenceId, selected.StepId),
                step is null ? T("RunHistory.Missing") : T($"Sequence.Action.{step.Action}"));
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
        new(run.Id, edge.SequenceId, edge.WaitStepId, null), new(run.Id, null, null, edge), new(run.Id, edge.WriterSequenceId, edge.WriterStepId, null),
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
