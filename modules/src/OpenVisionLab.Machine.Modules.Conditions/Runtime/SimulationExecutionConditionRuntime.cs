using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Layout;

using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal sealed class SimulationExecutionConditionRuntime : IExecutionConditionPort
{
    private readonly int _seed;
    private readonly TimeSpan _fixedStep;
    private readonly DeterministicSignalHub _hub;
    private readonly Func<string, IReadOnlyList<StepLocation>> _signalSteps;
    private readonly Func<string, bool?, bool> _force;
    private readonly Action<SimulationExecutionConditionEvent> _record;
    private readonly Dictionary<string, Input> _inputs;
    private readonly Dictionary<(SimulationExecutionConditionKind, string), Condition[]> _other;
    private readonly HashSet<ServoAxisComponent> _delayedAxes = [];
    private readonly Dictionary<ServoAxisComponent, double> _originOffsets = [];
    private readonly Dictionary<string, Output> _outputs;
    private readonly Dictionary<string, PneumaticCylinderRuntimeConfiguration[]> _cylinders;
    private readonly Dictionary<string, PressureReadiness> _pressureReaders;
    private readonly Dictionary<SimulationFaultKey, TimedFault> _timedFaults = [];
    private readonly Dictionary<string, AnalogEffect> _analogEffects = new(StringComparer.Ordinal);
    private readonly Func<SimulationFaultKind, string, bool, bool> _setFault;
    private readonly Func<string, bool> _hasAnalogFault;
    private readonly Action<string> _publishPressure;
    private readonly Action<string, StepLocation> _deliveredOutput;
    private (StepLocation Location, string? Product) _outputSource;
    private readonly Func<string, string?> _robotMoveProduct;
    private readonly HashSet<string> _robotGripSignals = new(StringComparer.Ordinal);
    private readonly HashSet<string> _robotMoveSignals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (StepLocation Location, TimeSpan Time, long Tick, string? HeldProduct)> _robotCommands = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Decision Decision, string InstanceId, TimeSpan Due)> _robotCarries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RobotPickupFeedback> _robotPickupFeedback = new(StringComparer.Ordinal);
    private readonly Dictionary<(string ConveyorId, string ProductId, string ConditionId), (Decision Decision, SlipObservation? Last)> _slips = [];
    private long _tick;
    private TimeSpan _time;

    internal SimulationExecutionConditionRuntime(SimulationExecutionConditions options, TimeSpan fixedStep,
        DeterministicSignalHub hub, Func<string, IReadOnlyList<StepLocation>> signalSteps,
        Func<string, bool?, bool> force, Action<SimulationExecutionConditionEvent> record,
        MachineLayoutRuntimeConfiguration? layout, Func<string, string?> robotMoveProduct,
        Func<SimulationFaultKind, string, bool, bool> setFault, Func<string, bool> hasAnalogFault,
        Action<string> publishPressure, Action<string, StepLocation> deliveredOutput)
    {
        _seed = options.Seed;
        _fixedStep = fixedStep;
        _hub = hub;
        _signalSteps = signalSteps;
        _force = force;
        _record = record;
        _robotMoveProduct = robotMoveProduct;
        _setFault = setFault;
        _hasAnalogFault = hasAnalogFault;
        _publishPressure = publishPressure;
        _deliveredOutput = deliveredOutput;
        var values = options.Conditions.Select(condition => new Condition(condition)).ToArray();
        HasAnalogConditions = values.Any(value => value.Spec.Kind is SimulationExecutionConditionKind.AnalogInputExcursion or SimulationExecutionConditionKind.AnalogInputDrift);
        _inputs = values.Where(value => IsInput(value.Spec.Kind)).GroupBy(value => value.Spec.TargetId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new Input(group.ToArray()) { Transmitted = Read(group.Key) }, StringComparer.Ordinal);
        _other = values.Where(value => !IsInput(value.Spec.Kind)).GroupBy(value => (value.Spec.Kind, value.Spec.TargetId))
            .ToDictionary(group => group.Key, group => group.ToArray());
        _outputs = values.Where(value => value.Spec.Kind is SimulationExecutionConditionKind.DigitalOutputPulseOmission or SimulationExecutionConditionKind.DigitalOutputDelay)
            .GroupBy(value => value.Spec.TargetId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => new Output(), StringComparer.Ordinal);
        _cylinders = (layout?.Components.OfType<PneumaticCylinderRuntimeConfiguration>() ?? [])
            .Where(cylinder => _other.ContainsKey((SimulationExecutionConditionKind.CylinderTravelBlocked, cylinder.Id))
                || _other.ContainsKey((SimulationExecutionConditionKind.CylinderExtendedSensorLost, cylinder.Id)))
            .GroupBy(cylinder => cylinder.ExtendCommandChannelId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        _pressureReaders = (layout?.PressureInputs ?? []).Where(pressure =>
            _other.ContainsKey((SimulationExecutionConditionKind.AnalogInputExcursion, pressure.InputChannelId))
            || _other.ContainsKey((SimulationExecutionConditionKind.AnalogInputDrift, pressure.InputChannelId)))
            .ToDictionary(pressure => pressure.ReadyChannelId, StringComparer.Ordinal);
        if (layout is not null)
            foreach (var robot in layout.Robots)
            {
                if (_other.ContainsKey((SimulationExecutionConditionKind.RobotPickupFailure, robot.DeviceId)))
                    _robotGripSignals.Add(robot.GripCommandChannelId);
                if (_other.ContainsKey((SimulationExecutionConditionKind.RobotCarryDrop, robot.DeviceId)))
                    _robotMoveSignals.UnionWith(robot.Points.Select(point => point.MoveCommandChannelId));
            }
        if (_inputs.Count != 0) hub.SetDigitalInputTransmissionRule(OnSourceEdge);
        if (_outputs.Count != 0) hub.SetDigitalOutputTransmissionRule(OnOutputEdge);
    }

    private readonly record struct SlipObservation(ConveyorMaterialSlipObservation Value, long Tick, TimeSpan Time);

    public void SetBoundary(long tick, TimeSpan time) => (_tick, _time) = (tick, time);

    public bool HasPendingOutput(string channelId) => _outputs.TryGetValue(channelId, out var output) && output.Pending.Count != 0;

    public void Advance(long tick, TimeSpan time)
    {
        SetBoundary(tick, time);
        foreach (var (key, fault) in _timedFaults)
            if (fault.Until <= tick) ReleaseFault(key, fault);
        foreach (var (channelId, analog) in _analogEffects)
        {
            if (tick > analog.EndTick) RestoreAnalog(channelId, analog);
            else if (analog.Decision.Spec.Kind == SimulationExecutionConditionKind.AnalogInputDrift) ApplyAnalog(channelId, analog);
        }
        foreach (var (channelId, output) in _outputs)
            while (output.Pending.TryPeek(out var edge) && edge.Due <= tick)
            {
                output.Pending.Dequeue();
                bool changed = _hub.SetDigitalOutputTransmissionValue(channelId, edge.Value);
                if (edge.Decision is { } decision)
                    Record(decision with { Location = edge.Location }, SignalValue(edge.Value), SignalValue(Read(channelId)), decision.Applied, "OutputDelivered", edge.Product);
                if (changed) OnEquipmentOutputDelivered(channelId, edge.Value, edge.Location, edge.Product, atPhysicalTick: true);
            }
        foreach (var (signal, input) in _inputs)
        {
            if (input.ForcedUntil is { } until && until <= tick)
            {
                bool released = _force(signal, null);
                var decision = input.ForceDecision!;
                Record(decision, Format(decision.Spec.ForcedValue!.Value), Format(Read(signal)), released, "Released");
                input.ForcedUntil = null;
                input.ForceDecision = null;
            }
            while (input.Pending.TryPeek(out var pending) && pending.DueTick <= tick)
            {
                input.Pending.Dequeue();
                input.Transmitted = pending.Value;
                _hub.SetDigitalInputTransmissionValue(signal, pending.Value);
                Record(pending.Decision, Format(pending.Value), Format(Read(signal)), pending.Decision.Applied, "Delivered");
            }
        }
    }

    public void Clear()
    {
        foreach (var (axis, offset) in _originOffsets) axis.WorkOriginOffset = offset;
        _originOffsets.Clear();
        foreach (var (key, fault) in _timedFaults) ReleaseFault(key, fault);
        foreach (var (channelId, analog) in _analogEffects) RestoreAnalog(channelId, analog);
        if (_outputs.Count != 0)
        {
            _hub.SetDigitalOutputTransmissionRule(null);
            foreach (var (channelId, output) in _outputs)
            {
                foreach (var edge in output.Pending)
                    if (edge.Decision is { } decision)
                        Record(decision with { Location = edge.Location }, SignalValue(edge.Value),
                            $"{SignalValue(Read(channelId))};reason=cancelled", false, "OutputCancelled", edge.Product);
                _hub.CancelDigitalOutputTransmission(channelId);
            }
        }
        foreach (var slip in _slips.Values)
            if (slip.Last is { } observation) RecordSlip(slip.Decision, observation);
        _slips.Clear();
        foreach (var axis in _delayedAxes) axis.ReleaseMotionDelay();
        _delayedAxes.Clear();
        if (_inputs.Count == 0) return;
        _hub.SetDigitalInputTransmissionRule(null);
        foreach (var (signal, input) in _inputs)
        {
            input.Pending.Clear();
            if (input.ForcedUntil.HasValue) _force(signal, null);
            _hub.SetDigitalInputTransmissionValue(signal, null);
        }
    }

    public void ObserveRead(string signalId, bool delivered, StepLocation location, string? instanceId)
    {
        if (_pressureReaders.TryGetValue(signalId, out var pressure)
            && _analogEffects.TryGetValue(pressure.InputChannelId, out var analog)
            && analog.Reads.Add((location, delivered)))
        {
            double raw = _hub.ReadAnalogInputNominalValue(pressure.InputChannelId);
            double effective = _hub.ReadAnalogSignal(pressure.InputChannelId).Value!.Value;
            Record(analog.Decision with { Location = location }, AnalogValue(pressure.InputChannelId, raw), $"{AnalogValue(pressure.InputChannelId, effective)};ready={Format(delivered)}",
                true, "AnalogRead", instanceId);
        }
        if (location.StepId is not null && _robotPickupFeedback.TryGetValue(signalId, out var pickup)
            && pickup.InstanceId == instanceId && pickup.Readers.Add(location))
            foreach (var decision in pickup.Decisions)
                Record(decision with { Location = location }, pickup.Raw, RobotValue(true, pickup.Held, delivered, pickup.Position),
                    decision.Applied, "GripFeedback", instanceId);
        if (!_inputs.TryGetValue(signalId, out var input)) return;
        foreach (var decision in input.LastDecisions)
        {
            if (!decision.Owner.Matches(location)) continue;
            if (input.Reads.Add((decision.Spec.Id, location, delivered)))
                Record(decision with { Location = location }, Format(input.RawValue), Format(delivered), decision.Applied, "Read");
        }
    }

    public void DelayMotion(ServoAxisComponent axis, double target, StepLocation location)
    {
        foreach (var decision in Decide(SimulationExecutionConditionKind.AxisMotionDelay, axis.Id, location))
        {
            decision.Owner.Number = decision.Number;
            var delay = decision.Applied ? TimeSpan.FromTicks(ToTicks(decision.Spec.DelayMilliseconds) * _fixedStep.Ticks) : TimeSpan.Zero;
            if (delay > TimeSpan.Zero)
            {
                _delayedAxes.Add(axis);
                axis.DelayCurrentMotion(delay);
            }
            Record(decision, FormattableString.Invariant($"{axis.Position:R} → {target:R}"),
                FormattableString.Invariant($"{delay.TotalMilliseconds:R} ms"), decision.Applied, "MotionAccepted");
        }
    }

    public SignalWriteResult WriteOutput(string channelId, bool value, StepLocation location, string? instanceId)
    {
        _outputSource = (location, instanceId);
        try { return _hub.SetDigitalOutput(channelId, value, SignalWriteOwner.EmbeddedSequence); }
        finally { _outputSource = default; }
    }

    public void OnEquipmentOutputDelivered(string signalId, bool value, StepLocation location, string? instanceId,
        bool atPhysicalTick = false)
    {
        ObserveRobotCommand(signalId, value, location);
        if (!value) return;
        if (atPhysicalTick) _deliveredOutput(signalId, location);
        if (!_cylinders.TryGetValue(signalId, out var cylinders)) return;
        foreach (var cylinder in cylinders)
        {
            BeginFault(SimulationExecutionConditionKind.CylinderTravelBlocked, SimulationFaultKind.CylinderTravelBlocked,
                cylinder.Id, location, instanceId, "command=ON", atPhysicalTick);
            BeginFault(SimulationExecutionConditionKind.CylinderExtendedSensorLost, SimulationFaultKind.CylinderExtendedSensorLost,
                cylinder.Id, location, instanceId, "command=ON", atPhysicalTick);
        }
    }

    public void ApplyMotionFaults(ServoAxisComponent axis, double target, StepLocation location, string? instanceId)
    {
        string raw = FormattableString.Invariant($"position={axis.Position:R};target={target:R}");
        BeginFault(SimulationExecutionConditionKind.AxisMotionBlocked, SimulationFaultKind.AxisMotionBlocked, axis.Id, location, instanceId, raw, false);
        BeginFault(SimulationExecutionConditionKind.AxisFollowingError, SimulationFaultKind.AxisFollowingError, axis.Id, location, instanceId, raw, false);
        BeginFault(SimulationExecutionConditionKind.AxisServoAlarm, SimulationFaultKind.AxisServoAlarm, axis.Id, location, instanceId, raw, false);
    }

    public void ApplyOriginOffset(ServoAxisComponent axis, double target, StepLocation location, string? instanceId)
    {
        foreach (var decision in AdvanceDecisions(SimulationExecutionConditionKind.AxisOriginOffset, axis.Id, location))
        {
            if (decision.Applied)
            {
                _originOffsets.TryAdd(axis, axis.WorkOriginOffset);
                axis.WorkOriginOffset = decision.Spec.AxisOriginOffsetMillimeters;
            }
            Record(decision, FormattableString.Invariant($"position={axis.Position:R};target={target:R}"),
                FormattableString.Invariant($"position={axis.Position:R};machineTarget={target + axis.WorkOriginOffset:R};offset={axis.WorkOriginOffset:R}"),
                decision.Applied, "AxisOriginOffset", instanceId);
        }
    }

    public bool UsesPlacement => _other.Keys.Any(key => key.Item1 == SimulationExecutionConditionKind.WorkpiecePlacement);

    public bool HasAnalogConditions { get; }

    public void BeginAnalogStep(CompiledSequenceStep step, StepLocation location, string? product)
    {
        if (step is IAnalogInputStep analog)
        {
            BeginAnalogEffect(analog.ChannelId, location, product);
            return;
        }
        foreach (var (readySignal, pressure) in _pressureReaders)
            if (SimulationExecutionConditionCatalog.ReadsInput(step, readySignal))
                BeginAnalogEffect(pressure.InputChannelId, location, product);
    }

    public void ObserveAnalogComparison(string channelId, double? observed, double minimum, double maximum, bool? inRange,
        StepLocation location, string? product)
    {
        if (!_analogEffects.TryGetValue(channelId, out var effect)) return;
        string range = inRange switch { true => "inRange", false => "outsideRange", null => "unobserved" };
        Record(effect.Decision with { Location = location }, AnalogValue(channelId, _hub.ReadAnalogInputNominalValue(channelId)),
            FormattableString.Invariant($"{AnalogValue(channelId, observed)};minimum={minimum:R};maximum={maximum:R};comparison={range}"),
            true, "AnalogRead", product);
    }

    private void BeginAnalogEffect(string channelId, StepLocation location, string? product)
    {
        foreach (var kind in new[] { SimulationExecutionConditionKind.AnalogInputExcursion, SimulationExecutionConditionKind.AnalogInputDrift })
            foreach (var decision in AdvanceDecisions(kind, channelId, location))
            {
                double nominal = _hub.ReadAnalogInputNominalValue(channelId);
                if (!decision.Applied || _hasAnalogFault(channelId) || _analogEffects.ContainsKey(channelId))
                {
                    Record(decision, AnalogValue(channelId, nominal), AnalogValue(channelId, _hub.ReadAnalogSignal(channelId).Value),
                        false, decision.Applied ? "AnalogConflict" : "AnalogApplied", product);
                    continue;
                }
                long duration = decision.Spec.DurationMilliseconds == 0 ? 0 : ToTicks(decision.Spec.DurationMilliseconds);
                long end = _tick + (kind == SimulationExecutionConditionKind.AnalogInputDrift ? duration : Math.Max(0, duration - 1));
                var effect = new AnalogEffect(decision, product, _tick, end);
                _analogEffects.Add(channelId, effect);
                if (ApplyAnalog(channelId, effect))
                    Record(decision, AnalogValue(channelId, nominal), AnalogValue(channelId, _hub.ReadAnalogSignal(channelId).Value), true, "AnalogApplied", product);
            }
    }

    public bool OwnsAnalog(string channelId) => _analogEffects.ContainsKey(channelId);

    private bool ApplyAnalog(string id, AnalogEffect effect)
    {
        var spec = effect.Decision.Spec;
        double nominal = _hub.ReadAnalogInputNominalValue(id);
        double value = spec.Kind == SimulationExecutionConditionKind.AnalogInputExcursion ? spec.AnalogValue
            : nominal + spec.AnalogDelta * ((double)(_tick - effect.StartTick) / (effect.EndTick - effect.StartTick));
        if (!double.IsFinite(value))
        {
            RestoreAnalog(id, effect);
            return false;
        }
        _hub.SetAnalogInputTransmissionValue(id, value);
        _publishPressure(id);
        return true;
    }

    private void RestoreAnalog(string id, AnalogEffect effect)
    {
        double prior = _hub.ReadAnalogSignal(id).Value!.Value;
        _hub.SetAnalogInputTransmissionValue(id, null);
        _analogEffects.Remove(id);
        _publishPressure(id);
        Record(effect.Decision, AnalogValue(id, prior), AnalogValue(id, _hub.ReadAnalogInputNominalValue(id)), true, "AnalogRestored", effect.Product);
    }

    private void BeginFault(SimulationExecutionConditionKind kind, SimulationFaultKind faultKind, string id,
        StepLocation location, string? instanceId, string raw, bool atPhysicalTick)
    {
        foreach (var decision in AdvanceDecisions(kind, id, location))
        {
            var key = new SimulationFaultKey(faultKind, id);
            bool applied = decision.Applied && !_timedFaults.ContainsKey(key) && _setFault(faultKind, id, true);
            if (applied)
                _timedFaults.Add(key, new(decision, _tick + ToTicks(decision.Spec.DurationMilliseconds) + (atPhysicalTick ? 0 : 1), instanceId));
            Record(decision, raw, applied ? "fault=ON" : "fault=unchanged", applied,
                decision.Applied && !applied ? "FaultConflict" : "FaultApplied", instanceId);
        }
    }

    private void ReleaseFault(SimulationFaultKey key, TimedFault fault)
    {
        bool released = _setFault(key.Kind, key.TargetId, false);
        _timedFaults.Remove(key);
        Record(fault.Decision, "fault=ON", released ? "fault=OFF" : "fault=unchanged", released, "FaultReleased", fault.Product);
    }

    private bool? OnOutputEdge(string channelId, bool value)
    {
        if (!_outputs.TryGetValue(channelId, out var output)) return null;
        var (location, product) = _outputSource;
        bool delivered = Read(channelId);
        if (value)
        {
            var omissions = AdvanceDecisions(SimulationExecutionConditionKind.DigitalOutputPulseOmission, channelId, location);
            var delays = AdvanceDecisions(SimulationExecutionConditionKind.DigitalOutputDelay, channelId, location);
            var omission = omissions.FirstOrDefault(decision => decision.Applied);
            var delay = delays.FirstOrDefault(decision => decision.Applied);
            output.Omitted = omission is not null;
            output.Delay = !output.Omitted && delay is not null ? SampleDelay(delay) : 0;
            output.Owner = omission ?? delay;
            foreach (var decision in omissions.Concat(delays))
            {
                bool applied = decision == omission || !output.Omitted && decision == delay;
                string reason = output.Omitted ? "omitted" : output.Delay > 0 || output.Pending.Count != 0 ? "queued" : "delivered";
                Record(decision, SignalValue(value), $"{SignalValue(reason == "delivered" || delivered)};reason={reason};delayMs={output.Delay}",
                    applied, "OutputCommand", product);
            }
        }
        else if (output.Owner is { } pulse)
        {
            string reason = output.Omitted ? "omitted" : output.Delay > 0 || output.Pending.Count != 0 ? "queued" : "delivered";
            Record(pulse with { Location = location }, SignalValue(value), $"{SignalValue(reason != "delivered" && delivered)};reason={reason};delayMs={output.Delay}",
                pulse.Applied, "OutputCommand", product);
        }

        if (output.Omitted) return delivered;
        if (output.Delay == 0 && output.Pending.Count == 0) return null;
        long due = _tick + (output.Delay == 0 ? 0 : ToTicks(output.Delay));
        if (output.Pending.Count != 0) due = Math.Max(due, output.LastDue + 1);
        output.Pending.Enqueue(new(value, due, output.Owner, location, product));
        output.LastDue = due;
        return delivered;
    }

    private static string SignalValue(bool value) => $"signal={Format(value)}";
    private string AnalogValue(string channelId, double? value)
    {
        string? unit = _hub.DescribeAnalogInput(channelId).Unit;
        if (unit is null && _pressureReaders.Values.Any(pressure => pressure.InputChannelId == channelId)) unit = "bar";
        return FormattableString.Invariant($"value={value:R};unit={unit}");
    }

    public (double X, double Y, double Rotation) Seat(string unitId, string instanceId, StepLocation location)
    {
        (double X, double Y, double Rotation) placement = default;
        foreach (var decision in Decide(SimulationExecutionConditionKind.WorkpiecePlacement, unitId, location))
        {
            decision.Owner.Number = decision.Number;
            var spec = decision.Spec;
            (double X, double Y, double Rotation) sampled = decision.Applied ? (Sample(decision, spec.X, spec.XRange, 1),
                Sample(decision, spec.Y, spec.YRange, 2), Sample(decision, spec.Rotation, spec.RotationRange, 3)) : default;
            if (decision.Applied) placement = sampled;
            Record(decision, "0 mm, 0 mm, 0°", FormattableString.Invariant($"{sampled.X:R} mm, {sampled.Y:R} mm, {sampled.Rotation:R}°"),
                decision.Applied, "Seated", instanceId);
        }
        return placement;
    }

    internal IReadOnlyList<Decision> PrepareExposure(string cameraId, StepLocation location) =>
        Decide(SimulationExecutionConditionKind.ExposureVibration, cameraId, location);

    internal void CommitExposure(Decision decision, string acquisitionId, double original, double applied)
    {
        decision.Owner.Number = decision.Number;
        Record(decision, FormattableString.Invariant($"{original:R} mm"), FormattableString.Invariant($"{applied:R} mm"),
            decision.Applied, "Acquired", acquisitionId);
    }

    public void ObserveRobotCommand(string signalId, bool value, StepLocation location)
    {
        bool move = _robotMoveSignals.Contains(signalId);
        if (!move && !_robotGripSignals.Contains(signalId)) return;
        if (value) _robotCommands[signalId] = (location, _time, _tick, move ? _robotMoveProduct(signalId) : null);
        else _robotCommands.Remove(signalId);
    }

    internal IReadOnlyList<Decision> PrepareRobotPickup(IRobotRuntime robot)
    {
        var location = _robotCommands.Remove(robot.Configuration.GripCommandChannelId, out var command) && _tick - command.Tick is 0 or 1
            ? command.Location : default;
        return AdvanceDecisions(SimulationExecutionConditionKind.RobotPickupFailure, robot.Configuration.DeviceId, location);
    }

    public void ClearRobotPickupFeedback(IRobotRuntime robot) => _robotPickupFeedback.Remove(robot.Configuration.GrippedChannelId);

    internal void RecordRobotPickup(IRobotRuntime robot, string instanceId, IReadOnlyList<Decision> decisions)
    {
        if (decisions.Count == 0) return;
        var position = (robot.TcpX, robot.TcpY);
        bool held = robot.HeldInstanceId is not null;
        string raw = RobotValue(true, true, true, position);
        string applied = RobotValue(true, held, Read(robot.Configuration.GrippedChannelId), position);
        foreach (var decision in decisions) Record(decision, raw, applied, decision.Applied, "Pickup", instanceId);
        _robotPickupFeedback[robot.Configuration.GrippedChannelId] = new(instanceId, raw, held, position, decisions);
    }

    internal (Decision Decision, double X, double Y)? EvaluateRobotCarry(IRobotRuntime robot)
    {
        string id = robot.Configuration.DeviceId;
        if (_robotCarries.TryGetValue(id, out var carry)
            && (robot.HeldInstanceId != carry.InstanceId || !robot.GripRequested || robot.StartedMoveChannelId is not null))
        {
            RecordUnappliedCarry(carry.Decision, robot, carry.InstanceId);
            _robotCarries.Remove(id);
        }

        if (robot.StartedMoveChannelId is { } channelId && _robotCommands.Remove(channelId, out var command)
            && robot.HeldInstanceId is { } instanceId && command.HeldProduct == instanceId
            && robot.GripRequested && robot.TravelSeconds > 0)
        {
            foreach (var decision in AdvanceDecisions(SimulationExecutionConditionKind.RobotCarryDrop, id, command.Location))
            {
                if (decision.Applied) _robotCarries[id] = (decision, instanceId, command.Time + TimeSpan.FromMilliseconds(decision.Spec.DelayMilliseconds));
                else RecordUnappliedCarry(decision, robot, instanceId);
            }
        }

        if (!_robotCarries.TryGetValue(id, out carry)) return null;
        double elapsed = Math.Max(0, (carry.Due - (_time - _fixedStep)).TotalSeconds);
        if (carry.Due <= _time && robot.TravelSeconds > 0 && (robot.IsMoving || elapsed < robot.TravelSeconds))
        {
            _robotCarries.Remove(id);
            double fraction = Math.Min(1, elapsed / robot.TravelSeconds);
            var (fromX, fromY) = robot.StartingTcp;
            return (carry.Decision, fromX + (robot.TcpX - fromX) * fraction, fromY + (robot.TcpY - fromY) * fraction);
        }
        if (robot.IsMoving) return null;
        RecordUnappliedCarry(carry.Decision, robot, carry.InstanceId);
        _robotCarries.Remove(id);
        return null;
    }

    internal void RecordRobotCarryDrop(Decision decision, IRobotRuntime robot, string instanceId, (double X, double Y) position) =>
        Record(decision, RobotValue(true, true, true, position), RobotValue(true, false, Read(robot.Configuration.GrippedChannelId), position),
            true, "CarryDrop", instanceId);

    public bool OmitHandoffAcknowledgement(string senderUnitId, string instanceId, StepLocation location)
    {
        bool omit = false;
        foreach (var decision in AdvanceDecisions(SimulationExecutionConditionKind.HandoffAcknowledgementOmission, senderUnitId, location))
        {
            Record(decision, "accepted=true;ack=ON", decision.Applied ? "accepted=true;ack=OFF" : "accepted=true;ack=ON",
                decision.Applied, "HandoffAcknowledgement", instanceId);
            omit |= decision.Applied;
        }
        return omit;
    }

    public IReadOnlyList<ConveyorMaterialSlip> SelectConveyorSlip(ConveyorMaterialTravel travel, Func<string, IReadOnlyList<StepLocation>> findSteps)
    {
        if (!_other.TryGetValue((SimulationExecutionConditionKind.ConveyorMaterialSlip, travel.ConveyorId), out var conditions)) return [];
        double low = Math.Min(travel.EncoderBefore, travel.EncoderAfter);
        double high = Math.Max(travel.EncoderBefore, travel.EncoderAfter);
        IReadOnlyList<StepLocation>? locations = null;
        List<ConveyorMaterialSlip>? selected = null;
        foreach (var condition in conditions)
        {
            var spec = condition.Spec;
            var key = (travel.ConveyorId, travel.ProductId, spec.Id);
            if (Math.Max(low, spec.SlipStartMillimeters) >= Math.Min(high, spec.SlipEndMillimeters) || _slips.ContainsKey(key)) continue;
            locations ??= findSteps(travel.ConveyorId);
            var location = locations.FirstOrDefault(condition.Matches);
            if (condition.Decide(this, location) is not { } decision) continue;
            condition.Number = decision.Number;
            _slips.Add(key, (decision, null));
            Record(decision, FormattableString.Invariant($"encoder={travel.EncoderBefore:R};percent={spec.SlipPercent:R}"),
                FormattableString.Invariant($"percent={(decision.Applied ? spec.SlipPercent : 0):R}"), decision.Applied, "SlipEntry", travel.ProductId);
            if (decision.Applied) (selected ??= []).Add(new(spec.SlipStartMillimeters, spec.SlipEndMillimeters, spec.SlipPercent, spec.Id));
        }
        return selected ?? [];
    }

    public void ObserveConveyorSlip(ConveyorMaterialSlipObservation observation)
    {
        var key = (observation.ConveyorId, observation.ProductId, observation.ConditionId);
        if (!_slips.TryGetValue(key, out var selection)) return;
        var measured = new SlipObservation(observation, _tick, _time);
        if (observation.IsFinal) RecordSlip(selection.Decision, measured);
        _slips[key] = (selection.Decision, observation.IsFinal ? null : measured);
    }

    private void RecordSlip(Decision decision, SlipObservation measurement)
    {
        var observation = measurement.Value;
        Record(decision, FormattableString.Invariant($"encoder={observation.EncoderMillimeters:R};percent={observation.SlipPercent:R}"),
            FormattableString.Invariant($"material={observation.MaterialMillimeters:R};difference={observation.EncoderMillimeters - observation.MaterialMillimeters:R};percent={observation.SlipPercent:R}"),
            true, observation.IsFinal ? "SlipCompleted" : "SlipPartial", observation.ProductId, (measurement.Tick, measurement.Time));
    }

    private void RecordUnappliedCarry(Decision decision, IRobotRuntime robot, string instanceId)
    {
        string value = RobotValue(robot.GripRequested, robot.HeldInstanceId is not null, Read(robot.Configuration.GrippedChannelId), (robot.TcpX, robot.TcpY));
        Record(decision, value, value, false, "CarryDropNotApplied", instanceId);
    }

    private static string RobotValue(bool grip, bool held, bool delivered, (double X, double Y) position) =>
        FormattableString.Invariant($"grip={Format(grip)};held={(held ? "true" : "false")};feedback={Format(held)};delivered={Format(delivered)};x={position.X:R};y={position.Y:R}");

    private sealed record RobotPickupFeedback(string InstanceId, string Raw, bool Held, (double X, double Y) Position, IReadOnlyList<Decision> Decisions)
    {
        internal HashSet<StepLocation> Readers { get; } = [];
    }

    private sealed class Output
    {
        internal Queue<OutputEdge> Pending { get; } = new();
        internal Decision? Owner;
        internal int Delay;
        internal bool Omitted;
        internal long LastDue;
    }

    private sealed record OutputEdge(bool Value, long Due, Decision? Decision, StepLocation Location, string? Product);
    private sealed record TimedFault(Decision Decision, long Until, string? Product);

    private sealed record AnalogEffect(Decision Decision, string? Product, long StartTick, long EndTick)
    {
        internal HashSet<(StepLocation Location, bool Ready)> Reads { get; } = [];
    }

    internal IReadOnlyList<Decision> AdvanceDecisions(SimulationExecutionConditionKind kind, string target, StepLocation location)
    {
        var decisions = Decide(kind, target, location);
        foreach (var decision in decisions) decision.Owner.Number = decision.Number;
        return decisions;
    }

    private bool? OnSourceEdge(string signalId, bool raw)
    {
        if (!_inputs.TryGetValue(signalId, out var input)) return null;
        input.RawValue = raw;
        input.Reads.Clear();
        bool delivered = Read(signalId);
        if (raw)
        {
            input.LastDecisions.Clear();
            var locations = _signalSteps(signalId);
            foreach (var condition in input.Conditions)
            {
                var location = locations.FirstOrDefault(condition.Matches);
                if (condition.Decide(this, location) is not { } decision) continue;
                condition.Number = decision.Number;
                input.LastDecisions.Add(decision);
            }
            input.OmitPulse = input.LastDecisions.Any(decision => decision.Applied && decision.Spec.Kind == SimulationExecutionConditionKind.DigitalInputPulseOmission);
            if (input.OmitPulse)
            {
                for (int index = 0; index < input.LastDecisions.Count; index++)
                    if (input.LastDecisions[index] is { Applied: true, Spec.Kind: SimulationExecutionConditionKind.DigitalInputDelay } delayed)
                        input.LastDecisions[index] = delayed with { Applied = false };
            }
            var delays = input.LastDecisions.Where(decision => decision.Spec.Kind == SimulationExecutionConditionKind.DigitalInputDelay);
            // One physical input must satisfy the longest delay requested by its active readers.
            input.DelayDecision = delays.Where(decision => decision.Applied).MaxBy(decision => decision.Spec.DelayMilliseconds) ?? delays.FirstOrDefault();
            foreach (var decision in input.LastDecisions.Where(decision => decision.Spec.Kind != SimulationExecutionConditionKind.ForcedDigitalInput))
                Record(decision, "ON", Format(input.OmitPulse || input.Pending.Count != 0 || input.DelayDecision is { Applied: true } ? delivered : raw),
                    decision.Applied, "Source");
            for (int index = 0; index < input.LastDecisions.Count; index++)
            {
                var forced = input.LastDecisions[index];
                if (forced.Spec.Kind != SimulationExecutionConditionKind.ForcedDigitalInput) continue;
                bool conflict = forced.Applied && input.ForceDecision is { } active && active.Spec.ForcedValue != forced.Spec.ForcedValue;
                bool applied = forced.Applied && !conflict && (input.ForcedUntil.HasValue || _force(signalId, forced.Spec.ForcedValue));
                if (applied)
                {
                    long until = _tick + ToTicks(forced.Spec.DurationMilliseconds);
                    if (input.ForcedUntil is null || until >= input.ForcedUntil)
                    {
                        input.ForcedUntil = until;
                        input.ForceDecision = forced;
                    }
                }
                if (forced.Applied && !applied) input.LastDecisions[index] = forced with { Applied = false };
                Record(forced, "ON", Format(applied ? forced.Spec.ForcedValue!.Value : delivered), applied, conflict ? "ForceConflict" : "Source");
            }
        }

        if (input.OmitPulse) return input.Transmitted;
        if (input.DelayDecision is { Applied: true } || input.Pending.Count > 0)
        {
            var decision = input.DelayDecision ?? (input.Pending.Peek().Decision with { Applied = false });
            long due = _tick + (input.DelayDecision is { Applied: true } ? ToTicks(decision.Spec.DelayMilliseconds) : 0);
            if (input.Pending.Count != 0) due = Math.Max(due, input.LastScheduledTick + 1);
            input.Pending.Enqueue(new PendingEdge(due, raw, decision));
            input.LastScheduledTick = due;
            return input.Transmitted;
        }
        input.Transmitted = raw;
        return null;
    }

    private IReadOnlyList<Decision> Decide(SimulationExecutionConditionKind kind, string target, StepLocation location)
    {
        if (!_other.TryGetValue((kind, target), out var conditions)) return [];
        var decisions = new List<Decision>(conditions.Length);
        foreach (var condition in conditions)
            if (condition.Decide(this, location) is { } decision) decisions.Add(decision);
        return decisions;
    }

    internal void Record(Decision decision, string raw, string applied, bool activated, string phase, string? instanceId = null,
        (long Tick, TimeSpan Time)? measurement = null) =>
        _record(new(decision.Spec.Id, decision.Spec.Kind, decision.Spec.TargetId, decision.Location.StepId, _seed,
            decision.Number, activated, raw, applied, measurement?.Tick ?? _tick, measurement?.Time ?? _time, phase,
            decision.Location.SequenceId, instanceId));

    private bool Read(string id) => _hub.ReadDigitalSignal(id).Value == true;
    internal int SampleDelay(Decision decision) => decision.Spec.DelayRangeMilliseconds is { } range
        ? (int)(range.Minimum + Math.Floor((range.Maximum - range.Minimum + 1) * Sample(decision.Spec, decision.Number, 1)))
        : decision.Spec.DelayMilliseconds;
    private long ToTicks(int milliseconds) => (TimeSpan.FromMilliseconds(milliseconds).Ticks - 1) / _fixedStep.Ticks + 1;
    private static bool IsInput(SimulationExecutionConditionKind kind) => kind is SimulationExecutionConditionKind.DigitalInputDelay
        or SimulationExecutionConditionKind.DigitalInputPulseOmission or SimulationExecutionConditionKind.ForcedDigitalInput;
    private static string Format(bool value) => value ? "ON" : "OFF";
    private double Sample(Decision decision, double value, SimulationExecutionConditionRange? range, int part) => range is { } bounds
        ? bounds.Minimum + (bounds.Maximum - bounds.Minimum) * Sample(decision.Spec, decision.Number, part) : value;

    private double Sample(SimulationExecutionCondition spec, long number, int part)
    {
        var key = FormattableString.Invariant($"{_seed}:{(int)spec.Kind}:{spec.Id.Length}:{spec.Id}:{spec.TargetId.Length}:{spec.TargetId}:{number}:{part}");
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(key), hash);
        return (BinaryPrimitives.ReadUInt64LittleEndian(hash) >> 11) * (1d / (1UL << 53));
    }

    internal sealed record Decision(Condition Owner, StepLocation Location, long Number, bool Applied) : IExecutionConditionDecision
    {
        public SimulationExecutionCondition Spec => Owner.Spec;
        public double ExposureOffset => Spec.X;
    }

    internal sealed class Condition(SimulationExecutionCondition spec)
    {
        internal SimulationExecutionCondition Spec { get; } = spec;
        internal long Number { get; set; }

        internal bool Matches(StepLocation location) => (Spec.StepId is null || Spec.StepId == location.StepId)
            && (Spec.SequenceId is null || Spec.SequenceId == location.SequenceId);

        internal Decision? Decide(SimulationExecutionConditionRuntime runtime, StepLocation location)
        {
            if (!Matches(location)) return null;
            long number = Number + 1;
            bool applied = Spec.Occurrence switch
            {
                SimulationExecutionConditionOccurrence.EventNumber => Spec.EventNumber == number,
                SimulationExecutionConditionOccurrence.Probability => runtime.Sample(Spec, number, 0) < Spec.Probability,
                _ => true
            };
            return new(this, location, number, applied);
        }
    }

    private sealed record PendingEdge(long DueTick, bool Value, Decision Decision);

    private sealed class Input(Condition[] conditions)
    {
        internal Condition[] Conditions { get; } = conditions;
        internal Queue<PendingEdge> Pending { get; } = new();
        internal long LastScheduledTick { get; set; }
        internal List<Decision> LastDecisions { get; } = [];
        internal HashSet<(string Id, StepLocation Location, bool Value)> Reads { get; } = [];
        internal bool RawValue { get; set; }
        internal bool Transmitted { get; set; }
        internal bool OmitPulse { get; set; }
        internal Decision? DelayDecision { get; set; }
        internal long? ForcedUntil { get; set; }
        internal Decision? ForceDecision { get; set; }
    }

    // 포트 구현(C1): 엔진은 결정을 IExecutionConditionDecision으로만 본다. 받은 결정은 이 런타임이 만든 Decision이다.
    IReadOnlyList<IExecutionConditionDecision> IExecutionConditionPort.PrepareExposure(string cameraId, StepLocation location) => PrepareExposure(cameraId, location);
    void IExecutionConditionPort.CommitExposure(IExecutionConditionDecision decision, string acquisitionId, double original, double applied) =>
        CommitExposure((Decision)decision, acquisitionId, original, applied);
    IReadOnlyList<IExecutionConditionDecision> IExecutionConditionPort.PrepareRobotPickup(IRobotRuntime robot) => PrepareRobotPickup(robot);
    void IExecutionConditionPort.RecordRobotPickup(IRobotRuntime robot, string instanceId, IReadOnlyList<IExecutionConditionDecision> decisions) =>
        RecordRobotPickup(robot, instanceId, decisions.Cast<Decision>().ToArray());
    (IExecutionConditionDecision Decision, double X, double Y)? IExecutionConditionPort.EvaluateRobotCarry(IRobotRuntime robot) =>
        EvaluateRobotCarry(robot) is { } carry ? (carry.Decision, carry.X, carry.Y) : null;
    void IExecutionConditionPort.RecordRobotCarryDrop(IExecutionConditionDecision decision, IRobotRuntime robot, string instanceId, (double X, double Y) position) =>
        RecordRobotCarryDrop((Decision)decision, robot, instanceId, position);
}
