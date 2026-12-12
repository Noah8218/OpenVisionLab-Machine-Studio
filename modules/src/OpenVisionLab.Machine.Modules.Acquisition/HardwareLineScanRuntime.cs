using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Engine;

/// <summary>Owns the bounded hardware line scan from sensor admission through acquisition completion.</summary>
internal sealed class HardwareLineScanRuntime(
    Func<SequenceCaptureContext?> projectContext, Func<SimulationSnapshot> snapshot,
    Action<string, string, string, long, TimeSpan> emit, Func<string, string, bool>? isSlipping = null) : IHardwareLineScanRuntime
{
    private readonly Dictionary<string, ActiveScan> _active = new(StringComparer.Ordinal);

    internal static bool RequestsHardwareScan(DeviceDefinition device) =>
        HardwareLineScanProfile.IsEnabled(device);

    internal static bool MatchesProfile(VirtualCameraConfiguration camera) =>
        camera is { ScanConveyorId.Length: > 0, TriggerInputChannelId.Length: > 0,
            StrobeLightChannelId.Length: > 0, AutoTriggerInput: false, ScanAxisId: null, ScanLength: > 0,
            NumericalInput: { InputKind: NumericalCameraInputKind.Image2D, AxisId: null }, ImageSet: null, ImageGenerator: null }
        && camera.Inspection?.Provider is not (CameraInspectionProvider.External2D or CameraInspectionProvider.External3D);

    public bool UsesCandidate(DeterministicVirtualCamera camera) =>
        MatchesProfile(camera.Configuration) && projectContext() is { } context && context.CameraIds.Contains(camera.Id)
        && context.Project.Devices.Any(device => device.Id == camera.Id && RequestsHardwareScan(device));

    public bool PhysicalSensorOn(DeterministicVirtualCamera camera) =>
        snapshot().LayoutComponents.Count(part => part.SensorOutputChannelId == camera.TriggerInputChannelId && part.IsDetected == true) == 1;

    public (HardwareScanPlan? Plan, string? Error) Prepare(DeterministicVirtualCamera camera, string? unitId, DeterministicSignalHub hub)
    {
        var project = projectContext()!.Project;
        var light = camera.StrobeLightChannelId!;
        var trigger = camera.TriggerInputChannelId!;
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.First();
        var lightOwners = project.Devices.Where(device => device.ChannelIds.Contains(light, StringComparer.Ordinal)).ToArray();
        if (project.Devices.Count(device => device.Camera is { LightAlwaysOn: false } authored && authored.LightChannelId == light) != 1
            || lightOwners.Length != 1 || lightOwners[0].Kind != DeviceKind.IoBlock
            || !layout.Components.Any(part => part.Kind == LayoutComponentKind.DigitalIo && part.UnitId == unitId && part.BehaviorBindingId == lightOwners[0].Id)
            || project.Devices.Any(device => device.Conveyor?.RunCommandChannelId == light
                || device.Conveyor?.ReverseCommandChannelId == light || device.Cylinder?.ExtendCommandChannelId == light)
            || project.Channels.FirstOrDefault(channel => channel.Id == light) is not { Kind: ChannelKind.DigitalOutput, InitialValue: 0, InterlockIds.Count: 0 }
            || project.Sequences.SelectMany(sequence => sequence.Steps).Any(step =>
                step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel && step.TargetId == light)
            || hub.ReadDigitalSignal(light) is not { IsAccepted: true, Value: false } || _active.ContainsKey(camera.Id))
            return (null, $"Hardware scan '{camera.Id}' requires an idle dedicated strobe output '{light}'.");

        if (camera.Configuration.NumericalInput is not { InputKind: NumericalCameraInputKind.Image2D }
            || camera.InspectionProvider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D
            || MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(project, camera.Id) is not
                { Problem: ScanConveyorProblem.None, ConveyorComponentId: { } conveyorId }
            || unitId is null)
            return (null, $"Hardware scan '{camera.Id}' requires a numerical 2D belt capture in a material unit.");

        var current = snapshot();
        var sensorParts = HardwareLineScanProfile.EntrySensors(project, layout.Components, unitId, trigger).ToArray();
        if (sensorParts.Length != 1 || hub.ReadDigitalSignal(trigger) is not { IsAccepted: true, Value: true }
            || current.LayoutComponents.FirstOrDefault(part => part.Id == sensorParts[0].Id) is not { IsDetected: true } sensor
            || current.UnitMaterialSlots.FirstOrDefault(slot => slot.UnitId == unitId) is not { State: "Occupied", InstanceId: { } instance, X: double start, Y: double y } occupied)
            return (null, $"Hardware scan '{camera.Id}' requires a live physical sensor and its occupied material slot.");

        double sensorY = project.Devices.First(device => device.Id == sensorParts[0].BehaviorBindingId).Sensor?.DetectionCenterY ?? sensor.Y;
        if (current.LayoutComponents.FirstOrDefault(part => part.Id == conveyorId) is not
                { ConveyorRunning: true, ConveyorDirection: ConveyorDirection.Forward, RotationDegrees: 0,
                    ConveyorSpeedUnitsPerSecond: > 0, ConveyorEncoderPositionMillimeters: double encoderStart } conveyor
            || !layout.Components.Any(part => part.Kind == LayoutComponentKind.FeedPosition && part.UnitId == unitId && part.MaterialConveyorId == conveyorId)
            || Math.Abs(start - sensor.X) > (sensor.Width + (occupied.Footprint?.Width ?? UnitCarrierAnchorRuntimeConfiguration.PieceLength)) / 2
            || Math.Abs(y - sensorY) > (sensor.Height + (occupied.Footprint?.Height ?? UnitCarrierAnchorRuntimeConfiguration.PieceWidth)) / 2)
            return (null, $"Hardware scan '{camera.Id}' requires the sensed product on its moving forward belt.");

        var resolved = CameraCaptureInputResolver.Resolve(project, current, camera.Id, VirtualCameraCaptureMode.Scene).Input;
        if (resolved is not { CameraX: double line, CameraY: double lineY, ProductLength: double length, ProductWidth: double width }
            || resolved.WorkpieceInstanceId != instance || Math.Abs(y - conveyor.Y) + width / 2 > conveyor.Height / 2
            || Math.Abs(y - lineY) + width / 2 > (camera.Configuration.NumericalInput.FieldOfViewHeight ?? 0) / 2)
            return (null, $"Hardware scan '{camera.Id}' cannot resolve this product and the transverse optical field.");

        double scanLength = camera.Configuration.ScanLength;
        double end = start + scanLength;
        double margin = CaptureFitCalculator.Margin(camera.Configuration.NumericalInput.FieldOfView, camera.Configuration.NumericalInput.ResolutionWidth ?? 0);
        double requiredStart = line - length / 2 - margin, requiredEnd = line + length / 2 + margin;
        if (start > requiredStart || end < requiredEnd || end + length / 2 > conveyor.X + conveyor.Width / 2)
            return (null, FormattableString.Invariant(
                $"Hardware scan '{camera.Id}' optical coverage: product center [{start:F3}, {end:F3}] mm must contain [{requiredStart:F3}, {requiredEnd:F3}] mm about line {line:F3} mm without leaving belt '{conveyorId}'."));

        // Synthetic image X is the time-axis offset of center crossing from the midpoint of the scan.
        var input = resolved with { RelativeX = line - (start + scanLength / 2) };
        return (new HardwareScanPlan(unitId, instance, sensor.Id, conveyorId, light, start, end, y, line, requiredEnd, encoderStart, input), null);
    }

    public bool Start(DeterministicVirtualCamera camera, HardwareScanPlan plan, string acquisition, DeterministicSignalHub hub, long tick, TimeSpan time)
    {
        var current = camera.CaptureSnapshot();
        if (current.CurrentAcquisitionId != acquisition || current.WorkpieceId != plan.InstanceId) return false;
        var write = hub.SetDigitalOutput(plan.LightId, true, SignalWriteOwner.EmbeddedSequence);
        if (!write.IsAccepted || !write.StateChanged) return false;
        _active.Add(camera.Id, new ActiveScan(camera, plan, acquisition, plan.StartX));
        Publish("HardwareScanStrobeOn", camera.Id, plan, acquisition, tick, time,
            FormattableString.Invariant($"start={plan.StartX:F3}, end={plan.EndX:F3}, line={plan.LineX:F3}, requiredEnd={plan.RequiredEndX:F3} mm"));
        return true;
    }

    public bool BeforeCameraTick(DeterministicVirtualCamera camera, DeterministicSignalHub hub, long tick, TimeSpan time)
    {
        if (!_active.TryGetValue(camera.Id, out var scan)) return true;
        var live = camera.CaptureSnapshot();
        if (live.CurrentAcquisitionId != scan.AcquisitionId || live.State is not (VirtualCameraState.Exposing or VirtualCameraState.Transferring))
        {
            Release(scan, hub, tick, time, "acquisition changed");
            return true;
        }
        if (live.State != VirtualCameraState.Exposing) return true;

        var state = snapshot();
        var slot = state.UnitMaterialSlots.FirstOrDefault(slot => slot.UnitId == scan.Plan.UnitId);
        bool slipping = isSlipping?.Invoke(scan.Plan.UnitId, scan.Plan.InstanceId) == true;
        scan.MaterialSlipped |= slipping;
        if (state.LayoutComponents.FirstOrDefault(part => part.Id == scan.Plan.ConveyorId) is
                { ConveyorRunning: true, ConveyorDirection: ConveyorDirection.Forward, ConveyorEncoderPositionMillimeters: double encoder }
            && slot is { State: "Occupied", X: double x, Y: double y } && slot.InstanceId == scan.Plan.InstanceId
            && (x > scan.PreviousX || slipping && x == scan.PreviousX) && Math.Abs(y - scan.Plan.Y) < 0.001)
        {
            scan.PreviousX = x;
            scan.EncoderTravel = encoder - scan.Plan.EncoderStart;
            double requiredEnd = scan.MaterialSlipped ? scan.Plan.RequiredEndX : scan.Plan.EndX;
            if (live.ExposureTicksRemaining != 1 || scan.EncoderTravel >= scan.Plan.EndX - scan.Plan.StartX - 0.001 && x >= requiredEnd - 0.001)
                return true;
        }

        camera.Fault();
        Release(scan, hub, tick, time, "belt stopped, product changed, or optical coverage was incomplete");
        return false;
    }

    public void AfterCameraTick(DeterministicVirtualCamera camera, VirtualCameraTickResult result,
        DeterministicSignalHub hub, long tick, TimeSpan time)
    {
        if (!_active.TryGetValue(camera.Id, out var scan) || result.Snapshot.CurrentAcquisitionId != scan.AcquisitionId
            || result.Snapshot.State is VirtualCameraState.Exposing or VirtualCameraState.Transferring) return;
        Release(scan, hub, tick, time, result.Transition.ToString());
    }

    public bool Cancel(DeterministicSignalHub hub, long tick, TimeSpan time, string reason)
    {
        if (_active.Count == 0) return false;
        foreach (var scan in _active.Values.ToArray())
        {
            scan.Camera.ResetCycle();
            Release(scan, hub, tick, time, reason);
        }
        return true;
    }

    private void Release(ActiveScan scan, DeterministicSignalHub hub, long tick, TimeSpan time, string reason)
    {
        var write = hub.SetDigitalOutput(scan.Plan.LightId, false, SignalWriteOwner.EmbeddedSequence);
        if (!write.IsAccepted) throw new InvalidOperationException($"Cannot release scan strobe '{scan.Plan.LightId}': {write.ErrorCode}.");
        _active.Remove(scan.Camera.Id);
        Publish("HardwareScanStrobeOff", scan.Camera.Id, scan.Plan, scan.AcquisitionId, tick, time,
            FormattableString.Invariant($"{reason}, encoderTravel={scan.EncoderTravel:F3} mm, materialTravel={scan.PreviousX - scan.Plan.StartX:F3} mm"));
    }

    private void Publish(string code, string cameraId, HardwareScanPlan plan, string acquisition, long tick, TimeSpan time, string detail) =>
        emit("Camera", code,
            $"camera={cameraId}, acquisition={acquisition}, product={plan.InstanceId}, sensor={plan.SensorId}, strobe={plan.LightId}: {detail}", tick, time);

    private sealed class ActiveScan(DeterministicVirtualCamera camera, HardwareScanPlan plan, string acquisitionId, double previousX)
    {
        internal DeterministicVirtualCamera Camera { get; } = camera;
        internal HardwareScanPlan Plan { get; } = plan;
        internal string AcquisitionId { get; } = acquisitionId;
        internal double PreviousX { get; set; } = previousX;
        internal double EncoderTravel { get; set; }
        public bool MaterialSlipped { get; set; }
    }
}

