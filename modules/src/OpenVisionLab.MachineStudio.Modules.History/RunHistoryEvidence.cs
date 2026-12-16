using System.Globalization;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>실행 기록을 읽을 때만 존재하는 제품별 시점. 실제 연결이 없으면 선택할 대상을 만들지 않는다.</summary>
public sealed record ProductRoutePoint(string Text, RunSceneEvent? Scene = null, RunStepRecord? Step = null, RunCaptureRecord? Capture = null)
{
    public bool CanOpen => Scene is not null || Step is not null || Capture is not null;
}

internal static class RunHistoryEvidence
{
    internal static IReadOnlyList<ProductRoutePoint> Route(RunHistoryEntry entry, RunProductRecord product, RecordedProductTimeline timeline)
    {
        var run = entry.Record;
        if (string.IsNullOrWhiteSpace(product.Id) || run.Products.Count(item => item.Id == product.Id) != 1) return [];
        var rows = new List<(double? Time, ProductRoutePoint Point)>();
        var linked = new HashSet<RunCaptureRecord>(ReferenceEqualityComparer.Instance);
        bool hasEjection = false;
        var stepTimes = (run.Steps ?? []).ToLookup(step => (step.SequenceId, step.StepId, Clock(step.EndSeconds)));
        var start = Clock(run.StartedSimulationSeconds);
        double? SinceStart(double? time) => time is { } value && Clock(value) is { } absolute && start is { } origin && absolute >= origin
            ? TimeSpan.FromTicks(absolute - origin).TotalSeconds : null;
        void Add(double? seconds, string text, RunSceneEvent? scene = null, RunStepRecord? step = null, RunCaptureRecord? capture = null)
        {
            if (capture is not null) linked.Add(capture);
            string link = scene is not null ? T("Scene") : step is not null ? T("Step") : capture is not null ? T("Image") : string.Empty;
            var caption = Time(seconds) + " · " + text + (link.Length == 0 ? "" : " · " + link);
            rows.Add((seconds, new(caption, scene, step, capture)));
        }

        if (run.TimingEvidence is { Truncated: false } evidence)
        {
            foreach (var item in evidence.Events.Where(item => item.ProductId == product.Id && item.Time >= 0 && item.Order > 0).OrderBy(item => item.Order))
            {
                double time = TimeSpan.FromTicks(item.Time).TotalSeconds;
                var action = Action(entry, item.SequenceId, item.StepId);
                var capture = Capture(run, item);
                var name = ScreenNames.Step(entry.AppliedRecipe, item.SequenceId, item.StepId);
                if (item.Kind == RunTimingEventKind.StepCompleted)
                {
                    if (action?.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.None or SequenceStepAction.Complete) continue;
                    var matched = stepTimes[(item.SequenceId, item.StepId, start + item.Time)].Take(2).ToArray();
                    string? title = action?.Action switch
                    {
                        SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.FeedWorkpiece => T("Feed"),
                        SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.EjectWorkpiece => T("Eject"),
                        SequenceStepAction.TransferUnitWorkpiece => T("Transfer"),
                        _ => null
                    };
                    hasEjection |= action?.Action is SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.EjectWorkpiece;
                    Add(time, title is null ? name : title + " · " + name, step: matched is [var step] ? step : null);
                }
                else
                {
                    var kind = item.Kind switch
                    {
                        RunTimingEventKind.CaptureAccepted => "Capture",
                        RunTimingEventKind.ResultApplied => "Result",
                        RunTimingEventKind.ResponseAccepted => "Response",
                        RunTimingEventKind.SortDecision => "Sort",
                        _ => null
                    };
                    if (kind is null) continue;
                    string verdict = kind == "Result" && capture?.Verdict is "OK" or "NG" ? " · " + capture.Verdict : "";
                    Add(time, T(kind) + " · " + name + verdict, capture: capture);
                }
            }
        }
        foreach (var observation in timeline.Observations(product.Id))
        {
            string place = observation is { X: double x, Y: double y } ? $"X {x:0.###} mm · Y {y:0.###} mm"
                : OpenVisionLanguageService.T("RunHistory.Scene.NoPosition");
            var scene = observation.Scene;
            Add(SinceStart(scene.SimulationSeconds), (scene.Kind == "capture" ? T("Exposure") : OpenVisionLanguageService.T("RunHistory.Scene.Tab")) + " · " + place, scene);
        }
        foreach (var move in run.RobotMoves ?? [])
            if (move.ProductId == product.Id) Add(SinceStart(move.Seconds), T(move.Placed ? "Place" : "Pick") + " · " + ScreenNames.Device(entry.AppliedRecipe, move.RobotId));
        foreach (var handoff in run.MaterialHandoffs ?? [])
        {
            if (handoff.ProductId != product.Id) continue;
            var source = ScreenNames.UnitOrSequence(entry.AppliedRecipe, handoff.SourceUnitId, null);
            var destination = ScreenNames.UnitOrSequence(entry.AppliedRecipe, handoff.DestinationUnitId, null);
            var action = handoff.Action switch { "Placed" => T("Place"), "Picked" => T("Pick"), _ => T("Transfer") };
            Add(SinceStart(handoff.Seconds), $"{action} · {source} → {destination} · {ScreenNames.Target(entry.AppliedRecipe, handoff.PositionId)}");
        }
        foreach (var capture in run.Captures.Where(capture => capture.ProductId == product.Id && !linked.Contains(capture)))
            Add(null, ScreenNames.Device(entry.AppliedRecipe, capture.CameraId)
                + (capture.Verdict is "OK" or "NG" ? " · " + capture.Verdict : ""), capture: capture);
        if (!hasEjection && product.ExitedSimulationSeconds is { } exited)
            Add(SinceStart(exited), T("Eject"));
        return rows.OrderBy(row => row.Time ?? double.PositiveInfinity).Select(row => row.Point).ToArray();
    }

    private sealed record Observation(string Sequence, string Step, string State, double? Seconds, RunCaptureRecord? Capture = null);

    internal static string FirstDifference(RunHistoryEntry baseline, RunHistoryEntry selected, IReadOnlyList<RunComparisonCapturePair> pairs)
    {
        if (string.IsNullOrWhiteSpace(baseline.Record.RecipeId) || baseline.Record.RecipeId != selected.Record.RecipeId || baseline.Record.Scope != selected.Record.Scope
            || Observed(baseline) is not { Count: > 0 } left || Observed(selected) is not { Count: > 0 } right
            || left[0].Sequence != right[0].Sequence) return T("Unknown");
        for (int index = 0; index < Math.Min(left.Count, right.Count); index++)
        {
            var a = left[index];
            var b = right[index];
            if (a.Capture is not null || b.Capture is not null)
            {
                if (a.Capture is null || b.Capture is null || !pairs.Any(pair =>
                    ReferenceEquals(pair.Baseline?.Record, a.Capture) && ReferenceEquals(pair.Selected?.Record, b.Capture))) return T("Unknown");
            }
            var before = Action(baseline, a.Sequence, a.Step);
            var after = Action(selected, b.Sequence, b.Step);
            if (before is null || after is null) return T("Unknown");
            if (a.Step == b.Step && before.Action == after.Action && before.TargetId == after.TargetId && a.State == b.State) continue;
            return string.Join(Environment.NewLine, Describe("Baseline", baseline, a, before), Describe("Selected", selected, b, after), T("Explain"));
        }
        return left.Count == right.Count && baseline.Record.Outcome == selected.Record.Outcome ? T("None") : T("Unknown");
    }

    private static List<Observation>? Observed(RunHistoryEntry entry)
    {
        var run = entry.Record;
        if (run.TimingEvidence is not { Truncated: false } evidence || entry.AppliedRecipe is null) return null;
        var points = new List<Observation>();
        long order = 0, time = 0;
        foreach (var item in evidence.Events)
        {
            if (item.Time < time || item.Order != order + 1 || points.Count > 0 && item.SequenceId != points[0].Sequence) return null;
            order = item.Order;
            time = item.Time;
            double seconds = TimeSpan.FromTicks(item.Time).TotalSeconds;
            if (item.Kind == RunTimingEventKind.StepCompleted)
                points.Add(new(item.SequenceId, item.StepId, "Completed", seconds));
            else if (item.Kind == RunTimingEventKind.ResultApplied)
            {
                var capture = Capture(run, item);
                if (capture?.Verdict is not ("OK" or "NG")) return null;
                points.Add(new(item.SequenceId, item.StepId, capture.Verdict, seconds, capture));
            }
        }
        var stopped = (run.ConditionSteps ?? []).Where(item => item.StopTime is not null).Take(2).ToArray();
        var known = stopped is [var stop] ? stop : null;
        if ((run.FaultSequenceId ?? known?.SequenceId) is { } sequence && (run.FaultStepId ?? known?.StepId) is { } step)
        {
            if (points.Count > 0 && sequence != points[0].Sequence) return null;
            var fault = known?.SequenceId == sequence && known.StepId == step ? known : null;
            var elapsed = fault?.StopTime?.TotalSeconds - run.StartedSimulationSeconds;
            points.Add(new(sequence, step, fault?.End == RunConditionStepEnd.TimedOut ? "Wait" : "Fault", elapsed >= 0 ? elapsed : null));
        }
        return points;
    }

    private static string Describe(string side, RunHistoryEntry entry, Observation point, SequenceStepDefinition step)
    {
        string target = step.Action is SequenceStepAction.WaitSignal or SequenceStepAction.SetSignal or SequenceStepAction.SetChannel
            ? ScreenNames.Signal(entry.AppliedRecipe!, step.TargetId) : ScreenNames.Target(entry.AppliedRecipe, step.TargetId);
        var state = point.Capture is null ? T(point.State) : point.State;
        var parts = new[] { Format(side, entry.RunText), Time(point.Seconds), ScreenNames.Step(entry.AppliedRecipe, point.Sequence, point.Step), target, state };
        return string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static SequenceStepDefinition? Action(RunHistoryEntry entry, string sequence, string step) =>
        entry.AppliedRecipe?.Sequences.FirstOrDefault(item => item.Id == sequence)?.Steps.FirstOrDefault(item => item.Id == step);

    private static RunCaptureRecord? Capture(MachineRunRecord run, RunTimingEvent item) =>
        !string.IsNullOrEmpty(item.CameraId) && !string.IsNullOrEmpty(item.AcquisitionId)
        && run.Captures.Where(capture => capture.CameraId == item.CameraId && capture.AcquisitionId == item.AcquisitionId).Take(2).ToArray() is [var match]
        && match.ProductId == item.ProductId ? match : null;

    private static long? Clock(double seconds) => seconds >= 0 && seconds < (1L << 52) / (double)TimeSpan.TicksPerSecond
        ? (long)Math.Round(seconds * TimeSpan.TicksPerSecond) : null;
    private static string Time(double? seconds) => seconds is { } time && double.IsFinite(time) && time >= 0 ? Format("Time", time) : T("NoTime");
    private static string T(string key) => OpenVisionLanguageService.T("RunHistory.Route." + key);
    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
