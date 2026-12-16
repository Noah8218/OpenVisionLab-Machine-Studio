using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Sequences;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>원본의 앞 스텝으로 준비하고 지정한 스텝 직후에 멈추는 격리 시험. 실제 스텝 전이 기록으로만 성공 여부를 정한다.</summary>
internal sealed class SequenceRangeTrial
{
    private readonly MachineProjectDocument _copy;
    private readonly SequenceDefinition _sequence;
    private readonly int _first;
    private readonly int _last;

    private SequenceRangeTrial(MachineProjectDocument copy, SequenceDefinition sequence, int first, int last)
    {
        _copy = copy;
        _sequence = sequence;
        _first = first;
        _last = last;
    }

    private string Range => Format("Range", _first + 1, _last + 1);

    public string Review
    {
        get
        {
            string header = Range + " · " + ScreenNames.Step(_sequence, _sequence.Steps[_first].Id) + " → " + ScreenNames.Step(_sequence, _sequence.Steps[_last].Id);
            var lines = new List<string> { header, _first == 0 ? Text("Initial") : Format("Prepare", _first) };
            for (int i = 0; i <= _last; i++)
            {
                var step = _sequence.Steps[i];
                if (i == _first) lines.Add(Text("Selected"));
                string detail = step.Action switch
                {
                    SequenceStepAction.WaitSignal or SequenceStepAction.SetSignal or SequenceStepAction.SetChannel =>
                        " · " + ScreenNames.Signal(_copy, step.TargetId) + " " + (step.Parameter.Trim().ToLowerInvariant() is "true" or "1" ? "ON" : "OFF"),
                    SequenceStepAction.MoveAxis => " · " + ScreenNames.AxisName(_copy, step.TargetId) + " " + step.Parameter,
                    SequenceStepAction.WaitAxisDone => " · " + ScreenNames.AxisName(_copy, step.TargetId),
                    _ => string.Empty
                };
                lines.Add(ScreenNames.Step(_sequence, step.Id) + detail);
            }
            lines.Add(Text("Isolated"));
            return string.Join(Environment.NewLine, lines);
        }
    }

    internal static SequenceRangeTrial? Prepare(MachineProjectDocument source, SequenceDefinition sequence,
        IReadOnlyCollection<string> selectedIds, out string? problem, bool allowStandalone = false)
    {
        problem = Text("Select");
        var selected = sequence.Steps.Select((step, i) => (step, i)).Where(item => selectedIds.Contains(item.step.Id)).ToArray();
        if ((!allowStandalone && string.IsNullOrWhiteSpace(sequence.UnitId)) || selected.Length < 2 || selected.Length != selectedIds.Count) return null;
        int first = selected[0].i, last = selected[^1].i;
        if (last - first + 1 != selected.Length) return null;
        problem = Text("Path");
        if (sequence.Steps.LastOrDefault() is not { Action: SequenceStepAction.Complete or SequenceStepAction.None }
            || last >= sequence.Steps.Count - 1 || sequence.Steps.Select(step => step.Id).Distinct().Count() != sequence.Steps.Count) return null;
        for (int i = 0; i <= last; i++)
        {
            var step = sequence.Steps[i];
            if (!string.IsNullOrEmpty(step.ErrorStepId) || !string.IsNullOrEmpty(step.FailureStepId)
                || !string.IsNullOrEmpty(step.NextStepId) && step.NextStepId != sequence.Steps[i + 1].Id
                || step.Action is not (SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece
                    or SequenceStepAction.SetSignal or SequenceStepAction.SetChannel or SequenceStepAction.WaitSignal
                    or SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone or SequenceStepAction.Delay or SequenceStepAction.Wait
                    or SequenceStepAction.TriggerCamera)) return null;
            if (step.Action == SequenceStepAction.TriggerCamera
                && (source.Devices.FirstOrDefault(device => device.Id == step.TargetId) is not { Camera: { NumericalInput: not null } camera } device
                    || camera.Inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D
                    || camera.IsHardwareTrigger || camera.SingleImageSource is not null || camera.ImageSetId is not null
                    || camera.Generator is not null || MachineProjectRuntimeCompiler.IsRegisteredHeightReference(device)))
            {
                problem = Text("External");
                return null;
            }
        }

        var store = new ProjectDocumentStore();
        var copy = store.Load(store.Serialize(source));
        if (sequence.UnitId is not null && copy.Stations.SelectMany(station => station.Units).Count(unit => unit.Id == sequence.UnitId) != 1
            || copy.Sequences.Where(item => item.Id == sequence.Id).ToArray() is not [var trial]) return null;
        problem = null;
        return new(copy, trial, first, last);
    }

    internal async Task<string> RunAsync(IRecipeDryRun runner, CancellationToken token) =>
        (await ExecuteAsync(runner, token).ConfigureAwait(false)).Text;

    internal async Task<(bool Completed, string Text)> ExecuteAsync(IRecipeDryRun runner, CancellationToken token)
    {
        var tick = _copy.Simulation.FixedStepMilliseconds;
        var limit = RecipeDryRunLimits.MaximumTicksFor(RecipeDryRunLimits.FullRecipeTimeBudget, tick);
        var result = await runner.RunThroughStepAsync(_copy, _sequence.Id, _sequence.Steps[_last].Id, limit, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var traces = result.Timeline;
        if (result.Outcome != RecipeDryRunOutcome.RangeCompleted || result.FirstCheckpointMismatch is not null || result.FirstIssue is not null)
        {
            string? failed = result.FirstIssue?.StepId ?? result.FirstCheckpointMismatch?.StepId;
            int index = _sequence.Steps.FindIndex(step => step.Id == failed);
            if (index < 0) return (false, Text("Invalid"));
            string reason = result.Outcome == RecipeDryRunOutcome.LimitReached ? Text("Limit")
                : result.FirstCheckpointMismatch is not null ? Text("Mismatch")
                : result.FirstIssue?.Code == nameof(OpenVisionLab.Machine.Sequence.Runtime.SequenceExecutionErrorCode.StepTimedOut) ? Text("Timeout") : Text("Fault");
            return (false, Format(index < _first ? "PreparationFailed" : "RangeFailed", ScreenNames.Step(_sequence, failed!), reason));
        }
        if (!traces.Select(trace => trace.StepId).SequenceEqual(_sequence.Steps.Take(_last + 1).Select(step => step.Id)))
            return (false, Text("Invalid"));
        var final = traces[_last];
        var duration = (final.EndedTick - traces[_first].StartedTick) * tick / 1000d;
        var lines = new List<string> { Format("Done", Range, duration, final.EndedTick * tick / 1000d), ScreenNames.Step(_sequence, final.StepId) };
        AddState(lines, final.BoundarySnapshot);
        return (true, string.Join(Environment.NewLine, lines));
    }

    private void AddState(List<string> lines, SimulationSnapshot snapshot)
    {
        var step = _sequence.Steps[_last];
        if (step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel or SequenceStepAction.WaitSignal
            && snapshot.Signals.FirstOrDefault(signal => signal.Id == step.TargetId) is { } signal)
            lines.Add(ScreenNames.Signal(_copy, signal.Id) + " " + (signal.Value ? "ON" : "OFF"));
        if (step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone
            && snapshot.Axes.FirstOrDefault(axis => axis.Id == step.TargetId) is { } axis)
            lines.Add(Format("Position", ScreenNames.AxisName(_copy, axis.Id), axis.Position));
        if (snapshot.UnitMaterialSlots.FirstOrDefault(slot => slot.UnitId == _sequence.UnitId) is { InstanceId.Length: > 0, X: { } x } slot)
            lines.Add(Format("Product", x + slot.PlacementX));
    }

    private static string Text(string key) => OpenVisionLanguageService.T("Sequence.Range." + key);
    private static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, Text(key), values);
}
