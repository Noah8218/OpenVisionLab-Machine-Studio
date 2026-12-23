using System.Globalization;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Axis;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record TeachingMove(string SequenceId, string StepId, string Text, bool NeedsReview);

internal sealed record RevisionPosition(string AxisId, string Name, AxisKind Kind, string Unit, double? Before, double? Current);

internal sealed record RevisionChange(string Item, string Before, string Current, string Impact,
    string? SequenceId = null, string? StepId = null, string? DeviceId = null)
{
    public bool HasDestination => (SequenceId is not null && StepId is not null) || DeviceId is not null;
    internal string? PositionName { get; init; }
    internal RevisionPosition? Position { get; init; }
    public IReadOnlyList<TeachingMove> LinkedMoves { get; init; } = [];
    public bool NeedsReview => LinkedMoves.Any(move => move.NeedsReview);

    internal static IReadOnlyList<RevisionChange> TeachingPositions(MachineProjectDocument project, IReadOnlyList<AxisSnapshot> snapshot)
    {
        var observed = UniqueById(snapshot, axis => axis.Id);
        var moves = UniqueSteps(project).Where(pair => pair.Value.Action == SequenceStepAction.MoveAxis
            && !string.IsNullOrWhiteSpace(pair.Value.TeachingPositionName)).ToLookup(pair => pair.Value.TargetId);
        var rows = new List<RevisionChange>();
        foreach (var (id, axis) in UniqueById(project.Axes, axis => axis.Id))
        {
            var position = observed.GetValueOrDefault(id) is
                { State: AxisState.Idle or AxisState.Stopped, Velocity: 0, DriveAlarmActive: false } live && double.IsFinite(live.Position)
                ? Distance(live.Position, axis.Unit) : "—";
            var positions = new Dictionary<string, double>(axis.TeachingPositions ?? [], StringComparer.Ordinal);
            var byName = moves[id].ToLookup(pair => pair.Value.TeachingPositionName!, StringComparer.Ordinal);
            foreach (var name in positions.Keys.Union(byName.Select(group => group.Key), StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var unavailable = !positions.TryGetValue(name, out double value) ? T("Changeover.PositionMissing")
                    : !double.IsFinite(value) ? T("Changeover.PositionUnknown") : null;
                var linked = new List<TeachingMove>();
                foreach (var (key, step) in byName[name])
                {
                    var label = StepName(project, key, includeSequence: true);
                    var goal = MoveGoal(step);
                    bool matches = unavailable is null && goal == value;
                    var text = goal is double target
                        ? Format("Changeover.TeachingGoal", label, Distance(target, axis.Unit),
                            unavailable ?? T(matches ? "Changeover.GoalMatches" : "Changeover.GoalDiffers"))
                        : Format("Changeover.GoalUnknown", label);
                    linked.Add(new(key.SequenceId, key.StepId, text, !matches));
                }

                var impact = linked.Count == 0 ? T("Revision.NoLinkedStep") : string.Join("\n", linked.Select(move => move.Text));
                rows.Add(new($"{AxisName(project, id)} · {name}", position, unavailable ?? Distance(value, axis.Unit),
                    impact, DeviceId: id) { LinkedMoves = linked, PositionName = name });
            }
        }
        return rows;
    }

    // 품종 점검에서는 현재 레시피의 설정을 모두 보인다. 저장값은 같은 항목이라는 근거가 있을 때만 채운다.
    internal static IReadOnlyList<RevisionChange> ForChangeover(MachineProjectDocument current, MachineProjectDocument? saved)
    {
        const string missing = "—";
        if (string.IsNullOrWhiteSpace(saved?.Id) || saved.Id != current.Id) saved = null;
        var rows = new List<RevisionChange>();
        var axes = UniqueById(current.Axes, axis => axis.Id);
        var savedAxes = UniqueById(saved?.Axes ?? [], axis => axis.Id);
        var steps = UniqueSteps(current);
        var savedSteps = saved is null ? [] : UniqueSteps(saved);
        var moves = steps.Where(pair => pair.Value.Action == SequenceStepAction.MoveAxis && MoveGoal(pair.Value) is not null)
            .ToLookup(pair => pair.Value.TargetId);
        var captures = steps.Where(pair => pair.Value.Action == SequenceStepAction.TriggerCamera).ToLookup(pair => pair.Value.TargetId);

        string Label((string SequenceId, string StepId) key) => StepName(current, key, includeSequence: true);
        string Links(IEnumerable<(string SequenceId, string StepId)> keys) => LinkedStepNames(keys.Select(Label));

        foreach (var (id, axis) in axes)
        {
            var previous = savedAxes.GetValueOrDefault(id);
            var name = AxisName(current, id);
            foreach (var (position, value) in axis.TeachingPositions ?? [])
            {
                if (string.IsNullOrWhiteSpace(position) || !double.IsFinite(value)) continue;
                var before = previous?.TeachingPositions?.TryGetValue(position, out var prior) == true
                    ? Distance(prior, previous.Unit) : missing;
                rows.Add(new($"{name} · {position}", before, Distance(value, axis.Unit),
                    Links(moves[id].Where(move => move.Value.TeachingPositionName == position).Select(move => move.Key)), DeviceId: id));
            }

            if (axis.MaxVelocity > 0 && double.IsFinite(axis.MaxVelocity))
                rows.Add(new($"{name} · {T("Axis.MaxVelocity")}",
                    previous is { MaxVelocity: > 0 } ? Distance(previous.MaxVelocity, previous.Unit) + "/s" : missing,
                    Distance(axis.MaxVelocity, axis.Unit) + "/s", Links(moves[id].Select(move => move.Key)), DeviceId: id));
        }

        var savedDevices = UniqueById(saved?.Devices ?? [], device => device.Id);
        foreach (var (id, device) in UniqueById(current.Devices, device => device.Id))
        {
            if (device is not { Kind: DeviceKind.Camera, Camera: { } camera }) continue;
            var before = savedDevices.GetValueOrDefault(id) is { Kind: DeviceKind.Camera, Camera: { } prior }
                ? $"{ExposureMilliseconds(prior):0.###} ms" : missing;
            rows.Add(new($"{ScreenNames.Device(current, id)} · {T("Revision.Exposure")}", before,
                $"{ExposureMilliseconds(camera):0.###} ms", Links(captures[id].Select(step => step.Key)), DeviceId: id));
        }

        var channels = UniqueById(current.Channels, channel => channel.Id);
        var savedChannels = UniqueById(saved?.Channels ?? [], channel => channel.Id);
        foreach (var (key, step) in steps)
        {
            if (string.IsNullOrWhiteSpace(step.TargetId)) continue;
            var previous = PairedStep(savedSteps, key, step);
            if (step.Action == SequenceStepAction.MoveAxis && axes.TryGetValue(step.TargetId, out var axis) && MoveGoal(step) is { } goal)
            {
                var before = savedAxes.TryGetValue(step.TargetId, out var priorAxis) && MoveGoal(previous) is { } priorGoal
                    ? Distance(priorGoal, priorAxis.Unit) : missing;
                rows.Add(new($"{AxisName(current, step.TargetId)} · {T("Revision.MoveTarget")}", before,
                    Distance(goal, axis.Unit), Label(key), key.SequenceId, key.StepId));
            }
            else if (step.Action == SequenceStepAction.WaitSignal && channels.TryGetValue(step.TargetId, out var channel)
                && channel.Kind is ChannelKind.DigitalInput or ChannelKind.DigitalOutput)
            {
                if (savedChannels.GetValueOrDefault(step.TargetId)?.Kind != channel.Kind) previous = null;
                var name = ScreenNames.Signal(current, step.TargetId);
                var label = Label(key);
                if (SequenceStepNameBuilder.Signal(step.Parameter) is { } expected)
                    rows.Add(new($"{name} · {T("R24.StepExpectedValue")}",
                        SequenceStepNameBuilder.Signal(previous?.Parameter) is { } prior ? SignalValue(prior) : missing,
                        SignalValue(expected), label, key.SequenceId, key.StepId));
                if (step.TimeoutMs >= 0)
                    rows.Add(new($"{name} · {T("Sequence.StepTimeout")}",
                        previous is { TimeoutMs: >= 0 } ? WaitLimit(previous.TimeoutMs) : missing,
                        WaitLimit(step.TimeoutMs), label, key.SequenceId, key.StepId));
            }
        }
        return rows;
    }

    public static IReadOnlyList<RevisionChange> Compare(MachineProjectDocument saved, MachineProjectDocument current, bool forRunStart = false)
    {
        if (forRunStart && (string.IsNullOrWhiteSpace(saved.Id) || saved.Id != current.Id)) return [];
        var rows = new List<RevisionChange>();
        var savedAxes = UniqueById(saved.Axes, axis => axis.Id);
        var currentAxes = UniqueById(current.Axes, axis => axis.Id);
        var savedSteps = UniqueSteps(saved);
        var currentSteps = UniqueSteps(current);
        var moves = currentSteps.Where(pair => pair.Value.Action == SequenceStepAction.MoveAxis);
        var movesByPosition = moves.ToLookup(pair => (pair.Value.TargetId, pair.Value.TeachingPositionName));
        var movesByAxis = forRunStart ? moves.Where(pair => MoveGoal(pair.Value) is not null).ToLookup(pair => pair.Value.TargetId) : null;
        var movesWithChangedPosition = new HashSet<(string SequenceId, string StepId)>();

        string StepLabel((string SequenceId, string StepId) key) => StepName(current, key, forRunStart);
        string LinkedSteps(IEnumerable<(string SequenceId, string StepId)> keys) => LinkedStepNames(keys.Select(StepLabel));

        foreach (var (axisId, axis) in currentAxes)
        {
            if (!savedAxes.TryGetValue(axisId, out var savedAxis)) continue;
            var savedPositions = new Dictionary<string, double>(savedAxis.TeachingPositions ?? [], StringComparer.Ordinal);
            var currentPositions = new Dictionary<string, double>(axis.TeachingPositions ?? [], StringComparer.Ordinal);
            var axisName = AxisName(current, axisId);
            foreach (var name in savedPositions.Keys.Union(currentPositions.Keys, StringComparer.Ordinal))
            {
                bool hadPosition = savedPositions.TryGetValue(name, out double savedPosition);
                bool hasPosition = currentPositions.TryGetValue(name, out double currentPosition);
                if (hadPosition && hasPosition && savedPosition.Equals(currentPosition) && savedAxis.Unit == axis.Unit) continue;

                string item = $"{axisName} · {name}";
                string before = hadPosition ? Distance(savedPosition, savedAxis.Unit) : T("RunHistory.Missing");
                string after = hasPosition ? Distance(currentPosition, axis.Unit) : T("RunHistory.Missing");
                var position = forRunStart ? null : new RevisionPosition(axisId, name, axis.Kind, axis.Unit,
                    hadPosition ? savedPosition : null, hasPosition ? currentPosition : null);
                bool linked = false;
                if (hasPosition && !string.IsNullOrWhiteSpace(name))
                {
                    foreach (var (key, step) in movesByPosition[(axisId, name)])
                    {
                        if (MoveGoal(step) is not { } currentGoal) continue;
                        var savedGoal = MoveGoal(PairedStep(savedSteps, key, step));
                        var label = StepLabel(key);
                        var goal = Distance(currentGoal, axis.Unit);
                        string impact = savedGoal switch
                        {
                            null => Format("Revision.GoalCurrent", label, goal),
                            _ when savedGoal == currentGoal && savedAxis.Unit == axis.Unit => Format("Revision.GoalKept", label, goal),
                            _ => Format("Revision.GoalChanged", label, Distance(savedGoal.Value, savedAxis.Unit), goal)
                        };
                        rows.Add(new(item, before, after, impact, key.SequenceId, key.StepId) { Position = position });
                        movesWithChangedPosition.Add(key);
                        linked = true;
                    }
                }

                if (!linked) rows.Add(new(item, before, after, T("Revision.NoLinkedStep"), DeviceId: axisId) { Position = position });
            }

            if (movesByAxis is not null && savedAxis.MaxVelocity > 0 && axis.MaxVelocity > 0
                && (savedAxis.MaxVelocity != axis.MaxVelocity || savedAxis.Unit != axis.Unit))
                rows.Add(new($"{axisName} · {T("Axis.MaxVelocity")}",
                    Distance(savedAxis.MaxVelocity, savedAxis.Unit) + "/s", Distance(axis.MaxVelocity, axis.Unit) + "/s",
                    LinkedSteps(movesByAxis[axisId].Select(move => move.Key)), DeviceId: axisId));
        }

        var savedSignals = forRunStart ? UniqueById(saved.Channels, channel => channel.Id) : null;
        var currentSignals = forRunStart ? UniqueById(current.Channels, channel => channel.Id) : null;
        foreach (var (key, step) in currentSteps)
        {
            if (forRunStart && string.IsNullOrWhiteSpace(step.TargetId)) continue;
            if (PairedStep(savedSteps, key, step) is not { } savedStep) continue;
            if (step.Action == SequenceStepAction.MoveAxis && !movesWithChangedPosition.Contains(key)
                && currentAxes.TryGetValue(step.TargetId, out var axis) && savedAxes.TryGetValue(step.TargetId, out var savedAxis)
                && MoveGoal(step) is { } goal && MoveGoal(savedStep) is { } savedGoal
                && (savedGoal != goal || savedAxis.Unit != axis.Unit))
            {
                rows.Add(new($"{AxisName(current, step.TargetId)} · {T("Revision.MoveTarget")}",
                    Distance(savedGoal, savedAxis.Unit), Distance(goal, axis.Unit), StepLabel(key), key.SequenceId, key.StepId));
            }
            else if (forRunStart && step.Action == SequenceStepAction.WaitSignal)
            {
                if (!savedSignals!.TryGetValue(step.TargetId, out var previous)
                    || !currentSignals!.TryGetValue(step.TargetId, out var signal) || previous.Kind != signal.Kind
                    || signal.Kind is not (ChannelKind.DigitalInput or ChannelKind.DigitalOutput)
                    || SequenceStepNameBuilder.Signal(savedStep.Parameter) is not { } before
                    || SequenceStepNameBuilder.Signal(step.Parameter) is not { } after
                    || (before == after && savedStep.TimeoutMs == step.TimeoutMs)) continue;

                var target = ScreenNames.Signal(current, step.TargetId);
                if (before != after)
                    rows.Add(new($"{target} · {T("R24.StepExpectedValue")}", SignalValue(before), SignalValue(after),
                        StepLabel(key), key.SequenceId, key.StepId));
                if (savedStep.TimeoutMs != step.TimeoutMs && savedStep.TimeoutMs >= 0 && step.TimeoutMs >= 0)
                    rows.Add(new($"{target} · {T("Sequence.StepTimeout")}", WaitLimit(savedStep.TimeoutMs), WaitLimit(step.TimeoutMs),
                        StepLabel(key), key.SequenceId, key.StepId));
            }
            else if (!forRunStart && IsWait(step.Action) && savedStep.TimeoutMs != step.TimeoutMs)
            {
                string target = step.Action is SequenceStepAction.WaitSignal or SequenceStepAction.WaitAnalogRange
                    ? ScreenNames.Signal(current, step.TargetId)
                    : string.IsNullOrWhiteSpace(step.TargetId) ? string.Empty : ScreenNames.Target(current, step.TargetId);
                string item = T("Revision.WaitLimit");
                if (target.Length > 0) item = $"{target} · {item}";
                rows.Add(new(item, WaitLimit(savedStep.TimeoutMs), WaitLimit(step.TimeoutMs),
                    ScreenNames.Step(current, key.SequenceId, key.StepId), key.SequenceId, key.StepId));
            }
        }

        var savedDevices = UniqueById(saved.Devices, device => device.Id);
        var cameraSteps = currentSteps.Where(pair => pair.Value.Action == SequenceStepAction.TriggerCamera)
            .ToLookup(pair => pair.Value.TargetId);
        foreach (var (deviceId, device) in UniqueById(current.Devices, device => device.Id))
        {
            if (device is not { Kind: DeviceKind.Camera, Camera: { } camera }
                || !savedDevices.TryGetValue(deviceId, out var savedDevice)
                || savedDevice is not { Kind: DeviceKind.Camera, Camera: { } savedCamera }) continue;
            decimal before = ExposureMilliseconds(savedCamera);
            decimal after = ExposureMilliseconds(camera);
            if (before == after) continue;

            rows.Add(new($"{ScreenNames.Device(current, deviceId)} · {T("Revision.Exposure")}",
                $"{before:0.###} ms", $"{after:0.###} ms", LinkedSteps(cameraSteps[deviceId].Select(step => step.Key)), DeviceId: deviceId));
        }

        return rows;
    }

    internal static IReadOnlyList<RevisionChange> CompareLibrary(MachineProjectDocument before, MachineProjectDocument after, bool forRunComparison = false)
    {
        var changes = Compare(before, after).ToList();
        var left = Entries(before);
        var right = Entries(after);
        foreach (var key in left.Keys.Union(right.Keys))
        {
            var old = left.GetValueOrDefault(key);
            var next = right.GetValueOrDefault(key);
            if (old.Value == next.Value) continue;
            var label = next.Name ?? old.Name;
            if (forRunComparison && key.Item1 == "Step" && old.Value is not null && next.Value is not null &&
                OnlyTimeoutChanged(old.Value, next.Value, out var previousMs, out var currentMs))
            {
                if (!changes.Any(c => c.SequenceId == key.Item2 && c.StepId == key.Item3 &&
                    c.Before == WaitLimit(previousMs) && c.Current == WaitLimit(currentMs)))
                    changes.Add(new($"{label} · {T("Sequence.StepTimeout")}", WaitLimit(previousMs), WaitLimit(currentMs),
                        T("RecipeLib.Changed"), key.Item2, key.Item3));
                continue;
            }
            var impact = old.Name is null ? "Added" : next.Name is null ? "Removed" : "Changed";
            changes.Add(new(label!, old.Text ?? "—", next.Text ?? "—", T("RecipeLib." + impact)));
        }
        return changes;

        static bool OnlyTimeoutChanged(string before, string after, out int oldValue, out int newValue)
        {
            var oldStep = System.Text.Json.Nodes.JsonNode.Parse(before)!;
            var newStep = System.Text.Json.Nodes.JsonNode.Parse(after)!;
            oldValue = oldStep["step"]?["timeoutMs"]?.GetValue<int>() ?? 0;
            newValue = newStep["step"]?["timeoutMs"]?.GetValue<int>() ?? 0;
            if (oldValue == newValue) return false;
            oldStep["step"]!.AsObject().Remove("timeoutMs");
            newStep["step"]!.AsObject().Remove("timeoutMs");
            return System.Text.Json.Nodes.JsonNode.DeepEquals(oldStep, newStep);
        }

        static Dictionary<(string, string, string), (string Name, string Text, string Value)> Entries(MachineProjectDocument doc)
        {
            var items = new Dictionary<(string, string, string), (string, string, string)>();
            void Add(string group, string parent, string id, string label, string text, object value) =>
                items[(group, parent, id)] = (T("RecipeLib." + group) + " · " + label, text, JsonSerializer.Serialize(value));
            foreach (var device in doc.Devices)
            {
                var name = ScreenNames.Device(doc, device.Id);
                string text = device.Cylinder is { } cylinder ? $"{name} · {cylinder.ExtendDurationMilliseconds} / {cylinder.RetractDurationMilliseconds} ms"
                    : device.Conveyor is { } belt ? $"{name} · {belt.SpeedUnitsPerSecond} mm/s"
                    : device.Robot is { } robot ? $"{name} · {robot.Speed} mm/s · " + string.Join(" · ", robot.Points.Select(p => $"{p.Name} ({p.X}, {p.Y})"))
                    : name;
                if (device.Camera is null) Add("Device", "", device.Id, name, text, device);
                else Add("Device", "", device.Id, name, text, new { name, device.Kind, device.MountPosition, device.ChannelIds });
                if (device.Camera is not { } camera) continue;
                string provider = camera.Inspection?.Provider switch
                {
                    CameraInspectionProvider.External2D => "2D",
                    CameraInspectionProvider.External3D => "3D",
                    CameraInspectionProvider.None => "—",
                    _ => T("RecipeLib.BuiltIn")
                };
                var judgment = camera.ImageJudgment;
                var limits = new[]
                {
                    camera.NumericalInput is { } input ? $"{input.RecipeName} r{input.Version}" : null,
                    camera.Inspection is { } inspection
                        ? $"{T("Camera.Inspection.Mode." + inspection.Mode)} · {inspection.EffectiveTimeoutSeconds} s" : null,
                    judgment?.MaxDefectAreaSquareMillimeters is double area ? $"{area} mm²" : null,
                    judgment?.HeightNominalMillimeters is double nominal ? $"{nominal} mm" : null,
                    judgment?.HeightToleranceMillimeters is double tolerance ? $"±{tolerance} mm" : null,
                    judgment?.MaxInvalidRatio is double ratio ? $"{ratio:P1}" : null,
                    camera.ApprovedHeightDeviationLimitMillimeters is double limit ? $"±{limit} mm" : null,
                    camera.PixelInspection?.ExpectedText,
                    camera.PixelInspection is { } pixel ? $"±{pixel.XToleranceMillimeters} mm · ±{pixel.ThetaToleranceDegrees}°" : null
                };
                Add("Inspection", "", device.Id, name,
                    $"{provider} · {ExposureMilliseconds(camera):0.###} + {camera.TransferDelayMilliseconds} ms · {string.Join(" ", limits.Where(t => !string.IsNullOrWhiteSpace(t)))}",
                    camera);
            }
            foreach (var axis in doc.Axes)
            {
                var name = AxisName(doc, axis.Id);
                string motion = string.Join(" · ", (axis.TeachingProfiles ?? []).Select(p =>
                    $"{p.Key} {p.Value.Velocity} {axis.Unit}/s · {p.Value.Acceleration} {axis.Unit}/s² · ±{p.Value.Tolerance} {axis.Unit}"));
                Add("Axis", "", axis.Id, name, $"{name} · {axis.HomePosition} {axis.Unit} · {axis.MaxVelocity} {axis.Unit}/s · {axis.MaxAcceleration} {axis.Unit}/s² {motion}",
                    new { name, axis.HomePosition, axis.MaxVelocity, axis.MaxAcceleration, axis.TeachingProfiles, axis.SoftLimitMin, axis.SoftLimitMax });
            }
            foreach (var layout in doc.Layouts)
                foreach (var part in layout.Components)
                    Add("Layout", layout.Id, part.Id, part.Name,
                        $"{part.Name} · {part.Size.Width} × {part.Size.Height} mm · ({part.Transform.X}, {part.Transform.Y})", part);
            foreach (var (key, step) in UniqueSteps(doc))
            {
                var name = StepName(doc, key, true);
                string? target = ScreenNames.TryTarget(doc, step.TargetId);
                string? parameter = step.Action is SequenceStepAction.Delay or SequenceStepAction.Loop or SequenceStepAction.MoveAxis
                    ? step.Parameter : SequenceStepNameBuilder.Signal(step.Parameter) is bool state ? SignalValue(state) : null;
                string? next = string.IsNullOrWhiteSpace(step.NextStepId) ? null : ScreenNames.Step(doc, key.SequenceId, step.NextStepId);
                string? alternate = string.IsNullOrWhiteSpace(step.FailureStepId) ? null : ScreenNames.Step(doc, key.SequenceId, step.FailureStepId);
                string? extra = step.AdditionalSignals is { Count: > 0 } conditions ? string.Join(step.AnySignal ? " OR " : " AND ",
                    conditions.Select(s => ScreenNames.Signal(doc, s.SignalId) + " " + SignalValue(s.ExpectedValue))) : null;
                Add("Step", key.SequenceId, key.StepId, name, string.Join(" · ", new[] { name, step.ProcessName, target, parameter, extra,
                    step.TimeoutMs > 0 ? WaitLimit(step.TimeoutMs) : null, next, alternate }.Where(s => !string.IsNullOrWhiteSpace(s))), new { name, step });
            }
            return items;
        }
    }

    private static string SignalValue(bool value) => T(value ? "Shell.SignalOn" : "Shell.SignalOff");

    private static string StepName(MachineProjectDocument recipe, (string SequenceId, string StepId) key, bool includeSequence)
    {
        var label = ScreenNames.Step(recipe, key.SequenceId, key.StepId);
        return includeSequence && recipe.Sequences.Count > 1 ? $"{ScreenNames.Sequence(recipe, key.SequenceId)} · {label}" : label;
    }

    private static string LinkedStepNames(IEnumerable<string> steps)
    {
        var labels = string.Join(" · ", steps);
        return labels.Length == 0 ? T("Revision.NoLinkedStep") : labels;
    }

    private static Dictionary<string, T> UniqueById<T>(IEnumerable<T> items, Func<T, string> getId) => items
        .GroupBy(getId, StringComparer.Ordinal)
        .Where(group => !string.IsNullOrWhiteSpace(group.Key) && group.Count() == 1)
        .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);

    private static Dictionary<(string SequenceId, string StepId), SequenceStepDefinition> UniqueSteps(MachineProjectDocument recipe) =>
        UniqueById(recipe.Sequences, sequence => sequence.Id)
            .SelectMany(sequence => UniqueById(sequence.Value.Steps, step => step.Id)
                .Select(step => (Key: (sequence.Key, step.Key), step.Value)))
            .ToDictionary(step => step.Key, step => step.Value);

    private static SequenceStepDefinition? PairedStep(
        Dictionary<(string SequenceId, string StepId), SequenceStepDefinition> savedSteps,
        (string SequenceId, string StepId) key, SequenceStepDefinition current) =>
        savedSteps.TryGetValue(key, out var saved) && saved.Action == current.Action && saved.TargetId == current.TargetId ? saved : null;

    internal static double? MoveGoal(SequenceStepDefinition? step) =>
        double.TryParse(step?.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double goal) && double.IsFinite(goal) ? goal : null;

    private static bool IsWait(SequenceStepAction action) => action is SequenceStepAction.Wait or SequenceStepAction.WaitSignal
        or SequenceStepAction.WaitAxisDone or SequenceStepAction.WaitVisionResult or SequenceStepAction.WaitAnalogRange;

    private static string WaitLimit(int milliseconds) => milliseconds <= 0 ? T("SimObservation.NoLimit")
        : (milliseconds / 1000d).ToString("0.###", CultureInfo.InvariantCulture) + " s";

    private static decimal ExposureMilliseconds(VirtualCameraDefinition camera) =>
        camera.EffectiveExposureUs / 1000m;

    private static string AxisName(MachineProjectDocument recipe, string axisId) =>
        ScreenNames.AxisName(recipe, axisId) is { Length: > 0 } name ? name : T("ScreenName.UnnamedDevice");

    private static string Distance(double value, string unit) => $"{value} {unit}".TrimEnd();

    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
