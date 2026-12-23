using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class RunProductionComparison
{
    private sealed record Settings(string Fingerprint, string Scope, int? Target, string Conditions, JsonNode? Runtime,
        bool HasConditions, string Inputs, bool HasInputs)
    {
        internal bool SameConditions(Settings other) => Conditions == other.Conditions && JsonNode.DeepEquals(Runtime, other.Runtime);
    }

    private sealed record Output(bool Fixed, int Completed, long Total, long Ng, double PerHour, int Alarms, int Stopped);
    private sealed record Completion(string Sequence, string? Unit, string Step, RunHistoryEvidence.Feed? Product, long Time);
    private sealed record Exit(string Verdict, string? Unit, string? Position, string? Route, int? Row, int? Column);
    private sealed record Replay(Completion[] Steps, Dictionary<RunHistoryEvidence.Feed, Exit> Exits);

    internal sealed record Repetitions(MachineRunRecord[] Runs, bool Limited, int DifferentInputs, int UnverifiedInputs);

    internal static bool SameRunSettings(RunHistoryEntry previous, RunHistoryEntry current) =>
        previous.Record.RecipeId == current.Record.RecipeId &&
        Identify(previous) is { HasConditions: true } left && Identify(current) is { HasConditions: true } right &&
        left.Scope == right.Scope && left.Target == right.Target && left.SameConditions(right);

    internal static Repetitions Matching(RunHistoryEntry current, IEnumerable<RunHistoryEntry> entries)
    {
        if (Identify(current) is not { } key) return new([], true, 0, 0);
        bool limited = !key.HasConditions || key.Target is null && !IsFixed(current.Record);
        int different = 0, unverified = 0;
        var same = new List<MachineRunRecord>();
        foreach (var entry in entries)
        {
            var record = entry.Record;
            if (record.RecipeId != current.Record.RecipeId || record.TargetFeedCount != key.Target ||
                record.Outcome is not ("Completed" or "Faulted" or "Stopped")) continue;
            var item = ReferenceEquals(entry.Record, current.Record) ? key : Identify(entry);
            if (item is null || key.Fingerprint != item.Fingerprint || item.Scope != key.Scope || !key.SameConditions(item)) continue;

            // Reaching fewer captures can itself be the result of an alarm.
            same.Add(record);
            if (!key.HasInputs || !item.HasInputs) unverified++;
            else if (item.Inputs != key.Inputs) different++;
        }
        return new(same.ToArray(), limited, different, unverified);
    }

    internal static string Describe(RunHistoryEntry baseline, RunHistoryEntry selected, IReadOnlyList<RunHistoryEntry> runs)
    {
        var a = baseline.Record;
        var b = selected.Record;
        if (a.Id == b.Id || string.IsNullOrWhiteSpace(a.Id) || string.IsNullOrWhiteSpace(b.Id) ||
            runs.Count(entry => entry.Record.Id == a.Id) != 1 || runs.Count(entry => entry.Record.Id == b.Id) != 1)
            return Text("Ambiguous");
        if (a.RecipeId != b.RecipeId || Identify(baseline) is not { } left || Identify(selected) is not { } right ||
            left.Scope != right.Scope) return Text("Scope");
        // Fixed jigs can have no material supply and hence no requested feed count.
        if (left.Target != right.Target || left.Target is < 0 ||
            left.Target is null && !(IsFixed(a) && IsFixed(b))) return Text("Target");
        if (!left.HasConditions || !right.HasConditions || !left.SameConditions(right)) return Text("Conditions");
        if (!left.HasInputs || !right.HasInputs || left.Inputs != right.Inputs) return Text("Input");
        if (left.Fingerprint == right.Fingerprint)
            return CompareReplay(baseline, selected) + Environment.NewLine + Text("Same");

        var previous = new List<MachineRunRecord>();
        var current = new List<MachineRunRecord>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in runs)
        {
            var run = entry.Record;
            if (run.RecipeId != a.RecipeId || run.TargetFeedCount != left.Target) continue;
            var item = ReferenceEquals(run, a) ? left : ReferenceEquals(run, b) ? right : Identify(entry);
            if (item is null || item.Scope != left.Scope || !item.SameConditions(left)) continue;
            var group = item.Fingerprint == left.Fingerprint ? previous : item.Fingerprint == right.Fingerprint ? current : null;
            if (group is null) continue;
            if (!item.HasInputs) return Text("Input");
            if (item.Inputs != left.Inputs) continue;
            if (string.IsNullOrWhiteSpace(run.Id) || !ids.Add(run.Id)) return Text("Ambiguous");
            group.Add(run);
        }
        if (!previous.Any(run => run.Id == a.Id) || !current.Any(run => run.Id == b.Id)) return Text("Ambiguous");
        if (Measure(previous) is not { } before || Measure(current) is not { } after) return Text("Output");
        if (before.Fixed != after.Fixed) return Text("Mixed");
        string Row(string side, RunHistoryEntry entry, Output data) =>
            Text(data.Fixed ? "Fixed" : "Flow", string.Format(CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("RunHistory.Route." + side), entry.RunText),
                data.Completed, data.Total, data.PerHour, data.Ng, 100d * data.Ng / data.Total) + Environment.NewLine +
            Text("Stops", data.Alarms, 100d * data.Alarms / (data.Completed + data.Alarms), data.Stopped);
        var lines = new List<string>
        {
            Text("Header"),
            Text(before.Fixed ? "FixedDelta" : "Delta", after.PerHour - before.PerHour,
                (after.PerHour / before.PerHour - 1) * 100, 3600 / before.PerHour, 3600 / after.PerHour)
        };
        var priorCycles = Cycles(previous, baseline.AppliedRecipe!);
        var nextCycles = Cycles(current, selected.AppliedRecipe!);
        foreach (var (sequence, prior) in priorCycles)
        {
            if (!nextCycles.TryGetValue(sequence, out var next)) continue;
            lines.Add(Text("CycleDelta", ScreenNames.Sequence(selected.AppliedRecipe, sequence),
                prior.Mean, next.Mean, next.Mean - prior.Mean, prior.Count, next.Count));
        }
        if (lines.Count == 2 && !before.Fixed) lines.Add(Text("NoCyclePair"));
        lines.Add(string.Empty);
        lines.Add(Row("Baseline", baseline, before));
        lines.Add(Row("Selected", selected, after));
        return string.Join(Environment.NewLine, lines);
    }

    private static Dictionary<string, (double Mean, int Count)> Cycles(
        IEnumerable<MachineRunRecord> runs, MachineProjectDocument recipe)
    {
        return runs.Where(run => run.Outcome == "Completed")
            .SelectMany(run => RunCycleBreakdown.Read(run, recipe))
            .Select(row => row.Value).OfType<RunCycleBreakdown.Cycle>()
            .GroupBy(cycle => cycle.SequenceId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (group.Average(cycle => cycle.Duration), group.Count()), StringComparer.Ordinal);
    }

    private static string CompareReplay(RunHistoryEntry baseline, RunHistoryEntry selected)
    {
        if (baseline.Record.Outcome != "Completed" || selected.Record.Outcome != "Completed") return Text("ReplayCompleted");
        if (IsFixed(baseline.Record) != IsFixed(selected.Record)) return Text("Mixed");
        if (ReadReplay(baseline) is not { } a || ReadReplay(selected) is not { } b ||
            !a.Exits.Keys.ToHashSet().SetEquals(b.Exits.Keys)) return Text("ReplayIncomplete");

        static (string, string?, string, RunHistoryEvidence.Feed?) Identity(Completion step) =>
            (step.Sequence, step.Unit, step.Step, step.Product);
        bool sameOrder = a.Steps.Select(Identity).SequenceEqual(b.Steps.Select(Identity));
        string steps = !sameOrder ? Text("ReplayOrder") :
            a.Steps.SequenceEqual(b.Steps) ? Text("ReplaySteps", a.Steps.Length) : Text("ReplayTime");
        int changed = a.Exits.Count(pair => b.Exits[pair.Key] != pair.Value);
        string verdicts = a.Exits.Count == 0 ? Text("ReplayFixed") :
            changed == 0 ? Text("ReplayVerdicts", a.Exits.Count) : Text("ReplayChanged", a.Exits.Count, changed);
        return steps + Environment.NewLine + verdicts;
    }

    private static Replay? ReadReplay(RunHistoryEntry entry)
    {
        var run = entry.Record;
        if (run.TimingEvidence is not { Truncated: false, Events.Count: > 0, Products: not null } timing ||
            RunProductCoverage.From(run) is { IsIncomplete: true } || RunHistoryEvidence.Products(timing) is not { } products ||
            Measure([run]) is not { } output) return null;
        var exits = new Dictionary<RunHistoryEvidence.Feed, Exit>();
        if (!output.Fixed)
        {
            // Measure has already checked exits, ownership and individual OK/NG verdicts.
            if (output.Total != run.ActualFeedCount || output.Total != products.Count ||
                !products.Keys.ToHashSet().SetEquals(run.FinalProductLedger!.ExitedProductIds)) return null;
            foreach (var product in run.Products)
            {
                if (product.IdentityKind != "Instance" || !products.TryGetValue(product.Id, out var feed)) continue;
                if (string.IsNullOrWhiteSpace(product.ExitPositionId) && string.IsNullOrWhiteSpace(product.ExitRoute)) return null;
                exits.Add(feed, new(product.Verdict!, product.UnitId, product.ExitPositionId, product.ExitRoute,
                    product.DestinationRow, product.DestinationColumn));
            }
        }

        var known = entry.AppliedRecipe!.Sequences.SelectMany(s => s.Steps.Select(step => (s.Id, step.Id))).ToHashSet();
        var steps = new List<Completion>();
        long order = 0, time = 0;
        double duration = Math.Round((run.EndedSimulationSeconds - run.StartedSimulationSeconds) * TimeSpan.TicksPerSecond);
        foreach (var item in timing.Events)
        {
            if (item.Order != ++order || item.Time < time || item.Time > duration) return null;
            time = item.Time;
            if (item.Kind != RunTimingEventKind.StepCompleted) continue;
            if (!known.Contains((item.SequenceId, item.StepId))) return null;
            RunHistoryEvidence.Feed? feed = null;
            if (item.ProductId is { } id)
            {
                if (!products.TryGetValue(id, out var product)) return null;
                feed = product;
            }
            steps.Add(new(item.SequenceId, item.UnitId, item.StepId, feed, item.Time));
        }
        if (steps.Count == 0 || run.StepDurations is { } totals && totals.Sum(t => (long)t.Completions) != steps.Count) return null;
        // Stable sorting preserves dispatcher order within each unit without comparing cross-unit interleaving.
        return new(steps.OrderBy(s => s.Sequence, StringComparer.Ordinal).ThenBy(s => s.Unit, StringComparer.Ordinal).ToArray(), exits);
    }

    private static bool IsFixed(MachineRunRecord run) => run.FixedCycleOk.HasValue || run.FixedCycleNg.HasValue;

    private static Settings? Identify(RunHistoryEntry entry)
    {
        var run = entry.Record;
        if (string.IsNullOrWhiteSpace(run.RecipeId) || entry.AppliedRecipe is not { } recipe || recipe.Id != run.RecipeId ||
            string.IsNullOrWhiteSpace(run.Scope)) return null;
        var scope = run.Scope.Split(',', StringSplitOptions.TrimEntries);
        if (scope.Any(string.IsNullOrWhiteSpace) || scope.Distinct().Count() != scope.Length) return null;
        try
        {
            var runtime = run.RuntimeSettingsJson is null ? null : JsonNode.Parse(run.RuntimeSettingsJson);
            var options = run.GetExecutionConditions();
            var conditions = JsonSerializer.Serialize(new { recipe.Simulation.Seed, recipe.Simulation.FixedStepMilliseconds,
                run.CondId, run.NgSampleInjected, Options = options });
            var captures = run.Captures.OrderBy(item => item.CameraId, StringComparer.Ordinal)
                .ThenBy(item => item.SequenceLocation?.AcceptedOrder ?? item.AcquisitionOrdinal).ToArray();
            bool verified = run.TimingEvidence?.Truncated != true &&
                captures.All(item => !string.IsNullOrWhiteSpace(item.CameraId) && item.ImageError is null &&
                    (item.ContentSha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit) ||
                     !string.IsNullOrWhiteSpace(item.IndustrialSampleKey) || !string.IsNullOrWhiteSpace(item.ProductSample?.SampleKey))) &&
                captures.GroupBy(item => item.CameraId).All(group => group.Count() == 1 ||
                    group.Select(item => item.SequenceLocation?.AcceptedOrder ?? item.AcquisitionOrdinal)
                        .Where(order => order > 0).Distinct().Count() == group.Count()) &&
                recipe.Sequences.Where(s => scope.Contains(s.Id)).SelectMany(s => s.Steps)
                    .Where(step => step.Action == SequenceStepAction.TriggerCamera)
                    .All(step => captures.Any(item => item.CameraId == step.TargetId));
            var inputs = JsonSerializer.Serialize(captures.Select(item => new
            {
                item.CameraId, item.IndustrialSampleKey, item.ProductSample, Hash = item.ContentSha256?.ToUpperInvariant(),
                Sequence = item.SequenceLocation?.SequenceId, Step = item.SequenceLocation?.StepId,
                Cycle = item.SequenceLocation?.Cycle, Visit = item.SequenceLocation?.Occurrence
            }));
            return new(RecipeQualification.FingerprintOf(recipe), string.Join(",", scope.Order(StringComparer.Ordinal)),
                run.TargetFeedCount, conditions, runtime, options is not null || runtime is JsonObject { Count: > 0 }, inputs, verified);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static Output? Measure(List<MachineRunRecord> runs)
    {
        int completed = 0, alarms = 0, stopped = 0;
        long total = 0, ng = 0;
        double seconds = 0;
        bool? fixedJig = null;
        foreach (var run in runs)
        {
            if (run.Outcome == "Stopped") { stopped++; continue; }
            if (run.Outcome == "Faulted") { alarms++; continue; }
            double elapsed = run.EndedSimulationSeconds - run.StartedSimulationSeconds;
            if (run.Outcome != "Completed" || run.StartedSimulationSeconds < 0 || !double.IsFinite(elapsed) || elapsed <= 0) return null;
            bool jig = IsFixed(run);
            if (fixedJig.HasValue && fixedJig != jig) return null;
            fixedJig = jig;
            if (jig)
            {
                long cycles = (long)(run.FixedCycleOk ?? 0) + (run.FixedCycleNg ?? 0);
                if (cycles <= 0 || run.FixedCycleOk < 0 || run.FixedCycleNg < 0 ||
                    run.FinalProductLedger?.ExitedProductIds.Count > 0 || run.Products.Any(p => p.IdentityKind == "Instance" && p.State == "Exited"))
                    return null;
                total += cycles;
                ng += run.FixedCycleNg ?? 0;
            }
            else
            {
                if (run.TargetFeedCount is not > 0 || run.ActualFeedCount != run.TargetFeedCount ||
                    run.FinalProductLedger is not { IsObserved: true, ExitedProductIds.Count: > 0 } ledger ||
                    ledger.ExitedProductIds.Distinct().Count() != ledger.ExitedProductIds.Count) return null;
                var products = run.Products.Where(p => p.IdentityKind == "Instance").ToLookup(p => p.Id);
                var owned = ledger.RunProductIds.ToHashSet(StringComparer.Ordinal);
                if (owned.Count != ledger.RunProductIds.Count || ledger.ExitedProductIds.Count > run.ActualFeedCount) return null;
                foreach (var id in ledger.ExitedProductIds)
                {
                    if (string.IsNullOrWhiteSpace(id) || !owned.Contains(id) ||
                        products[id].Take(2).ToArray() is not [{ State: "Exited", Verdict: "OK" or "NG" } product])
                        return null;
                    total++;
                    if (product.Verdict == "NG") ng++;
                }
            }
            completed++;
            seconds += elapsed;
        }
        double rate = total * 3600d / seconds;
        return completed > 0 && double.IsFinite(rate) && rate > 0 ? new(fixedJig == true, completed, total, ng, rate, alarms, stopped) : null;
    }

    internal static string Text(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Production." + key), values);
}
