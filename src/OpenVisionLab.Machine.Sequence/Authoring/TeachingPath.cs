using System.Globalization;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Authoring;

public enum TeachingProblem { Unused, Unlinked, OutOfRange, MissingWait, MissingReturn, Mismatch, InvalidProfile }

public sealed record TeachingIssue(TeachingProblem Problem, string AxisId, string? Position, SequenceDefinition? Sequence = null, string? StepId = null);

/// <summary>Edits a proposed sequence only. Keep existing branches, timeouts and camera settings on their original steps.</summary>
public static class TeachingPath
{
    private const string ReturnKey = "teachingReturn";

    public static bool InRange(VirtualAxisDefinition axis, double position) =>
        double.IsFinite(position) && position >= (axis.SoftLimitMin ?? 0) && position <= (axis.SoftLimitMax ?? 300);

    public static bool IsMoveInRange(VirtualAxisDefinition axis, double position, SequenceStepDefinition move, IReadOnlyList<SequenceStepDefinition> steps)
    {
        if (!InRange(axis, position)) return false;
        if (move.ArrayMove is not { } grid) return true;
        var loop = steps.FirstOrDefault(step => step.Id == grid.LoopId && step.Action == SequenceStepAction.Loop);
        return grid.Columns is >= 1 and <= 1000 && double.IsFinite(grid.Pitch) &&
            int.TryParse(loop?.Parameter, NumberStyles.None, CultureInfo.InvariantCulture, out int count) &&
            count is >= 1 and <= 1000 && count % grid.Columns == 0 && IsArrayEndInRange(axis, position, grid, count);
    }

    public static bool IsArrayEndInRange(VirtualAxisDefinition axis, double position, ArrayMove grid, int count)
    {
        int furthest = grid.IsRow ? count - 1 : Math.Min(grid.Columns, count) - 1;
        return InRange(axis, position + grid.Offset(furthest));
    }

    public static bool Insert(SequenceDefinition proposal, string? after, IReadOnlyList<VirtualAxisDefinition> axes,
        IReadOnlyList<string> names, bool concurrent, Func<string, string?, string> caption, out SequenceStepDefinition? capture)
    {
        var editor = new SequenceDefinitionEditor();
        var anchor = after is null ? null : proposal.Steps.FirstOrDefault(step => step.Id == after);
        var next = anchor?.NextStepId is { Length: > 0 } id ? proposal.Steps.FirstOrDefault(step => step.Id == id)
            : proposal.Steps.ElementAtOrDefault(anchor is null ? 0 : proposal.Steps.IndexOf(anchor) + 1);
        capture = next?.Action == SequenceStepAction.TriggerCamera ? next : null;
        if (axes.Count == 0 || names.Count != 3 || after is not null && anchor is null) return false;

        bool Append(SequenceStepDefinition step)
        {
            step.Id = Guid.NewGuid().ToString("N");
            var result = after is null ? editor.InsertAtFront(proposal, step) : editor.InsertAfterKeepingLinks(proposal, after, step);
            after = step.Id;
            return result.IsAccepted;
        }

        for (int stage = 0; stage < names.Count; stage++)
        {
            // When inserting immediately before a camera, take the existing exposure at the inspection point.
            if (stage == 2 && capture is not null) after = capture.Id;
            foreach (var axis in axes)
            {
                if (axis.TeachingPositions?.TryGetValue(names[stage], out var value) != true || !InRange(axis, value)) return false;
                if (!Append(new SequenceStepDefinition
                {
                    Name = caption(axis.Id, names[stage]),
                    TargetId = axis.Id,
                    Action = SequenceStepAction.MoveAxis,
                    Parameter = value.ToString("R", CultureInfo.InvariantCulture),
                    TeachingPositionName = names[stage],
                    WaitForAxisCompletion = !concurrent,
                    ExtensionData = stage == 2 ? new() { [ReturnKey] = JsonSerializer.SerializeToElement(names[stage]) } : null
                })) return false;
            }
            if (!concurrent) continue;
            foreach (var axis in axes)
                if (!Append(new SequenceStepDefinition
                {
                    Name = caption(axis.Id, null),
                    Action = SequenceStepAction.WaitAxisDone,
                    TargetId = axis.Id
                })) return false;
        }
        return true;
    }

    public static IEnumerable<TeachingIssue> Inspect(IEnumerable<VirtualAxisDefinition> axes, IEnumerable<SequenceDefinition> sequences)
    {
        var byId = axes.GroupBy(axis => axis.Id).ToDictionary(group => group.Key, group => group.First());
        var used = new HashSet<(string, string)>();
        foreach (var sequence in sequences)
        {
            var steps = sequence.Steps;
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < steps.Count; i++) index.TryAdd(steps[i].Id, i);
            for (int i = 0; i < steps.Count; i++)
            {
                var move = steps[i];
                if (move.Action != SequenceStepAction.MoveAxis || !string.IsNullOrEmpty(move.MaterialPositionId)) continue;
                var name = move.TeachingPositionName;
                TeachingIssue Issue(TeachingProblem kind) => new(kind, move.TargetId, name, sequence, move.Id);
                if (!byId.TryGetValue(move.TargetId, out var axis))
                {
                    yield return Issue(TeachingProblem.Unlinked);
                    continue;
                }
                bool valid = double.TryParse(move.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var goal)
                    && IsMoveInRange(axis, goal, move, steps);
                if (!valid) yield return Issue(TeachingProblem.OutOfRange);
                if (string.IsNullOrWhiteSpace(name) || axis.TeachingPositions?.TryGetValue(name, out var taught) != true)
                    yield return Issue(TeachingProblem.Unlinked);
                else
                {
                    used.Add((axis.Id, name));
                    if (valid && taught != goal) yield return Issue(TeachingProblem.Mismatch);
                }

                bool waits = move.WaitForAxisCompletion;
                bool returns = IsReturn(move, axis.HomePosition);
                int current = i;
                // Follow actual success links, stopping at the first new command for the same axis when checking the join.
                bool replaced = false;
                for (int count = 0; count < steps.Count && (!waits || !returns); count++)
                {
                    var link = steps[current].NextStepId;
                    if (steps[current].Action == SequenceStepAction.Complete) break;
                    current = string.IsNullOrEmpty(link) ? current + 1 : index.GetValueOrDefault(link, -1);
                    if (current < 0 || current >= steps.Count || current == i) break;
                    var next = steps[current];
                    if (next.Action == SequenceStepAction.TriggerCamera) replaced = true;
                    if (next.TargetId != axis.Id) continue;
                    if (!replaced && next.Action == SequenceStepAction.WaitAxisDone) waits = true;
                    if (next.Action != SequenceStepAction.MoveAxis) continue;
                    replaced = true;
                    if (IsReturn(next, axis.HomePosition)) returns = true;
                }
                if (!waits) yield return Issue(TeachingProblem.MissingWait);
                if (!returns) yield return Issue(TeachingProblem.MissingReturn);
            }
        }
        foreach (var axis in byId.Values)
        {
            foreach (var (name, value) in axis.TeachingPositions ?? [])
            {
                if (!used.Contains((axis.Id, name))) yield return new(TeachingProblem.Unused, axis.Id, name);
                if (!InRange(axis, value)) yield return new(TeachingProblem.OutOfRange, axis.Id, name);
                if (axis.TeachingProfiles?.TryGetValue(name, out var profile) == true &&
                    (profile is null || !profile.IsValidFor(axis.MaxVelocity, axis.MaxAcceleration)))
                    yield return new(TeachingProblem.InvalidProfile, axis.Id, name);
            }
        }
    }

    private static bool IsReturn(SequenceStepDefinition step, double home) =>
        string.IsNullOrEmpty(step.MaterialPositionId) &&
        (double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var goal) && goal == home
         || step.ExtensionData?.TryGetValue(ReturnKey, out var role) == true && role.ValueKind == JsonValueKind.String &&
            role.GetString() == step.TeachingPositionName);
}
