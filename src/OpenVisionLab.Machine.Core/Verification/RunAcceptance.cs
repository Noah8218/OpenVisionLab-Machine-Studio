using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.Verification;

public sealed record RunLimits(double Seconds, int Exits, double NgPercent)
{
    public bool IsValid() => double.IsFinite(Seconds) && Seconds > 0 && Exits >= 0 && NgPercent is >= 0 and <= 100;
}

public sealed record UnobservedStep(string SequenceId, string StepId, string? Destination, bool Failure, bool Alarm = false);

/// <summary>Compare only recorded evidence to the supplied limits. Missing measurements remain unknown.</summary>
public sealed record RunAcceptance(bool Completed, double? Seconds, int Exits, double? NgPercent,
    bool? WithinTime, bool CorrectQuantity, bool? WithinNgLimit)
{
    public bool? Passed => !Completed || WithinTime == false || !CorrectQuantity || WithinNgLimit == false
        ? false : WithinTime == true && WithinNgLimit == true ? true : null;

    public static RunAcceptance Evaluate(MachineRunRecord run, MachineProjectDocument? applied, RunLimits limits)
    {
        if (!limits.IsValid()) throw new ArgumentException(nameof(limits));
        var outcome = RunOutcomeEvidence.From(run, applied);
        var elapsed = run.EndedSimulationSeconds - run.StartedSimulationSeconds;
        double? seconds = double.IsFinite(elapsed) && elapsed >= 0 ? elapsed : null;
        int measured = outcome.Ok + outcome.Ng;
        double? percent = measured > 0 && measured >= outcome.InspectionTargets && outcome.MissingVerdicts.Count == 0
            ? 100d * outcome.Ng / measured : null;
        return new(run.Outcome == "Completed", seconds, outcome.Exited, percent, seconds is null ? null : seconds <= limits.Seconds,
            outcome.Exited == limits.Exits, percent is null ? null : percent <= limits.NgPercent);
    }

    /// <summary>Step-end records from other units can interleave. Only consecutive events of this sequence prove an edge.</summary>
    public static IEnumerable<UnobservedStep> Gaps(MachineRunRecord run, MachineProjectDocument applied)
    {
        if (run.RecipeId != applied.Id || run.Steps is not { Count: > 0 } steps) yield break;
        var traces = steps.ToLookup(item => item.SequenceId, item => item.StepId);
        foreach (var sequence in applied.Sequences)
        {
            var path = traces[sequence.Id].ToList();
            if (run.FaultSequenceId == sequence.Id && run.FaultStepId is { } fault) path.Add(fault);
            var seen = path.ToHashSet(StringComparer.Ordinal);
            var edges = path.Zip(path.Skip(1)).ToHashSet();
            foreach (var step in sequence.Steps)
            {
                if (!seen.Contains(step.Id)) yield return new(sequence.Id, step.Id, null, false);
                var next = step.NextStepId;
                var alternate = step.FailureStepId;
                var alarm = step.ErrorStepId;
                bool hasAlternate = !string.IsNullOrWhiteSpace(alternate) && alternate != next;
                bool hasAlarm = !string.IsNullOrWhiteSpace(alarm) && alarm != next && alarm != alternate;
                if (!hasAlarm && !hasAlternate) continue;
                if (next is { Length: > 0 } && !edges.Contains((step.Id, next))) yield return new(sequence.Id, step.Id, next, false);
                if (hasAlternate && !edges.Contains((step.Id, alternate!))) yield return new(sequence.Id, step.Id, alternate, true);
                if (hasAlarm && !edges.Contains((step.Id, alarm!))) yield return new(sequence.Id, step.Id, alarm, false, true);
            }
        }
    }

    /// <summary>Match generated tests to changed physical targets and to the cycles that use them.</summary>
    public static IReadOnlySet<string> Affected(MachineProjectDocument before, MachineProjectDocument current, IEnumerable<VerificationCase> cases)
    {
        if (before.Id != current.Id) return new HashSet<string>();
        var changed = Changed(before.Devices, current.Devices, item => item.Id);
        changed.UnionWith(Changed(before.Axes, current.Axes, item => item.Id));
        var channels = Changed(before.Channels, current.Channels, item => item.Id);
        changed.UnionWith(channels);
        var units = Changed(before.Stations.SelectMany(item => item.Units), current.Stations.SelectMany(item => item.Units), item => item.Id);
        var oldParts = before.Layouts.SelectMany(item => item.Components).ToArray();
        var newParts = current.Layouts.SelectMany(item => item.Components).ToArray();
        var parts = Changed(oldParts, newParts, item => item.Id);
        var sequences = Changed(before.Sequences, current.Sequences, item => item.Id);
        var both = before.Sequences.Concat(current.Sequences).ToArray();
        var global = Different(before.MaterialFlow, current.MaterialFlow) || Different(before.Simulation.AutomaticRun, current.Simulation.AutomaticRun)
            || before.Simulation.FixedStepMilliseconds != current.Simulation.FixedStepMilliseconds
            || before.Simulation.ActiveLayoutId != current.Simulation.ActiveLayoutId || before.Simulation.Seed != current.Simulation.Seed
            || Different(before.Simulation.PickPlaceWorkpiece, current.Simulation.PickPlaceWorkpiece);
        bool vision = Different(before.Conditions, current.Conditions) || Different(before.ProductDefectSamples, current.ProductDefectSamples);
        bool deadlines = Different(before.SortDeadlines, current.SortDeadlines);
        foreach (var id in sequences)
        {
            var oldSteps = before.Sequences.FirstOrDefault(item => item.Id == id)?.Steps ?? [];
            var newSteps = current.Sequences.FirstOrDefault(item => item.Id == id)?.Steps ?? [];
            var edits = Changed(oldSteps, newSteps, item => item.Id);
            changed.UnionWith(oldSteps.Concat(newSteps).Where(item => edits.Contains(item.Id)).Select(item => item.TargetId));
        }
        bool imageSets = Different(before.ImageSets, current.ImageSets);
        foreach (var device in before.Devices.Concat(current.Devices))
            if (device.ChannelIds.Any(changed.Contains) || device.Sensor is { } sensor && changed.Contains(sensor.OutputChannelId)
                || device.Camera is { } camera && (vision || camera.Geometry?.AxisId is { } axis && changed.Contains(axis)
                    || camera.ImageSetId is not null && imageSets || camera.NumericalInput?.AxisId is { } mounted && changed.Contains(mounted)))
                changed.Add(device.Id);
        foreach (var part in oldParts.Concat(newParts))
            if (part.BehaviorBindingId is { } target && changed.Contains(target)) parts.Add(part.Id);
        foreach (var part in oldParts.Concat(newParts))
        {
            if (part.MountedOnComponentId is { } parent && parts.Contains(parent)) parts.Add(part.Id);
            if (parts.Contains(part.Id) && part.UnitId is { } unit) units.Add(unit);
        }
        foreach (var sequence in both)
            if (sequences.Contains(sequence.Id) || sequence.Steps.Any(step => changed.Contains(step.TargetId) || parts.Contains(step.TargetId)))
            {
                if (sequence.UnitId is { } unit) units.Add(unit);
                else global = true;
            }
        return cases.Where(item => item.Kind switch
        {
            VerificationCaseKind.NormalCycleOk or VerificationCaseKind.DefectRejectNg =>
                global || deadlines || item.UnitId is { } unit && units.Contains(unit),
            VerificationCaseKind.VisionLatency => deadlines || global || units.Count > 0,
            _ => item.TargetId is { } target && parts.Contains(target)
        }).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<string> Changed<T>(IEnumerable<T> before, IEnumerable<T> after, Func<T, string> key)
    {
        var old = before.DistinctBy(key).ToDictionary(key, StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in after)
        {
            var id = key(item);
            if (!old.Remove(id, out var previous) || Different(previous, item)) changed.Add(id);
        }
        changed.UnionWith(old.Keys);
        return changed;
    }

    private static bool Different<T>(T before, T after)
    {
        if (ReferenceEquals(before, after)) return false;
        var left = JsonSerializer.SerializeToNode(before);
        var right = JsonSerializer.SerializeToNode(after);
        if (left is JsonObject a && right is JsonObject b)
        {
            a.Remove("name");
            b.Remove("name");
        }
        return !JsonNode.DeepEquals(left, right);
    }
}
