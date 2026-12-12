using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;

namespace OpenVisionLab.Machine.Core.Layouts;

public enum CustomEquipmentAction
{
    Actuator,
    Sensor,
    DigitalOutput,
    DigitalInput,
    IoBlock,
    Conveyor,
    Axis,
    Camera2D,
    HeightSensor3D
}

public sealed record CustomEquipmentIoPoint(
    string Name,
    ChannelKind Kind,
    string? Unit = null,
    double? Minimum = null,
    double? Maximum = null,
    double? Threshold = null);

public sealed record CustomEquipmentTypeDefinition(
    string Id,
    string Name,
    string Category,
    CustomEquipmentAction Action,
    string Description,
    string[] SignalNames,
    double? MotionSeconds = null,
    CustomEquipmentIoPoint[]? IoPoints = null)
{
    [JsonIgnore]
    public bool IsUsable => Id?.StartsWith("user-", StringComparison.Ordinal) == true
        && !string.IsNullOrWhiteSpace(Name) && Enum.IsDefined(Action) && SignalNames is not null;

    [JsonIgnore]
    public LayoutComponentKind Kind => Action switch
    {
        CustomEquipmentAction.Actuator => LayoutComponentKind.PneumaticCylinder,
        CustomEquipmentAction.Sensor => LayoutComponentKind.DigitalSensor,
        CustomEquipmentAction.DigitalOutput or CustomEquipmentAction.DigitalInput or CustomEquipmentAction.IoBlock => LayoutComponentKind.DigitalIo,
        CustomEquipmentAction.Conveyor => LayoutComponentKind.Conveyor,
        CustomEquipmentAction.Axis => LayoutComponentKind.LinearStage,
        CustomEquipmentAction.Camera2D or CustomEquipmentAction.HeightSensor3D => LayoutComponentKind.Camera,
        _ => throw new InvalidOperationException("Unknown custom equipment action.")
    };

    [JsonIgnore]
    public NumericalCameraInputKind? CameraInputKind => Action switch
    {
        CustomEquipmentAction.Camera2D => NumericalCameraInputKind.Image2D,
        CustomEquipmentAction.HeightSensor3D => NumericalCameraInputKind.HeightMap3D,
        _ => null
    };

    internal LayoutComponentPreset CreatePreset() => new(Id, Kind, Category, Name)
    {
        CameraInputKind = CameraInputKind,
        Stroke = Action == CustomEquipmentAction.Actuator ? 100 : null,
        TravelMilliseconds = MotionSeconds is >= 0.1 and <= int.MaxValue / 1000.0 - 1
            ? (int)Math.Round(MotionSeconds.Value * 1000) : null,
        IoPoints = Action switch
        {
            CustomEquipmentAction.DigitalOutput => [new(SignalNames.ElementAtOrDefault(0) ?? "Output", true)],
            CustomEquipmentAction.DigitalInput => [new(SignalNames.ElementAtOrDefault(0) ?? "Input", false)],
            CustomEquipmentAction.IoBlock => (IoPoints is { Length: > 0 } ? IoPoints : [new("Output 1", ChannelKind.DigitalOutput)]).Select(point =>
                new LayoutComponentIoPoint(point.Name, point.Kind == ChannelKind.DigitalOutput)
                {
                    IsAnalog = point.Kind == ChannelKind.AnalogInput
                }).ToArray(),
            _ => null
        }
    };
}
