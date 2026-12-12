using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal sealed class SimulationExecutionConditionCatalog : IExecutionConditionCatalog
{
    internal static SimulationExecutionConditionCatalog Instance { get; } = new();

    public IReadOnlyList<SimulationExecutionConditionTarget> GetTargets(SimulationRuntimeConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var targets = new List<SimulationExecutionConditionTarget>();
        var project = configuration.ExecutionConditionProject;
        var layout = configuration.Layout;
        var authored = project?.Layouts.FirstOrDefault(item => item.Id == layout?.Id)?.Components;
        var steps = configuration.Sequences.SelectMany(sequence => sequence.Steps.Select(step => (SequenceId: sequence.Id, Step: step))).ToArray();

        void Add(SimulationExecutionConditionKind kind, string id, string name, string? componentId,
            IEnumerable<(string SequenceId, CompiledSequenceStep Step)> matchingSteps, string? unitId = null, string? unit = null)
        {
            var locations = matchingSteps.Select(entry => new SimulationExecutionConditionStep(entry.SequenceId, entry.Step.Id)).ToArray();
            var ids = locations.Select(location => location.StepId).Distinct(StringComparer.Ordinal).ToArray();
            var component = authored?.FirstOrDefault(item => item.Id == componentId);
            targets.Add(new(kind, id, name, componentId, unitId ?? component?.UnitId, ids) { Steps = Array.AsReadOnly(locations), Unit = unit });
        }

        foreach (var signal in configuration.Channels.Where(signal => signal.Kind == ChannelKind.DigitalInput))
        {
            var component = layout?.Components.FirstOrDefault(item => item switch
            {
                DigitalSensorRuntimeConfiguration sensor => sensor.OutputChannelId == signal.Id,
                PneumaticCylinderRuntimeConfiguration cylinder => cylinder.ExtendedSensorChannelId == signal.Id || cylinder.RetractedSensorChannelId == signal.Id,
                AxisBoundStageRuntimeConfiguration stage => configuration.Axes.Any(axis => axis.Id == stage.AxisId
                    && axis.DriveSignals is { } drive && (drive.InPositionChannelId == signal.Id || drive.HomedChannelId == signal.Id || drive.AlarmChannelId == signal.Id)),
                _ => false
            });
            var device = project?.Devices.FirstOrDefault(item => item.ChannelIds.Contains(signal.Id));
            string? componentId = component?.Id ?? authored?.FirstOrDefault(item => item.BehaviorBindingId == device?.Id && device is not null)?.Id;
            var readers = steps.Where(entry => ReadsInput(entry.Step, signal.Id)).ToArray();
            // Virtual operator interlocks consume their original safety input contract.
            if (steps.Any(entry => entry.Step is WaitSignalStep step && step.Condition?.Reserves(signal.Id) == true)) continue;
            foreach (var kind in new[] { SimulationExecutionConditionKind.DigitalInputPulseOmission,
                SimulationExecutionConditionKind.DigitalInputDelay, SimulationExecutionConditionKind.ForcedDigitalInput })
                Add(kind, signal.Id, signal.Name, componentId, readers);
        }

        foreach (var signal in configuration.Channels.Where(signal => signal.Kind == ChannelKind.DigitalOutput && signal.InterlockIds.Count == 0))
        {
            var commands = steps.Where(entry => IsRisingCommand(entry.Step, signal.Id)).ToArray();
            if (commands.Length == 0) continue;
            var device = project?.Devices.FirstOrDefault(candidate => candidate.ChannelIds.Contains(signal.Id));
            string? component = authored?.FirstOrDefault(item => device is not null && item.BehaviorBindingId == device.Id)?.Id;
            Add(SimulationExecutionConditionKind.DigitalOutputPulseOmission, signal.Id, signal.Name, component, commands);
            Add(SimulationExecutionConditionKind.DigitalOutputDelay, signal.Id, signal.Name, component, commands);
        }

        foreach (var axis in configuration.Axes)
        {
            var moves = steps.Where(entry => entry.Step is MoveAxisStep step && step.AxisId == axis.Id).ToArray();
            if (moves.Length == 0) continue;
            var componentId = layout?.Components.OfType<AxisBoundStageRuntimeConfiguration>().FirstOrDefault(stage => stage.AxisId == axis.Id)?.Id;
            Add(SimulationExecutionConditionKind.AxisMotionDelay, axis.Id, axis.Name, componentId, moves);
            Add(SimulationExecutionConditionKind.AxisMotionBlocked, axis.Id, axis.Name, componentId, moves);
            Add(SimulationExecutionConditionKind.AxisFollowingError, axis.Id, axis.Name, componentId, moves);
            if (axis.DriveSignals?.AlarmChannelId is not null)
                Add(SimulationExecutionConditionKind.AxisServoAlarm, axis.Id, axis.Name, componentId, moves);
            var authoredAxis = project?.Axes.FirstOrDefault(candidate => candidate.Id == axis.Id);
            string unit = authoredAxis?.Unit ?? "mm";
            if (authoredAxis?.Kind != AxisKind.Rotary && unit.Equals("mm", StringComparison.OrdinalIgnoreCase)
                && layout?.IndexTables.Any(table => table.AxisId == axis.Id) != true)
                Add(SimulationExecutionConditionKind.AxisOriginOffset, axis.Id, axis.Name, componentId, moves, unit: "mm");
        }

        if (layout is not null)
        {
            foreach (var cylinder in layout.Components.OfType<PneumaticCylinderRuntimeConfiguration>())
            {
                var extensions = steps.Where(entry => IsRisingCommand(entry.Step, cylinder.ExtendCommandChannelId)).ToArray();
                if (extensions.Length == 0) continue;
                Add(SimulationExecutionConditionKind.CylinderTravelBlocked, cylinder.Id, cylinder.Name, cylinder.Id, extensions);
                Add(SimulationExecutionConditionKind.CylinderExtendedSensorLost, cylinder.Id, cylinder.Name, cylinder.Id, extensions);
            }

        }

        foreach (var signal in configuration.Channels.Where(channel => channel.Kind == ChannelKind.AnalogInput))
        {
            var pressure = layout?.PressureInputs.FirstOrDefault(input => input.InputChannelId == signal.Id);
            string? ready = pressure?.ReadyChannelId;
            if (ready is not null && steps.Any(entry => entry.Step is WaitSignalStep wait
                && wait.Condition?.Reserves(ready) == true)) continue;
            var readers = steps.Where(entry => entry.Step is IAnalogInputStep step && step.ChannelId == signal.Id
                || ready is not null && ReadsInput(entry.Step, ready)).ToArray();
            if (readers.Length == 0) continue;
            var deviceId = pressure?.DeviceId ?? project?.Devices.FirstOrDefault(device => device.ChannelIds.Contains(signal.Id))?.Id;
            var componentId = authored?.FirstOrDefault(item => deviceId is not null && item.BehaviorBindingId == deviceId)?.Id;
            var unit = signal.EngineeringUnit ?? (pressure is null ? null : "bar");
            Add(SimulationExecutionConditionKind.AnalogInputExcursion, signal.Id, signal.Name, componentId, readers, unit: unit);
            Add(SimulationExecutionConditionKind.AnalogInputDrift, signal.Id, signal.Name, componentId, readers, unit: unit);
        }

        if (configuration.UnitMaterialFlow is { Enabled: true } material)
            foreach (string unitId in material.UnitIds)
            {
                var seats = steps.Where(entry => entry.Step is UnitOperationStep step && step.UnitId == unitId
                    && step.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece).ToArray();
                if (seats.Length == 0) continue;
                Add(SimulationExecutionConditionKind.WorkpiecePlacement, unitId,
                    project?.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.Name ?? unitId, null, seats, unitId);
            }

        foreach (var camera in configuration.Cameras.Where(camera =>
            (camera.NumericalInput?.InputKind ?? camera.ImageGenerator?.MockSettings?.InputKind) == NumericalCameraInputKind.Image2D
            && camera.ScanAxisId is null && camera.ScanConveyorId is null && camera.PixelInspection is null))
        {
            var triggers = steps.Where(entry => entry.Step is TriggerCameraStep step && step.CameraId == camera.Id).ToArray();
            if (triggers.Length == 0) continue;
            var componentId = authored?.FirstOrDefault(item => item.BehaviorBindingId == camera.Id)?.Id;
            Add(SimulationExecutionConditionKind.ExposureVibration, camera.Id, camera.Name, componentId, triggers);
        }

        if (layout is not null && configuration.UnitMaterialFlow is { Enabled: true })
        {
            var materialUnits = layout.UnitCarrierAnchors.Select(anchor => anchor.UnitId)
                .Concat(layout.FixedUnitProductPositions.Keys).ToHashSet(StringComparer.Ordinal);
            foreach (var robot in layout.Robots)
            {
                if (robot.UnitId is { } unitId ? !materialUnits.Contains(unitId) : materialUnits.Count == 0) continue;
                var pickups = steps.Where(entry => entry.Step is SetSignalStep { Value: true } command
                    && command.SignalId == robot.GripCommandChannelId).ToArray();
                if (pickups.Length == 0) continue;
                string name = project?.Devices.FirstOrDefault(device => device.Id == robot.DeviceId)?.Name ?? robot.DeviceId;
                Add(SimulationExecutionConditionKind.RobotPickupFailure, robot.DeviceId, name, robot.ComponentId, pickups, robot.UnitId);
                var moves = steps.Where(entry => entry.Step is SetSignalStep { Value: true } command
                    && robot.Points.Any(point => point.MoveCommandChannelId == command.SignalId)).ToArray();
                if (moves.Length != 0)
                    Add(SimulationExecutionConditionKind.RobotCarryDrop, robot.DeviceId, name, robot.ComponentId, moves, robot.UnitId);
            }
        }
        targets.AddRange(SimulationMaterialConditionTargets.GetTargets(configuration));
        targets.AddRange(CameraExecutionConditionTargets.GetTargets(configuration));
        return targets;
    }

    public IReadOnlyList<string> Validate(SimulationRuntimeConfiguration configuration, SimulationExecutionConditions conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        if (conditions.Conditions.Count == 0) return [];
        var targets = GetTargets(configuration).ToDictionary(target => (target.Kind, target.TargetId));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var targetConditions = new Dictionary<(string, SimulationExecutionConditionKind), List<(SimulationExecutionCondition Rule, SimulationExecutionConditionStep? Step)>>();
        var errors = new List<string>();
        foreach (var condition in conditions.Conditions)
        {
            if (condition is null || string.IsNullOrWhiteSpace(condition.Id) || !ids.Add(condition.Id))
            {
                errors.Add("Each execution condition needs a distinct nonempty ID.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(condition.TargetId) || !targets.TryGetValue((condition.Kind, condition.TargetId), out var target))
            {
                errors.Add($"{condition.Id}: target '{condition.TargetId}' is missing or does not support {condition.Kind} in this recipe.");
                continue;
            }
            SimulationExecutionConditionStep? scope = null;
            if (condition.StepId is not null)
            {
                var matches = target.Steps.Where(step => step.StepId == condition.StepId
                    && (condition.SequenceId is null || step.SequenceId == condition.SequenceId)).ToArray();
                if (matches.Length != 1)
                {
                    errors.Add(matches.Length == 0
                        ? $"{condition.Id}: step '{condition.StepId}' is unavailable for target '{condition.TargetId}' in the requested scope."
                        : $"{condition.Id}: step '{condition.StepId}' is ambiguous for target '{condition.TargetId}'. Select its sequence.");
                    continue;
                }
                scope = matches[0];
            }
            else if (condition.SequenceId is not null)
            {
                errors.Add($"{condition.Id}: select a step in sequence '{condition.SequenceId}'.");
                continue;
            }
            if (scope is null && condition.Kind is SimulationExecutionConditionKind.RobotCarryDrop
                or SimulationExecutionConditionKind.AnalogInputExcursion or SimulationExecutionConditionKind.AnalogInputDrift)
            {
                errors.Add($"{condition.Id}: select a step for {condition.Kind}.");
                continue;
            }
            var targetKind = (condition.TargetId, condition.Kind);
            if (!targetConditions.TryGetValue(targetKind, out var existing)) targetConditions[targetKind] = existing = [];
            foreach (var previous in existing.Where(previous => Overlaps(previous.Rule, previous.Step, condition, scope)))
                errors.Add($"{condition.Id}: overlaps condition '{previous.Rule.Id}' on '{condition.TargetId}' for {condition.Kind}.");
            existing.Add((condition, scope));
            if (!Enum.IsDefined(condition.Occurrence) || condition.EventNumber < 1 || condition.Probability is not (>= 0 and <= 1))
                errors.Add($"{condition.Id}: set an event number of at least 1 and a probability from 0 to 1.");
            bool valid = condition.Kind switch
            {
                SimulationExecutionConditionKind.AxisMotionDelay or SimulationExecutionConditionKind.DigitalInputDelay => condition.DelayMilliseconds > 0,
                SimulationExecutionConditionKind.ForcedDigitalInput => condition.ForcedValue.HasValue && condition.DurationMilliseconds > 0,
                SimulationExecutionConditionKind.WorkpiecePlacement => ValidValue(condition.X, condition.XRange, "wpDx")
                    && ValidValue(condition.Y, condition.YRange, "wpDz") && ValidValue(condition.Rotation, condition.RotationRange, "yaw"),
                SimulationExecutionConditionKind.ExposureVibration => condition.XRange is null && condition.YRange is null && condition.RotationRange is null
                    && condition.Y == 0 && condition.Rotation == 0 && ValidValue(condition.X, null, "shake"),
                SimulationExecutionConditionKind.RobotCarryDrop => condition.DelayMilliseconds >= 0,
                SimulationExecutionConditionKind.ConveyorMaterialSlip => condition.SlipStartMillimeters >= 0
                    && double.IsFinite(condition.SlipEndMillimeters) && condition.SlipEndMillimeters > condition.SlipStartMillimeters
                    && condition.SlipPercent is >= 0 and <= 100,
                SimulationExecutionConditionKind.DigitalOutputDelay or SimulationExecutionConditionKind.CameraTriggerDelay
                    or SimulationExecutionConditionKind.ExternalInspectionResponseDelay => ValidDelay(condition),
                SimulationExecutionConditionKind.AxisMotionBlocked or SimulationExecutionConditionKind.AxisFollowingError
                    or SimulationExecutionConditionKind.AxisServoAlarm or SimulationExecutionConditionKind.CylinderTravelBlocked
                    or SimulationExecutionConditionKind.CylinderExtendedSensorLost => condition.DurationMilliseconds > 0,
                SimulationExecutionConditionKind.AnalogInputExcursion => double.IsFinite(condition.AnalogValue) && condition.DurationMilliseconds >= 0,
                SimulationExecutionConditionKind.AnalogInputDrift => double.IsFinite(condition.AnalogDelta) && condition.DurationMilliseconds > 0,
                SimulationExecutionConditionKind.AxisOriginOffset => double.IsFinite(condition.AxisOriginOffsetMillimeters),
                _ => true
            };
            if (!valid)
                errors.Add(condition.Kind is SimulationExecutionConditionKind.RobotCarryDrop or SimulationExecutionConditionKind.ConveyorMaterialSlip
                    ? $"{condition.Id}: invalid parameters for {condition.Kind}."
                    : $"{condition.Id}: invalid delay, force duration or capture-condition value for {condition.Kind}.");
        }
        return errors;
    }

    public bool RequestsLocalExternalResponder(SimulationExecutionConditions? conditions) =>
        CameraExecutionConditionTargets.RequestsLocalExternalResponder(conditions);

    public bool CanUseLocalExternalResponder(SimulationRuntimeConfiguration configuration, SimulationExecutionConditions? conditions) =>
        CameraExecutionConditionTargets.CanUseLocalExternalResponder(configuration, conditions);

    public bool RequiresLocalExternalResponder(SimulationRuntimeConfiguration configuration) =>
        LocalInspectionRoute.RequiresLocalExternalResponder(configuration);

    internal static bool ReadsInput(CompiledSequenceStep step, string signalId) => step switch
    {
        WaitSignalStep wait => wait.SignalId == signalId || wait.Condition?.Reads(signalId) == true,
        IfSignalStep branch => branch.SignalId == signalId,
        _ => false
    };

    private static bool IsRisingCommand(CompiledSequenceStep step, string signalId) =>
        step is SetSignalStep { Value: true } write && write.SignalId == signalId;

    private static bool ValidDelay(SimulationExecutionCondition condition) => condition.DelayRangeMilliseconds is { } range
        ? range.Minimum >= 0 && range.Maximum is > 0 and <= int.MaxValue && range.Minimum <= range.Maximum
            && range.Minimum == Math.Truncate(range.Minimum) && range.Maximum == Math.Truncate(range.Maximum)
        : condition.DelayMilliseconds > 0;

    private static bool Overlaps(SimulationExecutionCondition first, SimulationExecutionConditionStep? firstStep,
        SimulationExecutionCondition second, SimulationExecutionConditionStep? secondStep)
    {
        if (first.Kind == SimulationExecutionConditionKind.ForcedDigitalInput && first.ForcedValue == second.ForcedValue) return false;
        if ((first.Occurrence == SimulationExecutionConditionOccurrence.Probability && first.Probability == 0)
            || (second.Occurrence == SimulationExecutionConditionOccurrence.Probability && second.Probability == 0)) return false;
        if (first.Kind == SimulationExecutionConditionKind.ConveyorMaterialSlip
            && Math.Max(first.SlipStartMillimeters, second.SlipStartMillimeters) >= Math.Min(first.SlipEndMillimeters, second.SlipEndMillimeters)) return false;
        if (first.Kind == SimulationExecutionConditionKind.ConveyorMaterialSlip
            && (firstStep != secondStep || first.SlipStartMillimeters != second.SlipStartMillimeters
                || first.SlipEndMillimeters != second.SlipEndMillimeters)) return true;
        if (firstStep is not null && secondStep is not null && firstStep != secondStep) return false;
        return firstStep != secondStep
            || first.Occurrence != SimulationExecutionConditionOccurrence.EventNumber
            || second.Occurrence != SimulationExecutionConditionOccurrence.EventNumber
            || first.EventNumber == second.EventNumber;
    }

    private static bool ValidValue(double value, SimulationExecutionConditionRange? range, string key)
    {
        var item = CaptureConditionItems.All.Single(item => item.Key == key);
        return range is { } bounds
            ? bounds.Minimum >= item.Min && bounds.Maximum <= item.Max && bounds.Minimum <= bounds.Maximum
            : value >= item.Min && value <= item.Max;
    }
}
