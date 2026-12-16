using System.Globalization;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>보관된 스텝 경과 시간이다. 축의 실제 가동 시간과 촬영 노출 시간을 추정하지 않는다.</summary>
internal static class RunCycleBreakdown
{
    internal sealed record Cycle(string Unit, int Number, double Duration, double Wait, double Axis, double Capture,
        double Inspection, double Other, string LongestStep, double LongestSeconds);

    internal static string Describe(MachineRunRecord? run, MachineProjectDocument? recipe)
    {
        static string Text(string key, params object[] values) =>
            string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Cycle." + key), values);
        if (run is null || !double.IsFinite(run.StartedSimulationSeconds) || !double.IsFinite(run.EndedSimulationSeconds) ||
            run.EndedSimulationSeconds < run.StartedSimulationSeconds) return Text("Missing");
        string elapsed = Text("Elapsed", run.EndedSimulationSeconds - run.StartedSimulationSeconds);
        if (recipe is null || run.Steps is not { Count: > 0 }) return elapsed + "\n" + Text("Missing");
        if (run.Outcome != "Completed" || run.Steps.Count >= 20_000 || run.TimingEvidence is { Truncated: true })
            return elapsed + "\n" + Text("Incomplete");

        var lines = new List<string> { elapsed };
        foreach (var (unit, number, cycle) in Read(run, recipe))
        {
            lines.Add(cycle is null ? Text("Partial", unit, number) : string.Join("\n",
                Text("Row", unit, number, cycle.Duration),
                Text("Intervals", cycle.Wait, cycle.Axis, cycle.Capture, cycle.Inspection, cycle.Other),
                Text("Longest", cycle.LongestStep, cycle.LongestSeconds)));
        }
        lines.Add(Text("Scope"));
        return string.Join("\n\n", lines);
    }

    internal static IEnumerable<(string Unit, int Number, Cycle? Value)> Read(MachineRunRecord run, MachineProjectDocument recipe)
    {
        var observed = (run.ConditionSteps ?? []).Where(row => row.End == RunConditionStepEnd.Completed && row.EndTime.HasValue)
            .ToLookup(row => (row.SequenceId, row.StepId, End: row.EndTime!.Value.Ticks));
        var events = run.TimingEvidence?.Events.Where(item => item.Kind == RunTimingEventKind.StepCompleted).ToLookup(item => item.SequenceId);
        foreach (var lane in run.Steps!.GroupBy(row => row.SequenceId))
        {
            var unit = ScreenNames.Sequence(recipe, lane.Key);
            var rows = lane.ToArray();
            if (recipe.Sequences.Where(sequence => sequence.Id == lane.Key).Take(2).ToArray() is not [var sequence] ||
                sequence.Steps.Count == 0 || sequence.Steps.Select(step => step.Id).Distinct().Count() != sequence.Steps.Count ||
                rows.Any(row => !double.IsFinite(row.EndSeconds) || row.EndSeconds < run.StartedSimulationSeconds ||
                    row.EndSeconds > run.EndedSimulationSeconds || row.EndSeconds >= TimeSpan.MaxValue.TotalSeconds))
            {
                yield return (unit, 1, null);
                continue;
            }
            var byId = sequence.Steps.Select((step, index) => (step, index)).ToDictionary(pair => pair.step.Id, pair => pair.index);
            var completed = events?[lane.Key].ToArray();
            int number = 0, start = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                if (i + 1 != rows.Length && (!byId.TryGetValue(rows[i].StepId, out var position) ||
                    sequence.Steps[position].Action != SequenceStepAction.Complete)) continue;
                number++;
                yield return (unit, number, Measure(start, i));
                start = i + 1;
            }

            Cycle? Measure(int first, int last)
            {
                if (rows[first].StepId != sequence.Steps[0].Id || completed is not null && completed.Length != rows.Length) return null;
                var totals = new double[5];
                double begin = 0, longest = 0;
                string? longestStep = null;
                for (int i = first; i <= last; i++)
                {
                    var row = rows[i];
                    if (!byId.TryGetValue(row.StepId, out int index)) return null;
                    var step = sequence.Steps[index];
                    if (completed is not null && (completed[i].StepId != row.StepId ||
                        Math.Abs(run.StartedSimulationSeconds + TimeSpan.FromTicks(completed[i].Time).TotalSeconds - row.EndSeconds) > 1e-7)) return null;
                    if (step.Action is SequenceStepAction.CallSubsequence or SequenceStepAction.Loop or SequenceStepAction.None) return null;
                    if (i == last && step.Action != SequenceStepAction.Complete) return null;
                    if (i < last)
                    {
                        var next = step.NextStepId ?? sequence.Steps.ElementAtOrDefault(index + 1)?.Id;
                        if (rows[i + 1].StepId != next && rows[i + 1].StepId != step.FailureStepId) return null;
                    }

                    // 첫 스텝은 실행 시작이나 앞 사이클 종료로 대신하지 않는다. 이후에는 같은 시퀀스의 연속 전이만 잇는다.
                    var records = observed[(row.SequenceId, row.StepId, (long)Math.Round(row.EndSeconds * TimeSpan.TicksPerSecond))].Take(2).ToArray();
                    if (records.Length > 1 || i == first && records.Length == 0) return null;
                    if (i == first) begin = records[0].StartTime.TotalSeconds;
                    double from = i == first ? begin : rows[i - 1].EndSeconds;
                    if (from < run.StartedSimulationSeconds || from > row.EndSeconds || i == first && first > 0 && from < rows[first - 1].EndSeconds ||
                        records.Length == 1 && Math.Abs(records[0].StartTime.TotalSeconds - from) > 1e-7) return null;
                    double duration = row.EndSeconds - from;
                    int category = step.Action switch
                    {
                        SequenceStepAction.WaitSignal or SequenceStepAction.WaitAnalogRange or SequenceStepAction.Delay or SequenceStepAction.Wait => 0,
                        SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone => 1,
                        SequenceStepAction.TriggerCamera => 2,
                        SequenceStepAction.WaitVisionResult => 3,
                        _ => 4
                    };
                    totals[category] += duration;
                    if (duration > longest && step.Action != SequenceStepAction.Complete)
                        (longest, longestStep) = (duration, row.StepId);
                }
                return longestStep is null ? null : new Cycle(unit, number, rows[last].EndSeconds - begin, totals[0], totals[1],
                    totals[2], totals[3], totals[4], ScreenNames.Step(sequence, longestStep), longest);
            }
        }
    }
}
