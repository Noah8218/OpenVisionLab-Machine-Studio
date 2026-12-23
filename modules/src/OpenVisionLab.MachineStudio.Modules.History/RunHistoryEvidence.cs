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

    internal static string RepeatStatistics(RunHistoryEntry current, IEnumerable<RunHistoryEntry> entries) =>
        RepeatStatistics(current, RunProductionComparison.Matching(current, entries));

    internal static string RepeatStatistics(RunHistoryEntry current, RunProductionComparison.Repetitions groupStats)
    {
        var runs = groupStats.Runs;
        if (runs.Length < 2) return string.Empty;
        var faults = runs.Where(run => run.Outcome == "Faulted").ToArray();
        int stopped = runs.Count(run => run.Outcome == "Stopped");
        int denominator = runs.Length - stopped;
        string summary = denominator == 0 ? RunProductionComparison.Text("Stopped", stopped) :
            string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Repeated.Summary"),
                runs.Length, faults.Length, 100d * faults.Length / denominator, stopped,
                runs.Count(run => run.FixedCycleNg > 0 || run.Products.Any(product => product.Verdict == "NG")));
        if (stopped > 0 && denominator > 0) summary += Environment.NewLine + RunProductionComparison.Text("Basis", denominator);
        if (groupStats.DifferentInputs + groupStats.UnverifiedInputs > 0)
            summary += Environment.NewLine + RunProductionComparison.Text("InputCounts",
                runs.Length - groupStats.DifferentInputs - groupStats.UnverifiedInputs, runs.Length,
                groupStats.DifferentInputs, groupStats.UnverifiedInputs);
        if (groupStats.Limited) summary += Environment.NewLine + RunProductionComparison.Text("Legacy");
        var recurring = faults.Where(run => !string.IsNullOrWhiteSpace(run.FaultSequenceId) && !string.IsNullOrWhiteSpace(run.FaultStepId))
            .GroupBy(run => (run.FaultSequenceId, run.FaultStepId)).Where(group => group.Count() > 1)
            .OrderByDescending(group => group.Count());
        foreach (var group in recurring)
        {
            var (sequence, step) = group.Key;
            if (current.AppliedRecipe?.Sequences.Any(item => item.Id == sequence && item.Steps.Any(s => s.Id == step)) != true) continue;
            summary += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Repeated.Fault"),
                ScreenNames.Sequence(current.AppliedRecipe, sequence), ScreenNames.Step(current.AppliedRecipe, sequence, step), group.Count());
        }
        return summary;
    }

    internal sealed record Difference(string Text, string? SequenceId = null, string? StepId = null);
    internal readonly record struct Feed(string Unit, int Number);
    private sealed record Observation(string Sequence, string Step, string State, double? Seconds, long Order,
        Feed? Product, int Visit, RunCaptureRecord? Capture = null);

    // Match physical products by feed lane and ordinal. Instance IDs are local to one run.
    internal static string CompareRoutes(RunHistoryEntry baseline, RunHistoryEntry selected)
    {
        var a = baseline.Record;
        var b = selected.Record;
        if (a.ActualFeedCount == 0 && b.ActualFeedCount == 0) return string.Empty;
        if (string.IsNullOrWhiteSpace(a.RecipeId) || a.RecipeId != b.RecipeId || a.Scope != b.Scope ||
            Routes(a) is not { } left || Routes(b) is not { } right || !left.Keys.ToHashSet().SetEquals(right.Keys))
            return T("PathsUnknown");

        int changed = 0, toOk = 0, toNg = 0, missing = 0;
        var paths = new List<(Feed Feed, string Before, string After)>();
        foreach (var (feed, oldPath) in left.OrderBy(row => row.Key.Unit, StringComparer.Ordinal).ThenBy(row => row.Key.Number))
        {
            var newPath = right[feed];
            bool pathChanged = oldPath.Exit.ExitPositionId != newPath.Exit.ExitPositionId || oldPath.Exit.UnitId != newPath.Exit.UnitId ||
                !oldPath.Transfers.Select(Key).SequenceEqual(newPath.Transfers.Select(Key));
            bool judged = oldPath.Exit.Verdict is "OK" or "NG" && newPath.Exit.Verdict is "OK" or "NG";
            bool verdictChanged = judged && oldPath.Exit.Verdict != newPath.Exit.Verdict;
            if (!judged) missing++;
            if (verdictChanged && newPath.Exit.Verdict == "OK") toOk++;
            if (verdictChanged && newPath.Exit.Verdict == "NG") toNg++;
            if (!pathChanged && !verdictChanged) continue;
            if (pathChanged) changed++;
            paths.Add((feed, Describe(baseline, oldPath), Describe(selected, newPath)));

            string Describe(RunHistoryEntry entry, RecordedPath path)
            {
                var recipe = entry.AppliedRecipe;
                var stops = new List<string> { ScreenNames.UnitOrSequence(recipe, feed.Unit, null) };
                foreach (var transfer in path.Transfers)
                {
                    stops.Add(ScreenNames.Target(recipe, transfer.PositionId));
                    stops.Add(ScreenNames.UnitOrSequence(recipe, transfer.DestinationUnitId, null));
                }
                var exit = path.Exit;
                stops.Add(!string.IsNullOrWhiteSpace(exit.ExitRoute) && exit.ExitRoute != exit.ExitPositionId
                    ? exit.ExitRoute : ScreenNames.Target(recipe, exit.ExitPositionId));
                var route = string.Join(" → ", stops);
                return exit.Verdict is "OK" or "NG" ? $"{exit.Verdict} · {route}" : route;
            }
        }
        var rows = new List<string>();
        for (int start = 0; start < paths.Count;)
        {
            var item = paths[start];
            int end = start;
            while (end + 1 < paths.Count && paths[end + 1] is var next && item.Feed.Unit == next.Feed.Unit &&
                next.Feed.Number == paths[end].Feed.Number + 1 && item.Before == next.Before && item.After == next.After)
                end++;
            var range = start == end ? item.Feed.Number.ToString(CultureInfo.CurrentCulture)
                : $"{item.Feed.Number}–{paths[end].Feed.Number}";
            rows.Add(Format("PathPair", range, item.Before, item.After, Environment.NewLine));
            start = end + 1;
        }
        if (missing < left.Count || left.Values.Concat(right.Values).Any(p => p.Exit.Verdict is "OK" or "NG"))
            rows.Insert(0, Format("VerdictCounts", toNg, toOk, missing));
        rows.Insert(0, Format("PathCounts", left.Count, changed));
        return string.Join(Environment.NewLine, rows);

        static (string, string, string, string) Key(RunMaterialHandoffRecord move) =>
            (move.SourceUnitId, move.DestinationUnitId, move.PositionId, move.Action);
    }

    private sealed record RecordedPath(RunProductRecord Exit, RunMaterialHandoffRecord[] Transfers);

    private static Dictionary<Feed, RecordedPath>? Routes(MachineRunRecord run)
    {
        if (run.Outcome != "Completed" || run.ActualFeedCount is not > 0 ||
            run.TimingEvidence is not { Truncated: false, Products: not null } timing ||
            Products(timing) is not { } feeds || feeds.Count != run.ActualFeedCount ||
            RunProductCoverage.From(run) is not { IsIncomplete: false }) return null;
        var moves = run.MaterialHandoffs ?? [];
        if (moves.Any(move => !feeds.ContainsKey(move.ProductId)) ||
            moves.DistinctBy(move => (move.ProductId, move.Ordinal)).Count() != moves.Count) return null;
        var byProduct = moves.OrderBy(move => move.Ordinal).ToLookup(move => move.ProductId);
        var paths = new Dictionary<Feed, RecordedPath>();
        foreach (var product in run.Products.Where(item => item.IdentityKind == "Instance"))
        {
            if (product.State != "Exited" || string.IsNullOrWhiteSpace(product.ExitPositionId) ||
                !feeds.TryGetValue(product.Id, out var feed)) return null;
            var transfers = byProduct[product.Id].ToArray();
            if (product.UnitId is { Length: > 0 } unit && unit != feed.Unit &&
                !transfers.Any(move => move.DestinationUnitId == unit)) return null;
            if (!paths.TryAdd(feed, new(product, transfers))) return null;
        }
        return paths.Count == feeds.Count ? paths : null;
    }

    internal static string FirstDifference(RunHistoryEntry baseline, RunHistoryEntry selected, IReadOnlyList<RunComparisonCapturePair> pairs) =>
        Compare(baseline, selected, pairs).Text;

    internal static Difference Compare(RunHistoryEntry baseline, RunHistoryEntry selected, IReadOnlyList<RunComparisonCapturePair> pairs)
    {
        static string[] Scope(string? scope) => (scope ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var leftScope = Scope(baseline.Record.Scope);
        var rightScope = Scope(selected.Record.Scope);
        if (string.IsNullOrWhiteSpace(baseline.Record.RecipeId) || baseline.Record.RecipeId != selected.Record.RecipeId ||
            leftScope.Distinct().Count() != leftScope.Length || rightScope.Distinct().Count() != rightScope.Length ||
            !leftScope.ToHashSet().SetEquals(rightScope) || baseline.Record.TimingEvidence is not { Truncated: false } a ||
            selected.Record.TimingEvidence is not { Truncated: false } b) return new(T("Unknown"));

        bool concurrent = a.Events.Concat(b.Events).Select(item => item.SequenceId).Distinct().Skip(1).Any();
        var leftProducts = Products(a);
        var rightProducts = Products(b);
        if (leftProducts is null || rightProducts is null ||
            concurrent && !leftProducts.Values.ToHashSet().SetEquals(rightProducts.Values) ||
            Observed(baseline, concurrent, leftProducts) is not { Count: > 0 } left ||
            Observed(selected, concurrent, rightProducts) is not { Count: > 0 } right) return new(T("Unknown"));

        var differences = StepDifferences(baseline, selected, left, right, pairs, concurrent);
        if (FirstSignalDifference(baseline, selected, pairs) is { } signal) differences.Add(signal);
        if (HandoffDifference(baseline, selected, leftProducts, rightProducts) is { } handoff) differences.Add(handoff);
        if (WaitDifference(baseline, selected) is { } wait) differences.Add(wait);
        if (differences.Count == 0)
            return new(T(baseline.Record.Outcome == selected.Record.Outcome ? "None" : "Unknown"));
        var unknown = T("Unknown");
        var incomplete = differences.Any(item => item.Text == unknown);
        var first = incomplete ? null : differences.FirstOrDefault(item => item.StepId is not null);
        var sections = differences.Select(item => item.Text).Distinct().ToList();
        if (incomplete && sections.Count > 1)
        {
            sections.Remove(unknown);
            sections.Add(T("IncompleteComparison"));
        }
        return new(string.Join(Environment.NewLine + Environment.NewLine, sections), first?.SequenceId, first?.StepId);
    }

    private static Difference? FirstSignalDifference(RunHistoryEntry baseline, RunHistoryEntry selected, IReadOnlyList<RunComparisonCapturePair> pairs)
    {
        if (baseline.Record.SceneEvents is not { Count: > 0 } before || selected.Record.SceneEvents is not { Count: > 0 } after
            || baseline.AppliedRecipe is null || selected.AppliedRecipe is null) return null;
        var left = before.Where(scene => scene.Kind == "capture").ToLookup(scene => (scene.CameraId, scene.AcquisitionId));
        var right = after.Where(scene => scene.Kind == "capture").ToLookup(scene => (scene.CameraId, scene.AcquisitionId));
        // Capture matching orders the selected run by acquisition and rejects ambiguous step visits.
        foreach (var pair in pairs)
        {
            if (pair.Baseline?.Record is not { SequenceLocation: { } location } a || pair.Selected?.Record is not { SequenceLocation: { } target } b
                || string.IsNullOrWhiteSpace(a.AcquisitionId) || string.IsNullOrWhiteSpace(b.AcquisitionId)
                || left[(a.CameraId, a.AcquisitionId)].Take(2).ToArray() is not [var first]
                || right[(b.CameraId, b.AcquisitionId)].Take(2).ToArray() is not [var second]) continue;
            if (ArchivedRunSceneViewModel.ReadSceneSignals(first, baseline.AppliedRecipe) is not { Count: > 0 } original
                || ArchivedRunSceneViewModel.ReadSceneSignals(second, selected.AppliedRecipe) is not { Count: > 0 } changed) continue;
            var state = original.ToDictionary(signal => (signal.Id, signal.Kind), signal => signal.Value);
            foreach (var signal in changed)
            {
                if (!state.TryGetValue((signal.Id, signal.Kind), out var value) || value == signal.Value) continue;
                string DescribeSignal(string side, RunHistoryEntry run, RunSceneEvent scene, bool on) =>
                    Format("SignalValue", Format(side, run.RunText), Time(scene.SimulationSeconds - run.Record.StartedSimulationSeconds),
                        ScreenNames.Signal(run.AppliedRecipe!, signal.Id), OpenVisionLanguageService.T(on ? "Shell.SignalOn" : "Shell.SignalOff"));
                var text = string.Join(Environment.NewLine,
                    Format("SignalChange", ScreenNames.Step(baseline.AppliedRecipe, location.SequenceId, location.StepId)),
                    DescribeSignal("Baseline", baseline, first, value), DescribeSignal("Selected", selected, second, signal.Value));
                return Action(selected, target.SequenceId, target.StepId) is null ? new(text) : new(text, target.SequenceId, target.StepId);
            }
        }
        return null;
    }

    private static List<Difference> StepDifferences(RunHistoryEntry baseline, RunHistoryEntry selected,
        List<Observation> left, List<Observation> right, IReadOnlyList<RunComparisonCapturePair> pairs, bool concurrent)
    {
        var original = left.ToLookup(point => (point.Sequence, point.Product));
        var current = right.ToLookup(point => (point.Sequence, point.Product));
        var changed = new List<(long Order, Difference Value)>();
        bool incomplete = false;
        var byCapture = pairs.Where(pair => pair.Selected is not null).ToLookup(pair => pair.Selected!.Record, ReferenceEqualityComparer.Instance);
        foreach (var lane in current.Select(group => group.Key).Union(original.Select(group => group.Key)))
        {
            var previous = original[lane].ToArray();
            var next = current[lane].ToArray();
            bool found = false;
            for (int i = 0; i < Math.Min(previous.Length, next.Length); i++)
            {
                var a = previous[i];
                var b = next[i];
                if ((a.Capture is not null || b.Capture is not null) &&
                    (a.Capture is null || b.Capture is null || byCapture[b.Capture].Take(2).ToArray() is not [var pair] ||
                     !ReferenceEquals(pair.Baseline?.Record, a.Capture)))
                { incomplete = true; break; }
                var before = Action(baseline, a.Sequence, a.Step);
                var after = Action(selected, b.Sequence, b.Step);
                if (before is null || after is null) { incomplete = true; break; }
                if (a.Step == b.Step && a.Visit == b.Visit && before.Action == after.Action &&
                    before.TargetId == after.TargetId && a.State == b.State) continue;
                string text = string.Join(Environment.NewLine, Describe("Baseline", baseline, a, before),
                    Describe("Selected", selected, b, after), T("Explain"));
                if (concurrent) text = ScreenNames.Sequence(selected.AppliedRecipe, b.Sequence) + Environment.NewLine + text;
                changed.Add((b.Order, new(text, b.Sequence, b.Step)));
                found = true;
                break;
            }
            if (!found && previous.Length != next.Length) incomplete = true;
        }
        var differences = changed.OrderBy(item => item.Order).Select(item => item.Value).DistinctBy(item => item.SequenceId).ToList();
        if (incomplete) differences.Add(new(T("Unknown")));
        return differences;
    }

    internal static Dictionary<string, Feed>? Products(RunTimingEvidence evidence)
    {
        var products = new Dictionary<string, Feed>(StringComparer.Ordinal);
        var feeds = new HashSet<Feed>();
        foreach (var product in evidence.Products)
        {
            var feed = new Feed(product.FeedUnitId, product.FeedNumber);
            if (string.IsNullOrWhiteSpace(product.Id) || string.IsNullOrWhiteSpace(feed.Unit) || feed.Number < 1 ||
                !products.TryAdd(product.Id, feed) || !feeds.Add(feed)) return null;
        }
        return products;
    }

    private static List<Observation>? Observed(RunHistoryEntry entry, bool concurrent, Dictionary<string, Feed> products)
    {
        var run = entry.Record;
        if (entry.AppliedRecipe is null) return null;
        var points = new List<Observation>();
        var visits = new Dictionary<(string, Feed?, string, bool), int>();
        long order = 0, time = 0;

        bool Add(string sequence, string step, string? product, string state, double? seconds, RunCaptureRecord? capture = null)
        {
            Feed? feed = null;
            if (concurrent && product is not null)
            {
                if (!products.TryGetValue(product, out var identity)) return false;
                feed = identity;
            }
            var key = (sequence, feed, step, capture is not null);
            int visit = visits[key] = visits.GetValueOrDefault(key) + 1;
            points.Add(new(sequence, step, state, seconds, order, feed, visit, capture));
            return true;
        }

        // The dispatcher numbers the complete stream. Split it only after checking each event against that stream.
        foreach (var item in run.TimingEvidence!.Events)
        {
            if (item.Time < time || item.Order != order + 1 || string.IsNullOrWhiteSpace(item.SequenceId) ||
                string.IsNullOrWhiteSpace(item.StepId)) return null;
            order = item.Order;
            time = item.Time;
            double seconds = TimeSpan.FromTicks(item.Time).TotalSeconds;
            if (item.Kind == RunTimingEventKind.StepCompleted)
            {
                if (!Add(item.SequenceId, item.StepId, item.ProductId, "Completed", seconds)) return null;
            }
            else if (item.Kind == RunTimingEventKind.ResultApplied)
            {
                var capture = Capture(run, item);
                if (capture?.Verdict is not ("OK" or "NG") ||
                    !Add(item.SequenceId, item.StepId, item.ProductId, capture.Verdict, seconds, capture)) return null;
            }
        }
        var stopped = (run.ConditionSteps ?? []).Where(item => item.StopTime is not null).ToArray();
        if (stopped.DistinctBy(item => item.SequenceId).Count() != stopped.Length) return null;
        foreach (var stop in stopped)
        {
            var elapsed = stop.StopTime!.Value.TotalSeconds - run.StartedSimulationSeconds;
            order++;
            if (!Add(stop.SequenceId, stop.StepId, stop.ProductId, stop.End == RunConditionStepEnd.TimedOut ? "Wait" : "Fault",
                elapsed >= 0 ? elapsed : null)) return null;
        }
        if (run.FaultSequenceId is { } sequence && run.FaultStepId is { } step && !stopped.Any(item => item.SequenceId == sequence))
        {
            order++;
            Add(sequence, step, null, "Fault", null);
        }
        return points;
    }

    private static Difference? HandoffDifference(RunHistoryEntry baseline, RunHistoryEntry selected,
        Dictionary<string, Feed> leftProducts, Dictionary<string, Feed> rightProducts)
    {
        var left = baseline.Record.MaterialHandoffs ?? [];
        var right = selected.Record.MaterialHandoffs ?? [];
        if (left.Count == 0 && right.Count == 0) return null;
        if (left.Count != right.Count || left.Any(item => !leftProducts.ContainsKey(item.ProductId)) ||
            right.Any(item => !rightProducts.ContainsKey(item.ProductId)) ||
            left.DistinctBy(item => (item.ProductId, item.Ordinal)).Count() != left.Count ||
            right.DistinctBy(item => (item.ProductId, item.Ordinal)).Count() != right.Count) return new(T("Unknown"));

        var byFeed = left.OrderBy(item => item.Ordinal).ToLookup(item => leftProducts[item.ProductId]);
        foreach (var group in right.OrderBy(item => item.Ordinal).GroupBy(item => rightProducts[item.ProductId]))
        {
            var previous = byFeed[group.Key].ToArray();
            if (previous.Length != group.Count()) return new(T("Unknown"));
            foreach (var (a, b) in previous.Zip(group))
            {
                if (a.SourceUnitId == b.SourceUnitId && a.DestinationUnitId == b.DestinationUnitId && a.Action == b.Action &&
                    a.PositionId == b.PositionId && a.RobotId == b.RobotId) continue;
                string DescribeMove(string side, RunHistoryEntry entry, RunMaterialHandoffRecord item)
                {
                    var recipe = entry.AppliedRecipe;
                    var source = ScreenNames.UnitOrSequence(recipe, item.SourceUnitId, null);
                    var destination = ScreenNames.UnitOrSequence(recipe, item.DestinationUnitId, null);
                    var action = item.Action switch { "Placed" => T("Place"), "Picked" => T("Pick"), _ => T("Transfer") };
                    var robot = item.RobotId is null ? "" : " · " + ScreenNames.Device(recipe, item.RobotId);
                    return $"{Format(side, entry.RunText)} · {action} · {source} → {destination} · {ScreenNames.Target(recipe, item.PositionId)}{robot}";
                }
                // Handoffs have no step id. Keep the evidence visible without inventing a navigation target.
                return new(string.Join(Environment.NewLine, T("HandoffChange"), DescribeMove("Baseline", baseline, a),
                    DescribeMove("Selected", selected, b)));
            }
        }
        return null;
    }

    private static Difference? WaitDifference(RunHistoryEntry baseline, RunHistoryEntry selected)
    {
        static RunSignalWaitDependency[]? Edges(RunHistoryEntry run)
        {
            var cycles = (run.Record.SignalWaits ?? []).Select(wait => wait?.Cycle()).ToArray();
            return cycles.Any(cycle => cycle is not { Count: > 0 }) ? null
                : cycles.SelectMany(cycle => cycle!).Distinct().ToArray();
        }
        var left = Edges(baseline);
        var right = Edges(selected);
        if (left is null || right is null || left.Length != right.Length
            || right.DistinctBy(edge => (edge.SequenceId, edge.WaitStepId)).Count() != right.Length)
            return new(T("Unknown"));
        var original = left.ToLookup(edge => (edge.SequenceId, edge.WaitStepId));
        foreach (var b in right)
        {
            if (original[(b.SequenceId, b.WaitStepId)].Take(2).ToArray() is not [var a] ||
                Action(selected, b.SequenceId, b.WaitStepId) is null || Action(baseline, a.SequenceId, a.WaitStepId) is null)
                return new(T("Unknown"));
            if ((a with { RemainingSeconds = null }) == (b with { RemainingSeconds = null })) continue;
            string DescribeWait(string side, RunHistoryEntry entry, RunSignalWaitDependency edge)
            {
                string Value(bool on) => OpenVisionLanguageService.T(on ? "Shell.SignalOn" : "Shell.SignalOff");
                var recipe = entry.AppliedRecipe!;
                var state = Format("WaitValue", ScreenNames.Signal(recipe, edge.SignalId), Value(edge.ObservedValue),
                    Value(edge.ExpectedValue), ScreenNames.Step(recipe, edge.WriterSequenceId, edge.WriterStepId));
                return $"{Format(side, entry.RunText)} · {ScreenNames.Sequence(recipe, edge.SequenceId)} · {ScreenNames.Step(recipe, edge.SequenceId, edge.WaitStepId)} · {state}";
            }
            return new(string.Join(Environment.NewLine, T("WaitChange"), DescribeWait("Baseline", baseline, a),
                DescribeWait("Selected", selected, b)), b.SequenceId, b.WaitStepId);
        }
        return null;
    }

    private static string Describe(string side, RunHistoryEntry entry, Observation point, SequenceStepDefinition step)
    {
        string target = step.Action is SequenceStepAction.WaitSignal or SequenceStepAction.SetSignal or SequenceStepAction.SetChannel
            ? ScreenNames.Signal(entry.AppliedRecipe!, step.TargetId) : ScreenNames.Target(entry.AppliedRecipe, step.TargetId);
        var state = point.Capture is null ? T(point.State) : point.State;
        string? visit = point.Product is { } feed
            ? Format("FeedVisit", ScreenNames.UnitOrSequence(entry.AppliedRecipe, feed.Unit, point.Sequence), feed.Number, point.Visit)
            : point.Visit > 1 ? Format("Visit", point.Visit) : null;
        var parts = new[] { Format(side, entry.RunText), Time(point.Seconds), visit, ScreenNames.Step(entry.AppliedRecipe, point.Sequence, point.Step), target, state };
        return string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static SequenceStepDefinition? Action(RunHistoryEntry entry, string sequence, string step) =>
        entry.AppliedRecipe?.Sequences.Where(item => item.Id == sequence).Take(2).ToArray() is [var owner] &&
        owner.Steps.Where(item => item.Id == step).Take(2).ToArray() is [var match] ? match : null;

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
