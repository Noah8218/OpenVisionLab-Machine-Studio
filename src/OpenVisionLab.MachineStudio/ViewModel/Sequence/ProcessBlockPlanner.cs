using System.Globalization;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Sequence.Authoring;
using Step = OpenVisionLab.Machine.Core.Sequences.SequenceStepDefinition;
using Kind = OpenVisionLab.Machine.Core.Sequences.SequenceStepAction;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Stages edits on a recipe snapshot so partial remaps and failed joins never mutate the editor.</summary>
internal static class ProcessBlockPlanner
{
    internal static ProcessPort[] Ports(MachineProjectDocument project, SequenceDefinition? sequence)
    {
        var catalog = new SequenceAuthoringTargetCatalog();
        var foreign = SequenceAuthoringTargetCatalog.FindForeignTargetIds(project, sequence?.UnitId);
        var snapshot = catalog.Build(project, sequence?.UnitId);
        var targets = sequence is null ? snapshot.AuthoringTargets : catalog.GetTargetsForSequence(snapshot.AuthoringTargets, sequence);
        var roles = new Dictionary<string, (string Owner, string Role)>();
        foreach (var device in project.Devices)
        {
            void Bind(string? id, string role)
            {
                if (!string.IsNullOrWhiteSpace(id)) roles[id] = (device.Id, role);
            }
            if (device.Robot is { } robot)
            {
                Bind(robot.GripCommandChannelId, "robot.grip");
                Bind(robot.GrippedChannelId, "robot.held");
                Bind(robot.InPositionChannelId, "robot.arrived");
                foreach (var point in robot.Points) Bind(point.MoveCommandChannelId, "robot.move");
            }
            if (device.Cylinder is { } cylinder)
            {
                Bind(cylinder.ExtendCommandChannelId, "cylinder.move");
                Bind(cylinder.ExtendedSensorChannelId, "cylinder.extended");
                Bind(cylinder.RetractedSensorChannelId, "cylinder.retracted");
            }
            if (device.Camera is { } camera)
                Bind(device.Id, (camera.NumericalInput?.InputKind ?? NumericalCameraInputKind.Image2D).ToString());
        }
        foreach (var axis in project.Axes) roles[axis.Id] = (axis.Id, AxisDisplay.Unit(axis));
        var ports = targets.Where(t => !foreign.Contains(t.Id)).GroupBy(t => t.Id).Where(g => g.Count() == 1).Select(g =>
        {
            var t = g.Single();
            var (owner, role) = roles.GetValueOrDefault(t.Id);
            var label = (t with { DisplayTag = SequenceStepEditorItem.ScreenTag(t.DisplayTag) }).ToString();
            return new ProcessPort(t.Id, label, t.Kind.ToString(), role, owner)
            {
                AxisKind = t.Kind == SequenceAuthoringTargetKind.Axis ? project.Axes.First(axis => axis.Id == t.Id).Kind.ToString() : null,
                EngineeringUnit = t.EngineeringUnit?.Trim()
            };
        }).ToList();
        foreach (var state in snapshot.ExpectedStateTargets.Where(state => !foreign.Contains(state.Id) && ports.All(p => p.Id != state.Id)))
        {
            var part = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item.Id == state.Id);
            if (part is not null) ports.Add(new(part.Id, part.Name, part.Kind.ToString(), "state", part.BehaviorBindingId));
        }
        return ports.ToArray();
    }

    internal static IEnumerable<string> References(Step step)
    {
        foreach (var id in new[] { step.TargetId, step.ExpectedTargetId, step.WorkpieceComponentId, step.DestinationUnitId })
            if (!string.IsNullOrWhiteSpace(id)) yield return id;
        foreach (var signal in step.AdditionalSignals ?? []) yield return signal.SignalId;
    }

    internal static bool Compatible(ProcessPort source, ProcessPort target) => Incompatibility(source, target) is null;

    private static string? Incompatibility(ProcessPort source, ProcessPort target)
    {
        if (source.Kind != target.Kind) return "Process.UnitMismatch";
        if (source.Kind == nameof(SequenceAuthoringTargetKind.Axis))
        {
            if (source.Role?.Trim() != target.Role?.Trim()) return "Process.UnitMismatch";
            // Older blocks recorded the axis unit but not its linear/rotary classification.
            return source.AxisKind is not null && source.AxisKind != target.AxisKind ? "Process.UnitMismatch" : null;
        }
        if (source.Kind == nameof(SequenceAuthoringTargetKind.AnalogInput) &&
            (source.EngineeringUnit ?? "").Trim() != (target.EngineeringUnit ?? "").Trim()) return "Process.UnitMismatch";
        return source.Role == target.Role ? null : "Process.UnitMismatch";
    }

    internal static bool TryGetTeachingConflict(MachineProjectDocument project, Step step, IReadOnlyList<ProcessConnection> links,
        out double original, out double taught, out string unit)
    {
        original = taught = 0;
        unit = string.Empty;
        if (step.Action != Kind.MoveAxis || step.TeachingPositionName is not { Length: > 0 } position ||
            links.FirstOrDefault(link => link.Source.Id == step.TargetId)?.Target is not { } target ||
            project.Axes.FirstOrDefault(axis => axis.Id == target.Id) is not { } axis ||
            axis.TeachingPositions?.TryGetValue(position, out taught) != true || !Number(step.Parameter, out original) ||
            original == taught) return false;
        unit = AxisDisplay.Unit(axis);
        return true;
    }

    internal static string? Remap(MachineProjectDocument project, IReadOnlyList<Step> steps, IReadOnlyList<ProcessConnection> links,
        IReadOnlyDictionary<string, bool>? choices = null)
    {
        if (links.Any(link => link.Target is null || !link.Options.Contains(link.Target)) ||
            links.DistinctBy(link => link.Source.Id).Count() != links.Count ||
            links.Select(link => link.Target!.Id).Distinct().Count() != links.Count ||
            links.Where(link => link.Source.Owner is not null).GroupBy(link => link.Source.Owner)
                .Any(group => group.Select(link => link.Target!.Owner).Distinct().Count() != 1))
            return "Process.MissingLink";
        // Options are a snapshot. Recheck against the current recipe before writing to the proposal.
        var current = Ports(project, null).ToDictionary(port => port.Id);
        foreach (var link in links)
        {
            var target = link.Target!;
            if (!current.TryGetValue(target.Id, out var actual)) return "Process.MissingLink";
            if ((Incompatibility(link.Source, actual) ?? Incompatibility(target, actual)) is { } issue) return issue;
            if (target.Owner != actual.Owner) return "Process.MissingLink";
        }
        var ports = links.ToDictionary(link => link.Source.Id, link => link.Target!);
        if (steps.SelectMany(References).Any(id => !ports.ContainsKey(id))) return "Process.MissingLink";
        var changes = new Dictionary<Step, (VirtualAxisDefinition Axis, double? Taught)>();
        foreach (var step in steps.Where(step => step.Action == Kind.MoveAxis))
        {
            if (!ports.TryGetValue(step.TargetId, out var target) ||
                project.Axes.FirstOrDefault(item => item.Id == target.Id) is not { } axis) return "Process.MissingLink";
            if (!Number(step.Parameter, out double value)) return "Process.AxisLimit";
            if (step.TeachingPositionName is { Length: > 0 } position &&
                axis.TeachingPositions?.ContainsKey(position) != true) return "Process.Unregistered";
            if (TryGetTeachingConflict(project, step, links, out _, out double taught, out _))
            {
                if (choices is null || !choices.TryGetValue(step.Id, out bool useTaught)) return "Process.TeachingConflict";
                if (useTaught) value = taught;
                changes.Add(step, (axis, useTaught ? taught : null));
            }
            if (!TeachingPath.InRange(axis, value)) return "Process.AxisLimit";
            if (step.ArrayMove is { } grid)
            {
                var loop = steps.FirstOrDefault(s => s.Id == grid.LoopId && s.Action == Kind.Loop);
                if (grid.Columns is < 1 or > 1000 || !double.IsFinite(grid.Pitch) ||
                    !int.TryParse(loop?.Parameter, NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count is < 1 or > 1000)
                    return "Process.GridSelection";
                if (!TeachingPath.IsArrayEndInRange(axis, value, grid, count)) return "Process.AxisLimit";
                if (count % grid.Columns != 0 || step.MaterialPositionId is not null) return "Process.GridSelection";
            }
        }
        foreach (var step in steps)
        {
            if (ports.TryGetValue(step.TargetId, out var target))
            {
                string priorId = step.TargetId;
                step.TargetId = target.Id;
                if (changes.TryGetValue(step, out var change))
                {
                    if (change.Taught is double taught) step.Parameter = taught.ToString("R", CultureInfo.InvariantCulture);
                    else step.TeachingPositionName = null;
                    if (step.NameMode != SequenceStepNameMode.Custom)
                    {
                        // An explicitly detached numeric move must not inherit another position's name at the same coordinate.
                        var displayAxis = change.Taught.HasValue ? change.Axis : new VirtualAxisDefinition { Unit = AxisDisplay.Unit(change.Axis) };
                        step.Name = SequenceStepNameBuilder.MoveName(target.Label.Split(" · ")[0], displayAxis, step.Parameter, step.TeachingPositionName);
                    }
                }
                else if (step.NameMode != SequenceStepNameMode.Custom)
                {
                    var source = links.First(link => link.Source.Id == priorId).Source;
                    var originalName = source.Label.Split(" · ")[0];
                    if (!string.IsNullOrEmpty(originalName)) step.Name = step.Name.Replace(originalName, target.Label.Split(" · ")[0]);
                }
            }
            if (step.ExpectedTargetId is { Length: > 0 } expected) step.ExpectedTargetId = ports[expected].Id;
            if (step.WorkpieceComponentId is { Length: > 0 } product) step.WorkpieceComponentId = ports[product].Id;
            if (step.DestinationUnitId is { Length: > 0 } unit) step.DestinationUnitId = ports[unit].Id;
            step.AdditionalSignals = step.AdditionalSignals?.Select(signal => signal with { SignalId = ports[signal.SignalId].Id }).ToList();
        }
        return null;
    }

    internal static bool Number(string text, out double number) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    internal static List<Step> Copy(IEnumerable<Step> steps) => JsonSerializer.Deserialize<List<Step>>(JsonSerializer.Serialize(steps))!;

    internal static string? PlaceSection(SequenceDefinition graph, List<Step> selected, int before, bool copy)
    {
        if (!SequenceDefinitionEditor.IsStrictLinear(graph) || graph.Steps.Any(step => step.Action == Kind.Loop ||
            SequenceDraftInsertion.IsBranch(step) || step.ArrayMove is not null)) return "Process.SectionRoute";
        int first = graph.Steps.IndexOf(selected[0]);
        if (before < 0 || before >= graph.Steps.Count || !copy && before >= first && before <= first + selected.Count)
            return "Process.SectionTarget";

        if (copy)
        {
            var copies = Copy(selected);
            var ids = new Dictionary<string, string>();
            var reserved = graph.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
            int ordinal = 1;
            foreach (var step in copies)
            {
                while (!reserved.Add($"step-{ordinal}")) ordinal++;
                string newId = $"step-{ordinal++}";
                ids.Add(step.Id, newId);
                step.Id = newId;
            }
            foreach (var step in copies)
            {
                if (step.CorrectionCaptureStepId is not { Length: > 0 } capture) continue;
                if (!ids.TryGetValue(capture, out var mapped)) return "Process.IncludeLinks";
                step.CorrectionCaptureStepId = mapped;
            }
            selected.Clear();
            selected.AddRange(copies);
        }
        else
        {
            graph.Steps.RemoveRange(first, selected.Count);
            if (before > first) before -= selected.Count;
        }
        graph.Steps.InsertRange(before, selected);
        for (int i = 0; i < graph.Steps.Count - 1; i++) graph.Steps[i].NextStepId = graph.Steps[i + 1].Id;
        return null;
    }

    internal static string? Repeat(MachineProjectDocument project, SequenceDefinition graph, List<Step> selected, int rows,
        int columns, double xPitch, double yPitch, List<ProcessSignal> signals, bool anySignal)
    {
        if (rows < 1 || columns < 1 || (long)rows * columns > 1000 || !double.IsFinite(xPitch) || !double.IsFinite(yPitch))
            return "Process.Count";
        if (selected.Count == 0) return "Process.Linear";
        bool editing = selected[^1].Action == Kind.Loop;
        var body = editing ? selected.SkipLast(1).ToList() : selected;
        if (body.Count == 0 || body.Any(s => s.Action == Kind.Loop || SequenceDraftInsertion.IsBranch(s)) ||
            !IsLinear(selected) || (editing && selected[^1].FailureStepId != body[0].Id)) return "Process.Linear";
        Step loop = editing ? selected[^1] : new()
        {
            Id = NextId(graph), Action = Kind.Loop, FailureStepId = body[0].Id, NextStepId = body[^1].NextStepId,
            Name = OpenVisionLanguageService.T("Seq.Kind.Loop"), ProcessName = body[^1].ProcessName
        };
        var moves = body.Where(s => s.Action == Kind.MoveAxis).ToArray();
        if (moves.Any(move => move.ArrayMove is not null && move.ArrayMove.LoopId != loop.Id)) return "Process.GridSelection";
        var grids = new ArrayMove?[moves.Length];
        if (xPitch != 0 || yPitch != 0)
        {
            if (moves.Length != (xPitch != 0 && yPitch != 0 ? 2 : 1) || moves.DistinctBy(s => s.TargetId).Count() != moves.Length ||
                !body.Any(s => s.Action == Kind.TriggerCamera)) return "Process.GridSelection";
            for (int i = 0; i < moves.Length; i++)
            {
                var move = moves[i];
                bool row = i == 1 || xPitch == 0;
                var grid = new ArrayMove(loop.Id, columns, row, row ? yPitch : xPitch);
                if (move.MaterialPositionId is not null || !Number(move.Parameter, out double start) ||
                    project.Axes.FirstOrDefault(a => a.Id == move.TargetId) is not { } axis) return "Process.GridSelection";
                double end = start + grid.Offset(rows * columns - 1);
                if (!TeachingPath.InRange(axis, start) || !TeachingPath.InRange(axis, end)) return "Process.AxisLimit";
                grids[i] = grid;
            }
        }
        for (int i = 0; i < moves.Length; i++) moves[i].ArrayMove = grids[i];
        loop.Parameter = (rows * columns).ToString(CultureInfo.InvariantCulture);
        loop.AdditionalSignals = signals.Count == 0 ? null : signals;
        loop.AnySignal = signals.Count > 0 && anySignal;
        if (!editing)
        {
            body[^1].NextStepId = loop.Id;
            graph.Steps.Insert(graph.Steps.IndexOf(body[^1]) + 1, loop);
            selected.Add(loop);
        }
        return null;
    }

    // Issue non-blocking moves first. Other real device commands execute while axes travel, then all axes must finish.
    internal static string? Join(SequenceDefinition graph, List<Step> selected)
    {
        var moves = selected.Where(s => s.Action == Kind.MoveAxis).ToArray();
        var waits = selected.Where(s => s.Action == Kind.WaitAxisDone).ToList();
        var work = selected.Where(s => s.Action is not (Kind.MoveAxis or Kind.WaitAxisDone)).ToList();
        var interior = selected.Skip(1).Select(s => s.Id).ToHashSet();
        if (moves.Length == 0 || moves.DistinctBy(s => s.TargetId).Count() != moves.Length || selected[0] != moves[0] ||
            work.Count == 0 || !IsLinear(selected) || waits.Any(w => !moves.Any(m => m.TargetId == w.TargetId)) ||
            work.Any(s => s.Action is not (Kind.SetSignal or Kind.WaitSignal or Kind.TriggerCamera or Kind.Delay)) ||
            !work.Any(s => s.Action is Kind.SetSignal or Kind.TriggerCamera) ||
            graph.Steps.Except(selected).Any(s => interior.Contains(s.NextStepId ?? "") || interior.Contains(s.FailureStepId ?? "") || interior.Contains(s.ErrorStepId ?? "")))
            return "Process.JoinSelection";
        int index = graph.Steps.IndexOf(selected[0]);
        string? next = selected[^1].NextStepId;
        foreach (var move in moves)
        {
            if (waits.All(w => w.TargetId != move.TargetId))
                waits.Add(new() { Id = NextId(graph, waits), Action = Kind.WaitAxisDone, Name = OpenVisionLanguageService.T("Sequence.Action.WaitAxisDone"),
                    TargetId = move.TargetId, TimeoutMs = move.TimeoutMs > 0 ? move.TimeoutMs : 5000, ProcessName = move.ProcessName, ErrorStepId = move.ErrorStepId });
            move.WaitForAxisCompletion = false;
            move.TimeoutMs = 0;
        }
        graph.Steps.RemoveRange(index, selected.Count);
        selected.Clear();
        selected.AddRange(moves.Concat(work).Concat(waits));
        for (int i = 0; i < selected.Count; i++) selected[i].NextStepId = selected.ElementAtOrDefault(i + 1)?.Id ?? next;
        graph.Steps.InsertRange(index, selected);
        return null;
    }

    private static bool IsLinear(IReadOnlyList<Step> steps) =>
        steps.SkipLast(1).Select((step, i) => string.IsNullOrEmpty(step.NextStepId) || step.NextStepId == steps[i + 1].Id).All(ok => ok);

    private static string NextId(SequenceDefinition graph, IEnumerable<Step>? extra = null)
    {
        int n = 1;
        var ids = graph.Steps.Concat(extra ?? []).Select(s => s.Id).ToHashSet();
        while (ids.Contains($"step-{n}")) n++;
        return $"step-{n}";
    }
}
