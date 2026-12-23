using System.Globalization;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>보관된 스텝 경과 시간이다. 축의 실제 가동 시간과 촬영 노출 시간을 추정하지 않는다.</summary>
internal static class RunCycleBreakdown
{
    internal sealed record Cycle(string Unit, int Number, double Duration, double Wait, double Axis, double Capture,
        double Inspection, double Other, string LongestStep, double LongestSeconds)
    {
        internal required string SequenceId { get; init; }
        internal required string LongestStepId { get; init; }
        internal double StartSeconds { get; init; }
        internal double EndSeconds { get; init; }
        internal double WaitSteps { get; init; }
        internal double ReceiveSeconds { get; init; }
        internal required IReadOnlyList<(string StepId, double Duration, double End, bool Waiting)> Intervals { get; init; }
    }

    private sealed record Sample(string SequenceId, string Unit, int Number, bool? Completed, Cycle? Value);

    internal static Cycle? Longest(MachineRunRecord? run, MachineProjectDocument? recipe) =>
        run is null || recipe is null ? null : Read(run, recipe).Select(row => row.Value).OfType<Cycle>()
            .OrderByDescending(cycle => cycle.Duration).ThenBy(cycle => cycle.StartSeconds)
            .ThenBy(cycle => cycle.SequenceId, StringComparer.Ordinal).ThenBy(cycle => cycle.Number).FirstOrDefault();

    internal sealed record ReceiveTrace(string Sequence, string Step, double Seconds, string? Sender, string? Transfer);

    internal static ReceiveTrace? LongestReceive(MachineRunRecord run, MachineProjectDocument? recipe)
    {
        if (recipe is null || Truncated(run) || run.ConditionSteps is null) return null;
        var steps = recipe.Sequences.SelectMany(sequence => sequence.Steps.Select(step =>
            (sequence.Id, sequence.UnitId, Step: step))).ToLookup(item => (item.Id, item.Step.Id));
        var receive = run.ConditionSteps.Where(row => row.End == RunConditionStepEnd.Completed &&
            row.EndTime > row.StartTime && row.StartTime.TotalSeconds >= run.StartedSimulationSeconds &&
            row.EndTime.Value.TotalSeconds <= run.EndedSimulationSeconds &&
            steps[(row.SequenceId, row.StepId)].Take(2).ToArray() is [{ Step.Action: SequenceStepAction.ReceiveUnitWorkpiece }])
            .OrderByDescending(row => row.EndTime - row.StartTime).FirstOrDefault();
        if (receive?.EndTime is not { } end) return null;

        var wait = new ReceiveTrace(receive.SequenceId, receive.StepId, (end - receive.StartTime).TotalSeconds, null, null);
        var receiver = steps[(receive.SequenceId, receive.StepId)].Single().UnitId;
        if (string.IsNullOrWhiteSpace(receiver) || (run.MaterialHandoffs ?? []).Where(move =>
            move.Action == "Picked" && move.DestinationUnitId == receiver &&
            Math.Abs(move.Seconds - end.TotalSeconds) < 1e-7).Take(2).ToArray() is not [var pickup] ||
            string.IsNullOrWhiteSpace(pickup.ProductId)) return wait;
        var senders = run.ConditionSteps.Where(row => row.ProductId == pickup.ProductId &&
            row.StartTime <= end && row.EndTime >= end && row.End == RunConditionStepEnd.Completed &&
            steps[(row.SequenceId, row.StepId)].Take(2).ToArray() is [var source] &&
            source.UnitId == pickup.SourceUnitId && source.Step.Action == SequenceStepAction.TransferUnitWorkpiece &&
            source.Step.TargetId == pickup.PositionId).Take(2).ToArray();
        if (senders is [var sender]) return wait with { Sender = sender.SequenceId, Transfer = sender.StepId };
        if (senders.Length > 0 || run.TimingEvidence is not { Truncated: false } timing) return wait;
        // Direct transfers may be recorded only in the completed-step timeline.
        var dispatch = timing.Events.Where(e => e.Kind == RunTimingEventKind.StepCompleted &&
            e.ProductId == pickup.ProductId && e.UnitId == pickup.SourceUnitId &&
            Math.Abs(run.StartedSimulationSeconds + TimeSpan.FromTicks(e.Time).TotalSeconds - pickup.Seconds) < 1e-7 &&
            steps[(e.SequenceId, e.StepId)].Take(2).ToArray() is [var source] &&
            source.UnitId == pickup.SourceUnitId && source.Step.Action == SequenceStepAction.TransferUnitWorkpiece &&
            source.Step.DestinationUnitId == receiver && source.Step.TargetId == pickup.PositionId).Take(2).ToArray();
        return dispatch is [var match] ? wait with { Sender = match.SequenceId, Transfer = match.StepId } : wait;
    }

    private static string Text(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Cycle." + key), values);

    private static bool Truncated(MachineRunRecord run) => run.Steps?.Count >= 20_000 || run.TimingEvidence is { Truncated: true };

    internal sealed record UnitTime(string Unit, double Mean, double Wait, double Receive, string Peak, int Count, Cycle Sample, string StepId, double End);

    internal static string Describe(MachineRunRecord? run, MachineProjectDocument? recipe) =>
        Describe(run, recipe, out _);

    internal static string Describe(MachineRunRecord? run, MachineProjectDocument? recipe, out IReadOnlyList<UnitTime> times, bool includeRanking = true)
    {
        times = [];
        if (run is null || !double.IsFinite(run.StartedSimulationSeconds) || !double.IsFinite(run.EndedSimulationSeconds) ||
            run.EndedSimulationSeconds < run.StartedSimulationSeconds) return Text("Missing");
        string Count(int? value) => value?.ToString(CultureInfo.CurrentCulture) ?? OpenVisionLanguageService.T("RunHistory.Missing");
        string outcome = run.Outcome is "Completed" or "Faulted" or "Stopped" ? run.Outcome : "Missing";
        var products = run.Products.Where(product => product.IdentityKind == "Instance").GroupBy(product => product.Id).ToArray();
        int ok = products.Count(group => group.Count() == 1 && group.First().Verdict == "OK");
        int ng = products.Count(group => group.Count() == 1 && group.First().Verdict == "NG");
        string elapsed = string.Join("\n",
            Text("Run", OpenVisionLanguageService.T("RunHistory." + outcome), Count(run.TargetFeedCount), Count(run.ActualFeedCount)),
            Text("Products", products.Length, ok, ng, products.Length - ok - ng),
            Text("Elapsed", run.EndedSimulationSeconds - run.StartedSimulationSeconds));
        if (run.FixedCycleOk.HasValue || run.FixedCycleNg.HasValue)
        {
            if (products.Length == 0)
                elapsed = OpenVisionLanguageService.T("RunHistory." + outcome) + " · " +
                    Text("Elapsed", run.EndedSimulationSeconds - run.StartedSimulationSeconds);
            elapsed += "\n" + Text("Fixed", run.FixedCycleOk ?? 0, run.FixedCycleNg ?? 0);
        }
        if (run.DeviceMotion is null || recipe is null) elapsed += Environment.NewLine + Text("MotionMissing");
        else
        {
            var active = run.DeviceMotion.Where(item => item.ActiveTime > TimeSpan.Zero)
                .OrderByDescending(item => item.ActiveTime).Select(item =>
                {
                    var name = item.IsAxis ? ScreenNames.AxisName(recipe, item.Id) :
                        ScreenNames.ActiveLayout(recipe)?.Components.FirstOrDefault(component => component.Id == item.Id)?.Name;
                    return Text("MotionRow", string.IsNullOrWhiteSpace(name) || name == item.Id ? ScreenNames.Target(recipe, item.Id) : name,
                        item.ActiveTime.TotalSeconds);
                }).ToArray();
            var motion = active.Length == 0 ? Text("MotionNone") : Text("Motion") + Environment.NewLine + string.Join(Environment.NewLine, active);
            elapsed = motion + Environment.NewLine + Environment.NewLine + elapsed;
        }
        // These totals come directly from completed transitions, including runs stopped mid-cycle.
        if (recipe is not null && run.StepDurations is { Count: > 0 } durations)
        {
            var ranked = durations.Where(item => item.Completions > 0 && item.Total > TimeSpan.Zero)
                .OrderByDescending(item => item.Total).Take(3).Select(item => Text("RankedStep",
                    ScreenNames.Sequence(recipe, item.SequenceId), ScreenNames.Step(recipe, item.SequenceId, item.StepId),
                    item.Total.TotalSeconds, item.Completions, item.Total.TotalSeconds / item.Completions)).ToArray();
            if (ranked.Length > 0) elapsed += "\n" + Text("Ranking") + "\n" + string.Join("\n", ranked);
        }
        if (recipe is null) return elapsed + "\n" + Text("Missing");
        if (Truncated(run) || run.Outcome is not ("Completed" or "Stopped" or "Faulted"))
            return elapsed + "\n" + Text("Incomplete");

        var lines = new List<string> { elapsed };
        var samples = ReadSamples(run, recipe).ToArray();
        if (samples.Length == 0) return elapsed + "\n" + Text("Missing");
        var groups = samples.GroupBy(item => item.SequenceId).ToArray();
        if (groups.Length > 1)
        {
            // Compare per-cycle times, never sum overlapping unit intervals.
            var rankedUnits = groups.Select(group => group.Select(item => item.Value).OfType<Cycle>().ToArray())
                .Where(cycles => cycles.Length > 0)
                .Select(cycles => new
                {
                    cycles[0].Unit, cycles[0].SequenceId, Count = cycles.Length,
                    Mean = cycles.Average(cycle => cycle.Duration),
                    Wait = cycles.Average(cycle => cycle.WaitSteps),
                    Receive = cycles.Average(cycle => cycle.ReceiveSeconds),
                    Peak = cycles.SelectMany(cycle => cycle.Intervals).GroupBy(step => step.StepId)
                        .Select(steps => (Id: steps.Key, Mean: steps.Sum(step => step.Duration) / cycles.Length))
                        .OrderByDescending(step => step.Mean).First()
                }).OrderByDescending(unit => unit.Mean).ToArray();
            if (rankedUnits.Length == groups.Length && samples.All(sample => sample.Completed != true || sample.Value is not null))
            {
                times = rankedUnits.Select(unit =>
                {
                    var visit = groups.Single(g => g.Key == unit.SequenceId).Select(s => s.Value).OfType<Cycle>()
                        .SelectMany(c => c.Intervals.Select(i => (Cycle: c, Interval: i)))
                        .OrderByDescending(v => v.Interval.Waiting && v.Interval.Duration > 0)
                        .ThenByDescending(v => v.Interval.Duration).ThenBy(v => v.Interval.End).First();
                    return new UnitTime(unit.Unit, unit.Mean, unit.Wait, unit.Receive,
                        ScreenNames.Step(recipe, unit.SequenceId, visit.Interval.StepId), unit.Count,
                        visit.Cycle, visit.Interval.StepId, visit.Interval.End);
                }).ToArray();
                var ranking = rankedUnits.Take(3).Select(unit => Text("UnitLoad", unit.Unit, unit.Mean, unit.Count,
                    ScreenNames.Step(recipe, unit.SequenceId, unit.Peak.Id), unit.Peak.Mean));
                if (includeRanking) lines.Insert(0, Text("UnitRank") + Environment.NewLine + string.Join(Environment.NewLine, ranking));
            }
            else lines.Insert(0, Text("UnitRankMissing"));
        }
        foreach (var group in groups)
        {
            var cycles = group.Select(item => item.Value).OfType<Cycle>().OrderBy(item => item.Duration).ToArray();
            var summary = Text("Counts", group.First().Unit, group.Count(item => item.Completed == true),
                group.Count(item => item.Completed == false), group.Count(item => item.Completed is null), cycles.Length);
            if (cycles.Length > 0)
            {
                var mean = cycles.Average(item => item.Duration);
                var waiting = cycles.Average(item => item.WaitSteps);
                var bottleneck = cycles.SelectMany(item => item.Intervals).GroupBy(item => item.StepId)
                    .Select(steps => (Id: steps.Key, Seconds: steps.Sum(item => item.Duration), Count: steps.Count()))
                    .OrderByDescending(item => item.Seconds).First();
                var percentile = cycles.Length < 20 ? Text("Few") : Text("P95", cycles[(95 * cycles.Length + 99) / 100 - 1].Duration);
                summary += "\n" + Text("Stats", mean, cycles[0].Duration, cycles[^1].Duration) + " · " + percentile
                    + "\n" + Text("AverageSteps", waiting, Math.Max(0, mean - waiting - cycles.Average(item => item.ReceiveSeconds)))
                    + (cycles.Any(item => item.ReceiveSeconds > 0) ? "\n" + Text("ReceiveMean", cycles.Average(item => item.ReceiveSeconds)) : "")
                    + "\n" + Text("Bottleneck", ScreenNames.Step(recipe, group.Key, bottleneck.Id), bottleneck.Seconds, bottleneck.Count);
            }
            lines.Add(summary);
        }
        foreach (var (_, unit, number, _, cycle) in samples)
        {
            lines.Add(cycle is null ? Text("Partial", unit, number) : string.Join("\n",
                Text("Row", unit, number, cycle.Duration),
                Text("Intervals", cycle.Wait, cycle.Axis, cycle.Capture, cycle.Inspection, cycle.Other)
                    + (cycle.ReceiveSeconds > 0 ? " · " + Text("ReceiveStep", cycle.ReceiveSeconds) : ""),
                Text("Longest", cycle.LongestStep, cycle.LongestSeconds)));
        }
        lines.Add(Text("Scope"));
        return string.Join("\n\n", lines);
    }

    internal static IEnumerable<(string Unit, int Number, Cycle? Value)> Read(MachineRunRecord run, MachineProjectDocument recipe) =>
        ReadSamples(run, recipe).Select(row => (row.Unit, row.Number, row.Value));

    private static IEnumerable<Sample> ReadSamples(MachineRunRecord run, MachineProjectDocument recipe)
    {
        if (Truncated(run) || run.Outcome is not ("Completed" or "Stopped" or "Faulted") ||
            !double.IsFinite(run.StartedSimulationSeconds) || !double.IsFinite(run.EndedSimulationSeconds) ||
            run.StartedSimulationSeconds < 0 || run.EndedSimulationSeconds < run.StartedSimulationSeconds) yield break;
        var observed = (run.ConditionSteps ?? []).Where(row => row.End == RunConditionStepEnd.Completed && row.EndTime.HasValue)
            .ToLookup(row => (row.SequenceId, row.StepId, End: row.EndTime!.Value.Ticks));
        var events = run.TimingEvidence?.Events.Where(item => item.Kind == RunTimingEventKind.StepCompleted).ToLookup(item => item.SequenceId);
        var interrupted = (run.ConditionSteps ?? []).Where(row => run.Outcome != "Completed" &&
            row.StartTime.TotalSeconds >= run.StartedSimulationSeconds && row.StartTime.TotalSeconds < run.EndedSimulationSeconds &&
            (row is { End: RunConditionStepEnd.Unobserved, EndTime: null } ||
             row.End is RunConditionStepEnd.TimedOut or RunConditionStepEnd.Faulted && row.StopTime is { } stop &&
             stop >= row.StartTime && stop.TotalSeconds <= run.EndedSimulationSeconds)).ToLookup(row => row.SequenceId);
        var lanes = (run.Steps ?? []).ToLookup(row => row.SequenceId);
        foreach (var id in lanes.Select(group => group.Key).Union(interrupted.Select(group => group.Key)))
        {
            var unit = ScreenNames.Sequence(recipe, id);
            var rows = lanes[id].ToArray();
            if (recipe.Sequences.Where(sequence => sequence.Id == id).Take(2).ToArray() is not [var sequence] ||
                sequence.Steps.Count == 0 || sequence.Steps.Select(step => step.Id).Distinct().Count() != sequence.Steps.Count ||
                rows.Any(row => !double.IsFinite(row.EndSeconds) || row.EndSeconds < run.StartedSimulationSeconds ||
                    row.EndSeconds > run.EndedSimulationSeconds || row.EndSeconds >= TimeSpan.MaxValue.TotalSeconds))
            {
                yield return new(id, unit, 1, null, null);
                continue;
            }
            var byId = sequence.Steps.Select((step, index) => (step, index)).ToDictionary(pair => pair.step.Id, pair => pair.index);
            var completed = events?[id].ToArray();
            int number = 0, start = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                bool terminal = byId.TryGetValue(rows[i].StepId, out var position) && sequence.Steps[position].Action == SequenceStepAction.Complete;
                if (i + 1 != rows.Length && !terminal) continue;
                number++;
                // A stopped snapshot can remove the pending step without completing it. A same-tick terminal needs a transition event.
                bool confirmed = terminal && (completed is not null ? MatchesEvent(i) :
                    run.Outcome == "Completed" || rows[i].EndSeconds < run.EndedSimulationSeconds);
                bool? state = confirmed ? true : !terminal && run.Outcome != "Completed" ? false : null;
                yield return new(id, unit, number, state, confirmed ? Measure(start, i) : null);
                start = i + 1;
            }
            // No transition is recorded when the run stops during the first wait of a new cycle.
            if ((rows.Length == 0 || byId.TryGetValue(rows[^1].StepId, out int lastStep) && sequence.Steps[lastStep].Action == SequenceStepAction.Complete) &&
                interrupted[id].Where(row => row.StepId == sequence.Steps[0].Id &&
                    (rows.Length == 0 || row.StartTime.TotalSeconds >= rows[^1].EndSeconds)).Take(2).Count() == 1)
                yield return new(id, unit, number + 1, false, null);

            bool MatchesEvent(int index) => completed is not null && index < completed.Length && completed[index].StepId == rows[index].StepId &&
                Math.Abs(run.StartedSimulationSeconds + TimeSpan.FromTicks(completed[index].Time).TotalSeconds - rows[index].EndSeconds) <= 1e-7;

            Cycle? Measure(int first, int last)
            {
                if (rows[first].StepId != sequence.Steps[0].Id) return null;
                var totals = new double[5];
                var intervals = new List<(string StepId, double Duration, double End, bool Waiting)>();
                double begin = 0, longest = 0, waiting = 0, receiving = 0;
                string? longestStep = null;
                for (int i = first; i <= last; i++)
                {
                    var row = rows[i];
                    if (!byId.TryGetValue(row.StepId, out int index)) return null;
                    var step = sequence.Steps[index];
                    if (completed is not null && !MatchesEvent(i)) return null;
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
                    if (step.Action == SequenceStepAction.ReceiveUnitWorkpiece) receiving += duration;
                    else totals[category] += duration;
                    bool isWait = category is 0 or 3 || step.Action == SequenceStepAction.WaitAxisDone;
                    if (isWait) waiting += duration;
                    if (step.Action != SequenceStepAction.Complete)
                        intervals.Add((step.Id, duration, row.EndSeconds, isWait || step.Action == SequenceStepAction.ReceiveUnitWorkpiece));
                    if (duration > longest && step.Action != SequenceStepAction.Complete)
                        (longest, longestStep) = (duration, row.StepId);
                }
                return longestStep is null ? null : new Cycle(unit, number, rows[last].EndSeconds - begin, totals[0], totals[1],
                    totals[2], totals[3], totals[4], ScreenNames.Step(sequence, longestStep), longest)
                {
                    SequenceId = sequence.Id, StartSeconds = begin, EndSeconds = rows[last].EndSeconds,
                    LongestStepId = longestStep, WaitSteps = waiting, ReceiveSeconds = receiving, Intervals = intervals
                };
            }
        }
    }
}
