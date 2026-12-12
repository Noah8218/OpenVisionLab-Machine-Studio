using System.Collections.Immutable;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;

using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal sealed class SimulationFaultCommandHandler(SimulationFaultRuntime? activeFaults = null) : IFaultRuntimePort
{
    private readonly SimulationFaultRuntime _activeFaults = activeFaults ?? new();
    private Dictionary<SimulationFaultKey, SimulationFaultSnapshot>? _conditionFaults;

    public bool HasActiveFaults => _activeFaults.Count != 0;

    public bool Handles(SimulationCommand command) => command is InjectSimulationFaultCommand or ClearSimulationFaultCommand;

    internal IEnumerable<SimulationFaultSnapshot> CaptureFaults() => _activeFaults.Values;

    public void AppendSnapshotExtensions(IDictionary<string, object> extensions) =>
        extensions.Add(ConditionsSnapshotExtensions.FaultsKey,
            _activeFaults.Values.OrderBy(fault => fault.Kind).ThenBy(fault => fault.TargetId, StringComparer.Ordinal).ToImmutableList());

    public void Clear() => _activeFaults.Clear();

    public (SimulationCommandErrorCode Code, string Detail)? RejectDigitalInputForce(string channelId, string? sensorId = null)
    {
        if (!_activeFaults.ContainsKey(new(SimulationFaultKind.StuckDigitalInput, channelId))) return null;
        return sensorId is null
            ? (SimulationCommandErrorCode.SignalWriteRejected, $"Input '{channelId}' has an active stuck-input fault.")
            : (SimulationCommandErrorCode.DigitalSensorInterlocked, $"Digital sensor '{sensorId}' has an active stuck-input fault.");
    }

    public (SimulationCommandErrorCode Code, string Detail)? RejectCylinderTravel(string cylinderId) =>
        _activeFaults.ContainsKey(new(SimulationFaultKind.CylinderTravelBlocked, cylinderId))
            ? (SimulationCommandErrorCode.CylinderInterlocked, $"Cylinder '{cylinderId}' travel is blocked by an active fault.") : null;

    public (SimulationCommandErrorCode Code, string Detail)? RejectSequenceRetry() =>
        HasActiveFaults ? (SimulationCommandErrorCode.SequenceRetryRejected, "Clear active simulation faults before retrying the sequence.") : null;

    public (IReadOnlySet<string>? TravelBlocked, IReadOnlySet<string>? ExtendedSensorLost) GetCylinderEffects() =>
        (CylinderTargets(SimulationFaultKind.CylinderTravelBlocked), CylinderTargets(SimulationFaultKind.CylinderExtendedSensorLost));

    public bool ControlsAnalogInput(string signalId) => _activeFaults.ContainsKey(new(SimulationFaultKind.AnalogInputValue, signalId));

    public bool ApplyConditionInputForce(string signalId, bool? value, SimulationFaultCommandContext context) =>
        SetConditionFault(new(SimulationFaultKind.StuckDigitalInput, signalId), value.HasValue, value, context);

    public bool ApplyConditionEquipmentFault(object kind, string id, bool activate, SimulationFaultCommandContext context) =>
        SetConditionFault(new((SimulationFaultKind)kind, id), activate, null, context);

    public void ReleaseConditionOwnership() => _conditionFaults = null;

    public SimulationFaultCommandOutcome Apply(
        SimulationCommand command,
        SimulationFaultCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(context);

        if (command is InjectSimulationFaultCommand { Kind: SimulationFaultKind.AnalogInputValue } analog
            && context.IsAnalogInputOwned?.Invoke(analog.TargetId) == true)
            return Reject(command, context, SimulationCommandErrorCode.FaultAlreadyActive, "The analog input is controlled by an active execution condition.");

        return command switch
        {
            InjectSimulationFaultCommand inject => ApplyInjectFault(command, inject, context),
            ClearSimulationFaultCommand clear => ApplyClearFault(command, clear, context),
            _ => Reject(
                command,
                context,
                SimulationCommandErrorCode.UnsupportedCommand,
                $"Command '{command.GetType().Name}' is not supported.")
        };
    }

    private IReadOnlySet<string> CylinderTargets(SimulationFaultKind kind) => _activeFaults.Values
        .Where(fault => fault.Kind == kind).Select(fault => fault.TargetId).ToHashSet(StringComparer.Ordinal);

    private bool SetConditionFault(SimulationFaultKey key, bool activate, bool? force, SimulationFaultCommandContext context)
    {
        if (!activate && (_conditionFaults is null || !_conditionFaults.Remove(key, out var owned)
            || !_activeFaults.TryGetValue(key, out var current) || !ReferenceEquals(owned, current))) return false;
        SimulationCommand command = activate ? new InjectSimulationFaultCommand(key.Kind, key.TargetId, force)
            : new ClearSimulationFaultCommand(key.Kind, key.TargetId);
        var outcome = Apply(command, context);
        if (outcome.Result.IsAccepted && activate)
            (_conditionFaults ??= [])[key] = _activeFaults[key];
        return outcome.Result.IsAccepted;
    }

    private SimulationFaultCommandOutcome ApplyInjectFault(
        SimulationCommand command,
        InjectSimulationFaultCommand injectFault,
        SimulationFaultCommandContext context)
    {
        if (string.IsNullOrWhiteSpace(injectFault.TargetId))
        {
            return Reject(
                command,
                context,
                SimulationCommandErrorCode.FaultParameterInvalid,
                "A fault target id is required.");
        }

        var key = new SimulationFaultKey(injectFault.Kind, injectFault.TargetId);
        if (_activeFaults.ContainsKey(key))
        {
            return Reject(
                command,
                context,
                SimulationCommandErrorCode.FaultAlreadyActive,
                $"Fault '{injectFault.Kind}' is already active for '{injectFault.TargetId}'.");
        }

        if (injectFault.Kind != SimulationFaultKind.AnalogInputValue && injectFault.AnalogValue.HasValue)
        {
            return Reject(command, context, SimulationCommandErrorCode.FaultParameterInvalid,
                $"Fault '{injectFault.Kind}' does not accept an analog value.");
        }

        double? previousAnalogValue = null;
        switch (injectFault.Kind)
        {
            case SimulationFaultKind.AnalogInputValue:
                if (injectFault.ForcedValue.HasValue || injectFault.AnalogValue is not double value || !double.IsFinite(value))
                {
                    return Reject(command, context, SimulationCommandErrorCode.FaultParameterInvalid,
                        "AnalogInputValue requires a finite numeric value.");
                }

                var analogWrite = context.SignalHub.SetAnalogInput(injectFault.TargetId, value, SignalWriteOwner.Manual);
                if (!analogWrite.IsAccepted)
                {
                    return Reject(command, context, SimulationCommandErrorCode.FaultTargetNotFound,
                        $"Analog-input fault target '{injectFault.TargetId}' is unavailable: {analogWrite.ErrorCode}.");
                }

                previousAnalogValue = analogWrite.PreviousValue;
                context.MachineLayout?.PublishPressureReadiness(injectFault.TargetId);
                break;

            case SimulationFaultKind.StuckDigitalInput:
                if (!injectFault.ForcedValue.HasValue)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultParameterInvalid,
                        "StuckDigitalInput requires a forced Boolean value.");
                }

                if (context.SignalHub.CaptureSnapshot().TryGetSignal(
                        injectFault.TargetId,
                        out DigitalSignalSnapshot? inputSignal)
                    && inputSignal?.OverrideValue.HasValue == true)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultApplicationRejected,
                        $"Digital-input target '{injectFault.TargetId}' already has a manual force.");
                }

                DigitalInputOverrideResult inputOverride = context.SignalHub.SetDigitalInputOverride(
                    injectFault.TargetId,
                    injectFault.ForcedValue.Value);
                if (!inputOverride.IsAccepted)
                {
                    return Reject(
                        command,
                        context,
                        inputOverride.ErrorCode is SignalHubErrorCode.ChannelNotFound
                            or SignalHubErrorCode.ChannelKindMismatch
                            ? SimulationCommandErrorCode.FaultTargetNotFound
                            : SimulationCommandErrorCode.FaultApplicationRejected,
                        $"Digital-input fault target '{injectFault.TargetId}' is unavailable: " +
                        $"{inputOverride.ErrorCode}.");
                }
                break;

            case SimulationFaultKind.CylinderTravelBlocked:
                if (injectFault.ForcedValue.HasValue)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultParameterInvalid,
                        "CylinderTravelBlocked does not accept a forced Boolean value.");
                }

                if (context.MachineLayout is null
                    || !context.MachineLayout.ContainsCylinder(injectFault.TargetId))
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultTargetNotFound,
                        $"Cylinder fault target '{injectFault.TargetId}' was not found.");
                }
                break;

            case SimulationFaultKind.AxisMotionBlocked:
                if (injectFault.ForcedValue.HasValue)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultParameterInvalid,
                        "AxisMotionBlocked does not accept a forced Boolean value.");
                }

                var blockedAxis = context.Axes.FirstOrDefault(axis =>
                    string.Equals(axis.Id, injectFault.TargetId, StringComparison.Ordinal));
                if (blockedAxis is null)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultTargetNotFound,
                        $"Axis fault target '{injectFault.TargetId}' was not found.");
                }

                if (_activeFaults.ContainsKey(new SimulationFaultKey(SimulationFaultKind.AxisServoAlarm, injectFault.TargetId)))
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultApplicationRejected,
                        $"Axis '{injectFault.TargetId}' already has AxisServoAlarm; motion block cannot be combined.");
                }

                blockedAxis.SetMotionBlocked(true);
                break;

            case SimulationFaultKind.CylinderExtendedSensorLost:
                if (injectFault.ForcedValue.HasValue)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultParameterInvalid,
                        "CylinderExtendedSensorLost does not accept a forced Boolean value.");
                }

                if (context.MachineLayout is null
                    || !context.MachineLayout.ContainsCylinder(injectFault.TargetId))
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultTargetNotFound,
                        $"Cylinder fault target '{injectFault.TargetId}' was not found.");
                }
                break;

            case SimulationFaultKind.AxisServoAlarm:
                if (injectFault.ForcedValue.HasValue)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultParameterInvalid,
                        "AxisServoAlarm does not accept a forced Boolean value.");
                }

                var servoAlarmAxis = context.Axes.FirstOrDefault(axis =>
                    string.Equals(axis.Id, injectFault.TargetId, StringComparison.Ordinal));
                if (servoAlarmAxis is null)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultTargetNotFound,
                        $"Axis fault target '{injectFault.TargetId}' was not found.");
                }

                // Both kinds share SetMotionBlocked; clearing one would release the other.
                if (_activeFaults.ContainsKey(new SimulationFaultKey(SimulationFaultKind.AxisMotionBlocked, injectFault.TargetId)))
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultApplicationRejected,
                        $"Axis '{injectFault.TargetId}' already has AxisMotionBlocked; servo alarm cannot be combined.");
                }

                servoAlarmAxis.SetMotionBlocked(true);
                break;

            case SimulationFaultKind.AxisFollowingError:
                if (injectFault.ForcedValue.HasValue)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultParameterInvalid,
                        "AxisFollowingError does not accept a forced Boolean value.");
                }

                var followingErrorAxis = context.Axes.FirstOrDefault(axis =>
                    string.Equals(axis.Id, injectFault.TargetId, StringComparison.Ordinal));
                if (followingErrorAxis is null)
                {
                    return Reject(
                        command,
                        context,
                        SimulationCommandErrorCode.FaultTargetNotFound,
                        $"Axis fault target '{injectFault.TargetId}' was not found.");
                }

                followingErrorAxis.SetFollowingErrorInjected(true);
                break;

            default:
                return Reject(
                    command,
                    context,
                    SimulationCommandErrorCode.FaultParameterInvalid,
                    $"Fault kind '{injectFault.Kind}' is unsupported.");
        }

        var snapshot = new SimulationFaultSnapshot(
            injectFault.Kind,
            injectFault.TargetId,
            injectFault.ForcedValue,
            context.CommandBoundaryTick,
            context.CommandBoundaryTime)
        {
            AnalogValue = injectFault.AnalogValue,
            PreviousAnalogValue = previousAnalogValue
        };
        _activeFaults.Add(snapshot);
        return Accept(
            command,
            context,
            $"Fault '{injectFault.Kind}' injected for '{injectFault.TargetId}'.",
            new SimulationFaultCommandEvent("Fault", "FaultInjected", FormatFault(snapshot)));
    }

    private SimulationFaultCommandOutcome ApplyClearFault(
        SimulationCommand command,
        ClearSimulationFaultCommand clearFault,
        SimulationFaultCommandContext context)
    {
        if (string.IsNullOrWhiteSpace(clearFault.TargetId))
        {
            return Reject(
                command,
                context,
                SimulationCommandErrorCode.FaultParameterInvalid,
                "A fault target id is required.");
        }

        var key = new SimulationFaultKey(clearFault.Kind, clearFault.TargetId);
        if (!_activeFaults.TryGetValue(key, out SimulationFaultSnapshot? activeFault))
        {
            return Reject(
                command,
                context,
                SimulationCommandErrorCode.FaultNotActive,
                $"Fault '{clearFault.Kind}' is not active for '{clearFault.TargetId}'.");
        }

        var events = new List<SimulationFaultCommandEvent>();
        if (clearFault.Kind == SimulationFaultKind.StuckDigitalInput)
        {
            DigitalInputOverrideResult inputOverride = context.SignalHub.SetDigitalInputOverride(
                clearFault.TargetId,
                null);
            if (!inputOverride.IsAccepted)
            {
                return Reject(
                    command,
                    context,
                    SimulationCommandErrorCode.FaultApplicationRejected,
                    $"Digital-input override could not be cleared: {inputOverride.ErrorCode}.");
            }
        }
        else if (clearFault.Kind == SimulationFaultKind.AnalogInputValue && activeFault.PreviousAnalogValue is double previous)
        {
            var restored = context.SignalHub.SetAnalogInput(clearFault.TargetId, previous, SignalWriteOwner.Manual);
            if (!restored.IsAccepted)
            {
                return Reject(command, context, SimulationCommandErrorCode.FaultApplicationRejected,
                    $"Analog-input value could not be restored: {restored.ErrorCode}.");
            }
            context.MachineLayout?.PublishPressureReadiness(clearFault.TargetId);
        }
        else if (clearFault.Kind is SimulationFaultKind.AxisMotionBlocked or SimulationFaultKind.AxisServoAlarm)
        {
            var blockedAxis = context.Axes.FirstOrDefault(axis =>
                string.Equals(axis.Id, clearFault.TargetId, StringComparison.Ordinal));
            if (blockedAxis is null)
            {
                return Reject(
                    command,
                    context,
                    SimulationCommandErrorCode.FaultApplicationRejected,
                    $"Axis fault target '{clearFault.TargetId}' could not be recovered.");
            }

            blockedAxis.SetMotionBlocked(false);
        }
        else if (clearFault.Kind == SimulationFaultKind.AxisFollowingError)
        {
            var followingErrorAxis = context.Axes.FirstOrDefault(axis =>
                string.Equals(axis.Id, clearFault.TargetId, StringComparison.Ordinal));
            if (followingErrorAxis is null)
            {
                return Reject(
                    command,
                    context,
                    SimulationCommandErrorCode.FaultApplicationRejected,
                    $"Axis fault target '{clearFault.TargetId}' could not be recovered.");
            }

            var alarmWasActive = followingErrorAxis.DriveAlarmActive;
            followingErrorAxis.SetFollowingErrorInjected(false);
            if (alarmWasActive)
            {
                events.Add(new SimulationFaultCommandEvent(
                    "Motion",
                    "AxisDriveAlarmCleared",
                    $"{followingErrorAxis.Id} drive alarm cleared; axis is stopped."));
            }
        }

        _activeFaults.Remove(key);
        events.Add(new SimulationFaultCommandEvent(
            "Fault",
            "FaultCleared",
            $"Cleared {FormatFault(activeFault)}"));
        return Accept(
            command,
            context,
            $"Fault '{clearFault.Kind}' cleared for '{clearFault.TargetId}'.",
            events);
    }

    private static SimulationFaultCommandOutcome Accept(
        SimulationCommand command,
        SimulationFaultCommandContext context,
        string detail,
        SimulationFaultCommandEvent? operationEvent = null) =>
        Accept(
            command,
            context,
            detail,
            operationEvent is null ? null : new[] { operationEvent });

    private static SimulationFaultCommandOutcome Accept(
        SimulationCommand command,
        SimulationFaultCommandContext context,
        string detail,
        IReadOnlyList<SimulationFaultCommandEvent>? events) =>
        new(
            SimulationCommandResult.Accepted(
                command,
                context.CommandBoundaryTick,
                context.CommandBoundaryTime,
                detail),
            events);

    private static SimulationFaultCommandOutcome Reject(
        SimulationCommand command,
        SimulationFaultCommandContext context,
        SimulationCommandErrorCode errorCode,
        string detail) =>
        new(
            SimulationCommandResult.Rejected(
                command,
                context.CommandBoundaryTick,
                context.CommandBoundaryTime,
                errorCode,
                detail));

    private static string FormatFault(SimulationFaultSnapshot fault) =>
        fault.AnalogValue is double analog ? FormattableString.Invariant($"{fault.Kind} on '{fault.TargetId}' set to {analog}.")
        : fault.ForcedValue.HasValue
            ? $"{fault.Kind} on '{fault.TargetId}' forced to {FormatSignal(fault.ForcedValue.Value)}."
            : $"{fault.Kind} on '{fault.TargetId}'.";

    private static string FormatSignal(bool value) => value ? "ON" : "OFF";
}
