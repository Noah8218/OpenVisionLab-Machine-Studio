using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class AlarmCorrectionReview
{
    internal static string Describe(RunHistoryEntry baseline, RunHistoryEntry selected) =>
        Describe(baseline, selected, out _);

    internal static string Describe(RunHistoryEntry baseline, RunHistoryEntry selected, out bool limitReviewed)
    {
        limitReviewed = false;
        var a = baseline.Record;
        var b = selected.Record;
        if (a.Outcome != "Faulted" || a.FaultSequenceId is not { } sequence || a.FaultStepId is not { } step ||
            baseline.AppliedRecipe is not { } original || Find(original, sequence, step) is not { } before)
            return string.Empty;
        if (before.Action == SequenceStepAction.TransferUnitWorkpiece)
            return ReviewTransfer(a, b, original, selected.AppliedRecipe, sequence, before, out limitReviewed);
        if (before.Action != SequenceStepAction.WaitSignal) return string.Empty;
        var left = Visits(a, sequence, step);
        if (left is not { Length: > 0 } || !Timeout(a, left[^1], before)) return T("WaitNotRecorded");
        if (selected.AppliedRecipe is not { } current || Find(current, sequence, step) is not { Action: SequenceStepAction.WaitSignal } after ||
            WaitSignals(before) is not { } signals || WaitSignals(after) is not { } updated ||
            signals.Count != updated.Count || (signals.Count > 1 && before.AnySignal != after.AnySignal) ||
            signals.Any(pair => !updated.TryGetValue(pair.Key, out var expected) || expected != pair.Value ||
                Signal(original, pair.Key) is not { } kind || Signal(current, pair.Key) != kind)) return T("Unknown");

        // A single-feed default run may omit executionConditions. Do not infer defaults from absence alone.
        if (!SameConditions(a, b, original, current, sequence))
        {
            if (a.GetExecutionConditions() is not null || b.GetExecutionConditions() is not null) return T("Unknown");
            if (a.TargetFeedCount != 1 || a.ActualFeedCount != 1 || b.ActualFeedCount != 1 ||
                a.NgSampleInjected != b.NgSampleInjected || a.Captures.Count != 0 || b.Captures.Count != 0 ||
                a.TimingEvidence is not { Truncated: false, Products.Count: 1 } ||
                b.TimingEvidence is not { Truncated: false, Products.Count: 1 } ||
                string.IsNullOrWhiteSpace(left[^1].ProductId) || !OnlyLimitChanged(a, b, sequence, step) ||
                !SameConditions(a, b, original, current, sequence, allowRecordedDefaults: true))
                return T("ConditionsNotVerified");
        }

        var targets = signals.Keys.ToHashSet(StringComparer.Ordinal);
        var right = Visits(b, sequence, step);
        if (right is null || right.Length < left.Length || !ValidVisits(left, targets) || !ValidVisits(right, targets))
            return T("Unknown");
        var oldWait = left[^1];
        var newWait = right[left.Length - 1];
        if (!SameProduct(a, oldWait, b, newWait)) return T("Unknown");
        bool repeated = right.Length == left.Length && Timeout(b, newWait, after);
        bool passed = b.Outcome == "Completed" && b.FaultSequenceId is null && b.FaultStepId is null && b.Faults.Count == 0 &&
            right.All(visit => visit.End == RunConditionStepEnd.Completed && visit.AlarmTargetId is null &&
                visit.StopTime is null && visit.FailureCode is null);
        string unit = ScreenNames.Sequence(original, sequence), name = ScreenNames.Step(original, sequence, step);
        string title;
        if (signals.Count == 1)
            title = Format("Target", unit, name, ScreenNames.Signal(original, before.TargetId), OnOff(signals[before.TargetId]), left.Length);
        else
        {
            var oldValues = ObservedSignals(a, oldWait, original);
            var newValues = ObservedSignals(b, newWait, current);
            var lines = new List<string> { Format("Compound", unit, name, before.AnySignal ? "OR" : "AND", left.Length) };
            foreach (var (id, expected) in signals)
                lines.Add(Format("Signal", ScreenNames.Signal(original, id), OnOff(expected),
                    oldValues.GetValueOrDefault(id, T("Unobserved")), newValues.GetValueOrDefault(id, T("Unobserved"))));
            title = string.Join(Environment.NewLine, lines);
        }
        string Limit(int ms) => ms == 0 ? OpenVisionLanguageService.T("SimObservation.NoLimit") : $"{ms} ms";
        return string.Join(Environment.NewLine, T(repeated ? "Repeated" : passed ? "Passed" : "Unknown"), title,
            Format("Limits", Limit(before.TimeoutMs), Limit(after.TimeoutMs), Duration(oldWait), Duration(newWait)));
    }

    private static SequenceStepDefinition? Find(MachineProjectDocument project, string sequence, string step) =>
        project.Sequences.Where(item => item.Id == sequence).Take(2).ToArray() is [var owner] &&
        owner.Steps.Where(item => item.Id == step).Take(2).ToArray() is [var target] ? target : null;

    private static string ReviewTransfer(MachineRunRecord a, MachineRunRecord b, MachineProjectDocument original,
        MachineProjectDocument? current, string sequence, SequenceStepDefinition before, out bool limitReviewed)
    {
        limitReviewed = false;
        if (current is null || Find(current, sequence, before.Id) is not { Action: SequenceStepAction.TransferUnitWorkpiece } after ||
            before.DestinationUnitId is not { Length: > 0 } destination ||
            !SameConditions(a, b, original, current, sequence, allowRecordedDefaults: true) ||
            a.TargetFeedCount is not > 0 || a.ActualFeedCount is not > 0 || b.ActualFeedCount is not > 0 ||
            a.NgSampleInjected != b.NgSampleInjected || a.TimingEvidence is not { Truncated: false } oldTiming ||
            b.TimingEvidence is not { Truncated: false } newTiming || !OnlyLimitChanged(a, b, sequence, before.Id)) return T("TransferUnknown");

        var source = original.Sequences.Single(s => s.Id == sequence).UnitId;
        if (string.IsNullOrEmpty(source) || source == destination ||
            Index(a, oldTiming) is not { } oldProducts || Index(b, newTiming) is not { } newProducts ||
            oldProducts.Any(pair => !newProducts.TryGetValue(pair.Key, out var product) ||
                pair.Value.NgSample != product.NgSample)) return T("TransferUnknown");

        var previous = Transfers(a, oldTiming);
        var next = Transfers(b, newTiming);
        if (previous is null || next is null ||
            oldProducts.Any(p => p.Key.Unit == source && p.Value.UnitId == destination && !previous.Contains(p.Value.Id)) ||
            newProducts.Any(p => p.Key.Unit == source && p.Value.UnitId == destination && !next.Contains(p.Value.Id)))
            return T("TransferUnknown");
        // A fault record does not carry an instance ID. Do not guess when two products could be waiting.
        bool Waiting(KeyValuePair<RunHistoryEvidence.Feed, RunProductRecord> p, HashSet<string> sent) =>
            p.Key.Unit == source && p.Value.UnitId == source && p.Value.State != "Exited" && !sent.Contains(p.Value.Id);
        var pending = oldProducts.Where(p => Waiting(p, previous)).Take(2).ToArray();
        if (pending is not [var stopped]) return T("TransferUnknown");
        var retry = newProducts[stopped.Key];
        if (oldProducts.Any(p => previous.Contains(p.Value.Id) && !next.Contains(newProducts[p.Key].Id)))
            return T("TransferUnknown");
        bool repeated = b.Outcome == "Faulted" && b.FaultSequenceId == sequence && b.FaultStepId == before.Id &&
            newProducts.Where(p => Waiting(p, next)).Select(p => p.Key).SequenceEqual([stopped.Key]);
        bool passed = b.Outcome == "Completed" && b.FaultStepId is null && b.FaultSequenceId is null &&
            b.Faults.Count == 0 && b.ActualFeedCount == b.TargetFeedCount && next.Contains(retry.Id);
        if (!repeated && !passed) return T("TransferUnknown");

        static Dictionary<RunHistoryEvidence.Feed, RunProductRecord>? Index(MachineRunRecord run, RunTimingEvidence evidence)
        {
            if (RunHistoryEvidence.Products(evidence) is not { } feeds || feeds.Count != run.ActualFeedCount ||
                run.ActualFeedCount > run.TargetFeedCount) return null;
            var result = new Dictionary<RunHistoryEvidence.Feed, RunProductRecord>();
            foreach (var product in run.Products.Where(p => p.IdentityKind == "Instance"))
                if (!feeds.TryGetValue(product.Id, out var feed) || !result.TryAdd(feed, product)) return null;
            return result.Count == feeds.Count ? result : null;
        }

        HashSet<string>? Transfers(MachineRunRecord run, RunTimingEvidence evidence)
        {
            var completed = evidence.Events.Where(e => e.Kind == RunTimingEventKind.StepCompleted &&
                e.SequenceId == sequence && e.StepId == before.Id).Select(e => e.ProductId).ToArray();
            var received = (run.MaterialHandoffs ?? []).Where(h => h.SourceUnitId == source &&
                h.DestinationUnitId == destination && h.Action == "Picked").Select(h => h.ProductId).ToArray();
            var ids = received.ToHashSet(StringComparer.Ordinal);
            if (ids.Count != received.Length || completed.Length != ids.Count || completed.Any(string.IsNullOrWhiteSpace) ||
                !ids.SetEquals(completed!) || !ids.IsSubsetOf(evidence.Products.Select(p => p.Id))) return null;
            return ids;
        }

        limitReviewed = true;
        string Limit(int value) => value == 0 ? OpenVisionLanguageService.T("SimObservation.NoLimit") : $"{value} ms";
        return T(repeated ? "TransferRepeated" : "TransferPassed") + Environment.NewLine +
            Format("TransferLimits", ScreenNames.Step(original, sequence, before.Id), Limit(before.TimeoutMs), Limit(after.TimeoutMs)) +
            (a.TargetFeedCount > 1 ? Environment.NewLine + Format("Feed", ScreenNames.UnitOrSequence(original, source, null), stopped.Key.Number) : string.Empty);
    }

    private static bool OnlyLimitChanged(MachineRunRecord a, MachineRunRecord b, string sequence, string step)
    {
        JsonNode? Comparable(string? json)
        {
            if (json is null || JsonNode.Parse(json) is not JsonObject root ||
                root["sequences"] is not JsonArray sequences) return null;
            var owner = sequences.FirstOrDefault(s => s?["id"]?.ToString() == sequence);
            if (owner?["steps"] is not JsonArray steps ||
                steps.FirstOrDefault(s => s?["id"]?.ToString() == step) is not JsonObject target) return null;
            root.Remove("modifiedAt");
            target.Remove("timeoutMs");
            return root;
        }
        try { return Comparable(a.AppliedRecipeJson) is { } old && JsonNode.DeepEquals(old, Comparable(b.AppliedRecipeJson)); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    private static ChannelKind? Signal(MachineProjectDocument project, string id) =>
        project.Channels.Where(channel => channel.Id == id).Take(2).ToArray() is [var signal] &&
        signal.Kind is ChannelKind.DigitalInput or ChannelKind.DigitalOutput ? signal.Kind : null;

    private static Dictionary<string, bool>? WaitSignals(SequenceStepDefinition step)
    {
        if (string.IsNullOrWhiteSpace(step.TargetId) || SequenceStepNameBuilder.Signal(step.Parameter) is not bool expected) return null;
        var signals = new Dictionary<string, bool>(StringComparer.Ordinal) { [step.TargetId] = expected };
        foreach (var signal in step.AdditionalSignals ?? [])
            if (string.IsNullOrWhiteSpace(signal?.SignalId) || !signals.TryAdd(signal.SignalId, signal.ExpectedValue)) return null;
        return signals;
    }

    private static Dictionary<string, string> ObservedSignals(MachineRunRecord run, RunConditionStepRecord wait, MachineProjectDocument recipe)
    {
        var scenes = run.SceneEvents?.Where(scene => scene.SimulationSeconds == wait.EndTime!.Value.TotalSeconds &&
            (wait.End == RunConditionStepEnd.TimedOut ? scene is { Kind: "alarm", Code: "SequenceFaulted" }
                : wait.End == RunConditionStepEnd.Completed && scene.Kind == "capture")).Take(2).ToArray();
        return scenes is [var scene] && ArchivedRunSceneViewModel.ReadSceneSignals(scene, recipe) is { } values
            ? values.ToDictionary(value => value.Id, value => OnOff(value.Value), StringComparer.Ordinal) : [];
    }

    private static string OnOff(bool value) => OpenVisionLanguageService.T(value ? "Shell.SignalOn" : "Shell.SignalOff");

    private static RunConditionStepRecord[]? Visits(MachineRunRecord run, string sequence, string step) =>
        run.ConditionSteps?.Where(visit => visit.SequenceId == sequence && visit.StepId == step).ToArray();

    private static bool ValidVisits(RunConditionStepRecord[] visits, HashSet<string> signals)
    {
        var previous = TimeSpan.Zero;
        foreach (var visit in visits)
        {
            if (visit.TargetIds is null || visit.TargetIds.Count != signals.Count || !signals.SetEquals(visit.TargetIds) || visit.StartTime < previous ||
                visit.EndTime is not { } end || end <= visit.StartTime || visit.End == RunConditionStepEnd.Unobserved) return false;
            previous = end;
        }
        return true;
    }

    private static double Duration(RunConditionStepRecord visit) => (visit.EndTime!.Value - visit.StartTime).TotalMilliseconds;

    private static bool Timeout(MachineRunRecord run, RunConditionStepRecord visit, SequenceStepDefinition step) =>
        run.Outcome == "Faulted" && run.FaultSequenceId == visit.SequenceId && run.FaultStepId == visit.StepId &&
        visit.End == RunConditionStepEnd.TimedOut && step.TimeoutMs > 0 &&
        visit.AlarmTargetId == (step.AdditionalSignals is { Count: > 0 } ? null : step.TargetId) &&
        visit.FailureCode is null or "StepTimedOut" && visit.StartTime >= TimeSpan.Zero && visit.EndTime is { } end &&
        visit.StopTime >= end && Duration(visit) >= step.TimeoutMs;

    private static bool SameProduct(MachineRunRecord a, RunConditionStepRecord left, MachineRunRecord b, RunConditionStepRecord right)
    {
        if (left.ProductId is null || right.ProductId is null) return left.ProductId == right.ProductId;
        static RunTimingProduct? Match(MachineRunRecord run, string id) =>
            run.TimingEvidence?.Products.Where(p => p.Id == id).Take(2).ToArray() is [var product] &&
            !string.IsNullOrWhiteSpace(product.FeedUnitId) && product.FeedNumber > 0 &&
            run.TimingEvidence.Products.Count(p => p.FeedUnitId == product.FeedUnitId && p.FeedNumber == product.FeedNumber) == 1
                ? product : null;
        return Match(a, left.ProductId) is { } first && Match(b, right.ProductId) is { } second &&
            first.FeedUnitId == second.FeedUnitId && first.FeedNumber == second.FeedNumber;
    }

    private static bool SameConditions(MachineRunRecord a, MachineRunRecord b, MachineProjectDocument original,
        MachineProjectDocument current, string sequence, bool allowRecordedDefaults = false)
    {
        if (a.Id == b.Id || string.IsNullOrWhiteSpace(a.RecipeId) || a.RecipeId != b.RecipeId ||
            a.RecipeId != original.Id || b.RecipeId != current.Id || original.Simulation.Seed != current.Simulation.Seed ||
            original.Simulation.FixedStepMilliseconds != current.Simulation.FixedStepMilliseconds || a.TargetFeedCount != b.TargetFeedCount ||
            a.TimingEvidence?.Truncated == true || b.TimingEvidence?.Truncated == true) return false;
        static string[] Scope(MachineRunRecord run) => (run.Scope ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var left = Scope(a);
        var right = Scope(b);
        if (!left.Contains(sequence) || left.Length != right.Length || left.Distinct().Count() != left.Length ||
            !left.ToHashSet().SetEquals(right)) return false;
        try
        {
            if (allowRecordedDefaults && a.GetExecutionConditions() is null && b.GetExecutionConditions() is null)
            {
                if (a.ExtensionData?.Keys.Any(k => k.Equals("executionConditions", StringComparison.OrdinalIgnoreCase)) == true ||
                    b.ExtensionData?.Keys.Any(k => k.Equals("executionConditions", StringComparison.OrdinalIgnoreCase)) == true ||
                    a.RuntimeSettingsJson is not { } leftSettings || b.RuntimeSettingsJson is not { } rightSettings ||
                    JsonNode.Parse(leftSettings) is not JsonObject settings ||
                    settings["ConditionScenario"] is not JsonObject scenario ||
                    scenario["IsConfigured"]?.GetValue<bool>() != false || scenario["IsActive"]?.GetValue<bool>() != false ||
                    settings["Faults"] is not JsonArray { Count: 0 }) return false;
                return JsonNode.DeepEquals(settings, JsonNode.Parse(rightSettings));
            }
            if (a.GetExecutionConditions() is not { } first || b.GetExecutionConditions() is not { } second ||
                first.Seed != second.Seed || !first.Conditions.SequenceEqual(second.Conditions) ||
                first.UseLocalExternalResponder != second.UseLocalExternalResponder || first.TestExpectation != second.TestExpectation) return false;
            return a.RuntimeSettingsJson is null && b.RuntimeSettingsJson is null ||
                a.RuntimeSettingsJson is { } before && b.RuntimeSettingsJson is { } after &&
                JsonNode.DeepEquals(JsonNode.Parse(before), JsonNode.Parse(after));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { return false; }
    }

    private static string T(string key) => OpenVisionLanguageService.T("RunHistory.AlarmReview." + key);
    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
