using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.Devices;

public enum HardwareLineScanProblem
{
    None, FixedCamera, MaterialBelt, BeltRequired, EntrySensor, StrobeOutput, StrobeConflict, ScanLength, NumericalInput
}

public static class HardwareLineScanProfile
{
    public const string SourceProperty = "sequenceScanSource";
    public const string SourceValue = "physicalHardware";
    public const string ConveyorProperty = "sequenceScanConveyorId";

    public static bool IsEnabled(DeviceDefinition? device) =>
        device?.Properties?.GetValueOrDefault(SourceProperty) == SourceValue;

    public static string? ConveyorId(DeviceDefinition? device) =>
        device?.Properties?.GetValueOrDefault(ConveyorProperty);

    public static IEnumerable<LayoutComponentDefinition> Belts(MachineProjectDocument project,
        IEnumerable<LayoutComponentDefinition> parts, string? unitId) =>
        parts.Where(part => unitId is { Length: > 0 } && part.UnitId == unitId &&
            part.Kind == LayoutComponentKind.Conveyor && part.Transform.RotationDegrees == 0 &&
            part.MountedOnComponentId is null && project.Devices.Any(device => device.Id == part.BehaviorBindingId &&
                device.Conveyor is { SpeedUnitsPerSecond: > 0 and < double.PositiveInfinity, RunCommandChannelId.Length: > 0 }));

    public static (LayoutComponentDefinition? Belt, HardwareLineScanProblem Problem) ResolveBelt(
        MachineProjectDocument project, IReadOnlyList<LayoutComponentDefinition> parts, LayoutComponentDefinition camera, string? selectedId)
    {
        // The original profile omitted the belt ID and used the first nearby belt in saved layout order.
        var selected = selectedId is null ? FindNearbyBelt(parts, camera)
            : Belts(project, parts, camera.UnitId).FirstOrDefault(part => part.Id == selectedId);
        return (selected, selected is null ? HardwareLineScanProblem.BeltRequired : HardwareLineScanProblem.None);
    }

    public static LayoutComponentDefinition? FindNearbyBelt(IEnumerable<LayoutComponentDefinition> parts, LayoutComponentDefinition camera) =>
        parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor && part.Transform.RotationDegrees == 0 &&
            Math.Abs(camera.Transform.X - part.Transform.X) <= part.Size.Width / 2 + 60 &&
            Math.Abs(camera.Transform.Y - part.Transform.Y) <= part.Size.Height / 2 + 60);

    public static IEnumerable<LayoutComponentDefinition> EntrySensors(MachineProjectDocument project,
        IEnumerable<LayoutComponentDefinition> parts, string? unitId, string? channelId) =>
        parts.Where(part => unitId is { Length: > 0 } && part.UnitId == unitId &&
            part.Kind == LayoutComponentKind.DigitalSensor && part.MountedOnComponentId is null &&
            project.Devices.Any(device => device.Id == part.BehaviorBindingId && device.Sensor?.OutputChannelId == channelId));

    public static HardwareLineScanProblem Validate(MachineProjectDocument project, IReadOnlyList<LayoutComponentDefinition> parts,
        LayoutComponentDefinition cameraPart, DeviceDefinition cameraDevice, string? beltId, string? inputId, string? lightId,
        double? scanLength, bool fixedCamera, bool allowReplacingGeneratedWrites)
    {
        var camera = cameraDevice.Camera;
        if (!fixedCamera || cameraPart.MountedOnComponentId is not null ||
            parts.Count(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == cameraDevice.Id) != 1)
            return HardwareLineScanProblem.FixedCamera;
        if (camera is not { NumericalInput.InputKind: NumericalCameraInputKind.Image2D, NumericalInput.AxisId: null,
                SingleImageSource: null, ImageSetId: null, Generator: null, PixelInspection: null, CaptureSpotCount: 1 }
            || camera.Inspection?.Provider is not (null or CameraInspectionProvider.BuiltIn))
            return HardwareLineScanProblem.NumericalInput;
        if (scanLength is not (> 0 and <= 10000))
            return HardwareLineScanProblem.ScanLength;

        var (belt, beltProblem) = ResolveBelt(project, parts, cameraPart, beltId);
        if (belt is null) return beltProblem;
        // The material runtime uses the unit's feed belt as its carrier.
        var feeds = parts.Where(part => part.Kind == LayoutComponentKind.FeedPosition && part.UnitId == cameraPart.UnitId).ToArray();
        if (!project.MaterialFlow.Enabled || feeds.Length != 1 || feeds[0].MaterialConveyorId != belt.Id || feeds[0].MaterialSlots is not null)
            return HardwareLineScanProblem.MaterialBelt;

        var sensors = EntrySensors(project, parts, cameraPart.UnitId, inputId).Take(2).ToArray();
        if (string.IsNullOrWhiteSpace(inputId) || sensors.Length != 1 ||
            !project.Channels.Any(channel => channel.Id == inputId && channel.Kind == ChannelKind.DigitalInput) ||
            Math.Abs(sensors[0].Transform.X - belt.Transform.X) > belt.Size.Width / 2)
            return HardwareLineScanProblem.EntrySensor;
        var sensor = project.Devices.First(device => device.Id == sensors[0].BehaviorBindingId).Sensor!;
        if (sensor.DetectAllProducts != true ||
            Math.Abs((sensor.DetectionCenterY ?? sensors[0].Transform.Y) - belt.Transform.Y) > belt.Size.Height / 2)
            return HardwareLineScanProblem.EntrySensor;

        var owners = project.Devices.Where(device => device.ChannelIds.Contains(lightId ?? string.Empty, StringComparer.Ordinal)).Take(2).ToArray();
        if (string.IsNullOrWhiteSpace(lightId) || owners is not [{ Kind: DeviceKind.IoBlock } owner] ||
            !parts.Any(part => part.Kind == LayoutComponentKind.DigitalIo && part.UnitId == cameraPart.UnitId && part.BehaviorBindingId == owner.Id) ||
            !project.Channels.Any(channel => channel.Id == lightId && channel.Kind == ChannelKind.DigitalOutput && channel.InitialValue == 0 && channel.InterlockIds.Count == 0))
            return HardwareLineScanProblem.StrobeOutput;

        var generatedBaseline = allowReplacingGeneratedWrites
            ? project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == cameraPart.UnitId)
                ?.SequenceGeneration is { Enabled: true } generation ? generation.Baseline : null
            : null;
        if (project.Devices.Any(device => (device.Id != cameraDevice.Id && device.Camera?.LightChannelId == lightId) ||
            device.Conveyor?.RunCommandChannelId == lightId || device.Conveyor?.ReverseCommandChannelId == lightId ||
            device.Cylinder?.ExtendCommandChannelId == lightId) ||
            project.Sequences.Any(sequence => sequence.Steps.Any(step =>
                step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel && step.TargetId == lightId &&
                !(sequence.UnitId == cameraPart.UnitId &&
                    (step.Id.EndsWith(".light-on", StringComparison.Ordinal) || step.Id.EndsWith(".light-off", StringComparison.Ordinal)) &&
                    generatedBaseline?.Any(baseline => baseline.Id == step.Id &&
                    baseline.Action == step.Action && baseline.TargetId == step.TargetId && baseline.Parameter == step.Parameter &&
                    baseline.Name == step.Name && baseline.NextStepId == step.NextStepId) == true))))
            return HardwareLineScanProblem.StrobeConflict;

        return HardwareLineScanProblem.None;
    }
}
