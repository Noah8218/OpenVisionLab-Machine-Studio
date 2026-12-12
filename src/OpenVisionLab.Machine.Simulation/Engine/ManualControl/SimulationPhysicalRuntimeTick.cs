using System.Globalization;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Engine;

/// <summary>
/// Advances physical simulation components in the engine's fixed tick order
/// and reports their existing transition messages through the engine boundary.
/// </summary>
internal sealed class SimulationPhysicalRuntimeTick
{
    private static readonly IReadOnlySet<string> EmptyBlockedCylinderIds =
        new HashSet<string>(StringComparer.Ordinal);
    private const double DriveSignalTolerance = 0.01;
    private readonly Action<string, string, string, long, TimeSpan> _emit;
    private readonly Action<VirtualCameraSnapshot, long>? _recordCapture;
    private readonly IHardwareLineScanRuntime? _hardwareLineScan;
    private readonly Action<string, VirtualCameraSnapshot, long, TimeSpan>? _recordCaptureScene;

    internal SimulationPhysicalRuntimeTick(Action<string, string, string, long, TimeSpan> emit, Action<VirtualCameraSnapshot, long>? recordCapture = null,
        IHardwareLineScanRuntime? hardwareLineScan = null, Action<string, VirtualCameraSnapshot, long, TimeSpan>? recordCaptureScene = null)
    {
        _emit = emit ?? throw new ArgumentNullException(nameof(emit));
        _recordCapture = recordCapture;
        _hardwareLineScan = hardwareLineScan;
        _recordCaptureScene = recordCaptureScene;
    }

    internal void Advance(SimulationPhysicalRuntimeTickContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.MachineLayout?.ApplyIndexTableCommands(context.Axes);
        foreach (var axis in context.Axes)
        {
            var previousState = axis.State;
            var driveAlarmWasActive = axis.DriveAlarmActive;
            var driveSignals = context.SignalHub is not null ? axis.DriveSignals : null;
            if (driveSignals?.ServoOnChannelId is { } servoOnChannelId)
            {
                var servoWasOn = axis.IsServoOn;
                // The layout validator guarantees the channel exists, so a rejected read is treated as ON.
                axis.SetServoOn(context.SignalHub!.ReadDigitalSignal(servoOnChannelId) is not { IsAccepted: true, Value: false });
                if (servoWasOn != axis.IsServoOn)
                {
                    Emit("Motion", axis.IsServoOn ? "AxisServoOn" : "AxisServoOff", $"{axis.Id} servo {(axis.IsServoOn ? "ON" : "OFF")}.", context);
                }
            }
            axis.Tick(context.FixedStep);
            if (driveSignals is not null)
            {
                WriteDriveInputs(context.SignalHub!, axis, driveSignals);
            }
            if (!driveAlarmWasActive && axis.DriveAlarmActive)
            {
                Emit(
                    "Motion",
                    "AxisDriveAlarmActivated",
                    $"{axis.Id} following error {axis.FollowingError:F3} exceeded " +
                    $"limit {axis.FollowingErrorLimit:F3}.",
                    context);
            }
            if (previousState == AxisState.Moving && axis.State == AxisState.Idle)
            {
                Emit(
                    "Motion",
                    "AxisTargetReached",
                    $"{axis.Id} reached {axis.Position:F3}.",
                    context);
            }
        }

        if (context.MachineLayout is not null)
        {
            var axisSnapshots = context.Axes.ToDictionary(
                axis => axis.Id,
                axis => axis.CreateSnapshot(),
                StringComparer.Ordinal);
            var cameraSnapshots = context.Cameras.ToDictionary(
                camera => camera.Id,
                camera => camera.CaptureSnapshot(),
                StringComparer.Ordinal);
            context.MachineLayout.SyncUnitCarriers(context.UnitCarrierInstanceIds);
            context.MachineLayout.AdvanceRobots(context.FixedStep.TotalSeconds, context.ExecutionConditions);
            var layoutTick = context.MachineLayout.Tick(
                axisSnapshots,
                context.BlockedCylinderIds ?? EmptyBlockedCylinderIds,
                cameraSnapshots,
                context.LostExtendedSensorCylinderIds);
            foreach (var transition in layoutTick.Transitions)
            {
                Emit(
                    "Sensor",
                    transition.Kind == MachineLayoutTransitionKind.SensorActivated
                        ? "SensorActivated"
                        : "SensorDeactivated",
                    $"{transition.ComponentId} wrote {transition.OutputChannelId} = " +
                    $"{FormatSignal(transition.CurrentValue)}.",
                    context);
            }

            foreach (var transition in layoutTick.CylinderStateTransitions)
            {
                Emit(
                    "Cylinder",
                    "CylinderStateChanged",
                    $"{transition.ComponentId}: {transition.PreviousState} -> " +
                    $"{transition.CurrentState} ({transition.MotionProgress:P0}).",
                    context);
            }

            foreach (var transition in layoutTick.CylinderFeedbackTransitions)
            {
                Emit(
                    "Cylinder",
                    "CylinderFeedbackChanged",
                    $"{transition.ComponentId} wrote {transition.ChannelId} = " +
                    $"{FormatSignal(transition.CurrentValue)}.",
                    context);
            }

            foreach (var transition in layoutTick.ConveyorStateTransitions)
            {
                Emit(
                    "Conveyor",
                    "ConveyorStateChanged",
                    $"{transition.ComponentId}: " +
                    $"{FormatConveyorState(transition.PreviousRunning, transition.PreviousDirection)} -> " +
                    $"{FormatConveyorState(transition.CurrentRunning, transition.CurrentDirection)} " +
                    $"at {transition.SpeedUnitsPerSecond:F3} units/s.",
                    context);
            }
        }

        foreach (var camera in context.Cameras)
        {
            if (_hardwareLineScan?.BeforeCameraTick(camera, context.SignalHub!, context.EventTick, context.EventTime) == false)
                continue;
            var cameraTick = camera.Tick();
            _hardwareLineScan?.AfterCameraTick(camera, cameraTick, context.SignalHub!, context.EventTick, context.EventTime);
            if (cameraTick.Transition == VirtualCameraTickTransition.ExposureCompleted)
            {
                _recordCaptureScene?.Invoke("CameraExposureCompleted", cameraTick.Snapshot, context.EventTick, context.EventTime);
                Emit(
                    "Camera",
                    "CameraExposureCompleted",
                    $"{camera.Id} exposure completed for {cameraTick.Snapshot.CurrentAcquisitionId}; transfer started.",
                    context);
            }
            else if (cameraTick.Transition == VirtualCameraTickTransition.FrameReady)
            {
                _recordCaptureScene?.Invoke("CameraFrameReady", cameraTick.Snapshot, context.EventTick, context.EventTime);
                _recordCapture?.Invoke(cameraTick.Snapshot, context.EventTick);
                var acquisition = cameraTick.CompletedAcquisition!;
                string workpieceContext = string.IsNullOrWhiteSpace(acquisition.WorkpieceComponentId)
                    ? string.Empty
                    : $"; workpiece component '{acquisition.WorkpieceComponentId}'";
                if (!string.IsNullOrWhiteSpace(acquisition.WorkpieceInstanceId))
                {
                    workpieceContext += $"; workpiece instance '{acquisition.WorkpieceInstanceId}'";
                }
                Emit(
                    "Camera",
                    "CameraFrameReady",
                    $"{camera.Id} frame {acquisition.AcquisitionId} is ready for recipe " +
                    $"'{acquisition.RecipeId}'{workpieceContext}" +
                    (acquisition.FrameEvidence is null
                        ? "."
                        : $"; SHA-256 {acquisition.FrameEvidence.ContentSha256}."),
                    context);
                if (acquisition.FrameEvidence?.RawRaster is null || acquisition.InspectionEvidence is not null)
                    Emit(
                        "Vision",
                        "VisionResultReady",
                        acquisition.InspectionEvidence is { } inspection
                            ? $"{acquisition.AcquisitionId} inspection {inspection.InspectionId} result = " +
                              $"{inspection.Decision.ToString().ToUpperInvariant()}; " +
                              $"metrics {FormatInspectionMetrics(inspection.Metrics)}{workpieceContext}."
                            : $"{acquisition.AcquisitionId} placeholder result = " +
                              $"{acquisition.Decision.ToString().ToUpperInvariant()}{workpieceContext}.",
                        context);
            }
            else if (cameraTick.Transition == VirtualCameraTickTransition.ImageNotMeasurable)
            {
                var snapshot = cameraTick.Snapshot;
                _recordCaptureScene?.Invoke("CameraImageNotMeasurable", snapshot, context.EventTick, context.EventTime);
                _recordCapture?.Invoke(snapshot, context.EventTick);
                Emit("Vision", "CameraImageNotMeasurable",
                    $"{camera.Id} acquisition {snapshot.CurrentAcquisitionId}: {snapshot.NumericalInput?.HeightMapMeasurement?.NotMeasurableReason?.ToString() ?? snapshot.NumericalInput?.ImageNotMeasurableReason}.",
                    context);
            }
            else if (cameraTick.Transition == VirtualCameraTickTransition.ExternalResultPending)
            {
                _recordCaptureScene?.Invoke("CameraExternalResultPending", cameraTick.Snapshot, context.EventTick, context.EventTime);
                _recordCapture?.Invoke(cameraTick.Snapshot, context.EventTick);
                Emit(
                    "Camera",
                    "CameraExternalResultPending",
                    $"{camera.Id} frame {cameraTick.Snapshot.CurrentAcquisitionId} transferred and is waiting for an external Result.",
                    context);
            }
        }
    }

    private static void WriteDriveInputs(DeterministicSignalHub hub, ServoAxisComponent axis, AxisDriveSignalConfiguration signals)
    {
        var notMoving = axis.State != AxisState.Moving;
        if (signals.InPositionChannelId is { } inPositionChannelId) hub.SetDigitalInput(inPositionChannelId, notMoving && Math.Abs(axis.CommandPosition - axis.Position) < DriveSignalTolerance, SignalWriteOwner.SimulationComponent);
        if (signals.AlarmChannelId is { } alarmChannelId) hub.SetDigitalInput(alarmChannelId, axis.DriveAlarmActive || axis.IsMotionBlocked, SignalWriteOwner.SimulationComponent);
        if (signals.HomedChannelId is { } homedChannelId) hub.SetDigitalInput(homedChannelId, notMoving && Math.Abs(axis.Position - axis.HomePosition) < DriveSignalTolerance, SignalWriteOwner.SimulationComponent);
    }

    private void Emit(
        string category,
        string code,
        string message,
        SimulationPhysicalRuntimeTickContext context) =>
        _emit(category, code, message, context.EventTick, context.EventTime);

    private static string FormatInspectionMetrics(IReadOnlyDictionary<string, double> metrics) =>
        metrics.Count == 0
            ? "none"
            : string.Join(
                ", ",
                metrics.Select(metric => string.Concat(
                    metric.Key,
                    "=",
                    metric.Value.ToString("R", CultureInfo.InvariantCulture))));

    private static string FormatSignal(bool value) => value ? "ON" : "OFF";

    private static string FormatConveyorState(bool isRunning, ConveyorDirection direction) =>
        isRunning ? $"RUNNING {direction}" : $"STOPPED {direction}";
}

internal sealed record SimulationPhysicalRuntimeTickContext(
    TimeSpan FixedStep,
    long EventTick,
    TimeSpan EventTime,
    IReadOnlyList<ServoAxisComponent> Axes,
    DeterministicMachineLayout? MachineLayout,
    IReadOnlySet<string>? BlockedCylinderIds,
    IReadOnlyList<DeterministicVirtualCamera> Cameras,
    IReadOnlyDictionary<string, string>? UnitCarrierInstanceIds = null,
    DeterministicSignalHub? SignalHub = null,
    IReadOnlySet<string>? LostExtendedSensorCylinderIds = null,
    IExecutionConditionPort? ExecutionConditions = null);
