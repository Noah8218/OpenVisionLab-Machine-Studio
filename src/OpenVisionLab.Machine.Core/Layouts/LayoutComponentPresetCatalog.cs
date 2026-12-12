using OpenVisionLab.Machine.Core.Devices;

namespace OpenVisionLab.Machine.Core.Layouts;

/// <summary>
/// A hardware variant layered on an existing component kind. A row with <see cref="IsDefault"/> matches a
/// component created without a preset, so it is never stored. Null values keep the kind's own defaults.
/// </summary>
public sealed record LayoutComponentPreset(string Id, LayoutComponentKind Kind, string Category, string EnglishName)
{
    public bool IsDefault { get; init; }
    public NumericalCameraInputKind? CameraInputKind { get; init; }
    public double? MaxVelocity { get; init; }
    public double? SoftLimitMin { get; init; }
    public double? SoftLimitMax { get; init; }
    public double? Stroke { get; init; }
    public int? TravelMilliseconds { get; init; }
    public double? ZoneWidth { get; init; }
    public int? DetectionDelayMilliseconds { get; init; }
    public double? ConveyorSpeed { get; init; }
    public double? ConveyorLength { get; init; }
    public double? FieldOfView { get; init; }
    public double? FieldOfViewHeight { get; init; }
    public double? ScanLength { get; init; }
    public string? ServoOnSignalName { get; init; }
    public string? AlarmSignalName { get; init; }
    public IReadOnlyList<LayoutComponentIoPoint>? IoPoints { get; init; }
    public int? IndexStationCount { get; init; }
    public double? IndexRadius { get; init; }
}

/// <summary>One digital point of an I/O point block preset; outputs and inputs keep list order.</summary>
public sealed record LayoutComponentIoPoint(string Name, bool IsOutput)
{
    public bool IsAnalog { get; init; }
}

/// <summary>
/// Fixed list of hardware presets for authored components. It is stateless static data.
/// </summary>
public static class LayoutComponentPresetCatalog
{
    public static IReadOnlyList<LayoutComponentPreset> All { get; } =
    [
        new("axis", LayoutComponentKind.LinearStage, "drive", "Servo axis") { IsDefault = true },
        new("axis-step", LayoutComponentKind.LinearStage, "drive", "Stepper axis") { MaxVelocity = 120, ServoOnSignalName = "Driver On", AlarmSignalName = "Driver Alarm" },
        new("axis-linear", LayoutComponentKind.LinearStage, "drive", "Linear-motor axis") { MaxVelocity = 300, SoftLimitMax = 400 },
        new("axis-rot", LayoutComponentKind.RotaryStage, "drive", "Rotary axis (θ)") { SoftLimitMin = 0, SoftLimitMax = 360, MaxVelocity = 90 },
        new("cylinder", LayoutComponentKind.PneumaticCylinder, "act", "Pneumatic cylinder") { IsDefault = true },
        new("cyl-electric", LayoutComponentKind.PneumaticCylinder, "act", "Electric cylinder") { TravelMilliseconds = 400 },
        new("gripper", LayoutComponentKind.PneumaticCylinder, "act", "Gripper") { Stroke = 40, TravelMilliseconds = 200 },
        new("vacuum", LayoutComponentKind.PneumaticCylinder, "act", "Vacuum pad") { Stroke = 10, TravelMilliseconds = 100 },
        new("stopper", LayoutComponentKind.PneumaticCylinder, "act", "Stopper") { Stroke = 30, TravelMilliseconds = 200 },
        new("pusher", LayoutComponentKind.PneumaticCylinder, "act", "Pusher") { Stroke = 160, TravelMilliseconds = 500 },
        new("clamp", LayoutComponentKind.PneumaticCylinder, "act", "Clamp") { Stroke = 50, TravelMilliseconds = 250 },
        new("gen-act", LayoutComponentKind.PneumaticCylinder, "gen", "Generic actuator") { Stroke = 100, TravelMilliseconds = 1000 },
        new("sensor", LayoutComponentKind.DigitalSensor, "sens", "Photoelectric sensor") { IsDefault = true },
        new("sens-prox", LayoutComponentKind.DigitalSensor, "sens", "Proximity sensor") { ZoneWidth = 8, DetectionDelayMilliseconds = 5 },
        new("sens-fiber", LayoutComponentKind.DigitalSensor, "sens", "Fiber sensor") { ZoneWidth = 4, DetectionDelayMilliseconds = 2 },
        new("gen-sens", LayoutComponentKind.DigitalSensor, "gen", "Generic sensor"),
        new("conveyor", LayoutComponentKind.Conveyor, "conv", "Belt conveyor") { IsDefault = true },
        new("conv-roller", LayoutComponentKind.Conveyor, "conv", "Roller conveyor") { ConveyorSpeed = 250 },
        new("conv-timing", LayoutComponentKind.Conveyor, "conv", "Timing-belt conveyor") { ConveyorSpeed = 300 },
        new("conv-long", LayoutComponentKind.Conveyor, "conv", "Long conveyor") { ConveyorLength = 4500, ConveyorSpeed = 600 },
        // shortcut: soft limit allows 1000 turns, upgrade to a wrapping rotary axis if longer runs are needed.
        new("table", LayoutComponentKind.RotaryStage, "conv", "Rotary index table") { SoftLimitMin = 0, SoftLimitMax = 360000, MaxVelocity = 90, IndexStationCount = 4, IndexRadius = 160 },
        new("robot", LayoutComponentKind.Robot, "drive", "Pick-and-place robot"),
        new("feeder",LayoutComponentKind.FeedPosition, "conv", "Feed position") { IsDefault = true },
        new("exit", LayoutComponentKind.ExitPosition, "conv", "Exit position") { IsDefault = true },
        new("iox", LayoutComponentKind.DigitalIo, "gen", "I/O point block") { IoPoints = [new("Output 1", true), new("Output 2", true), new("Input 1", false), new("Input 2", false)] },
        new("light", LayoutComponentKind.DigitalIo, "vis", "Light") { IoPoints = [new("Light On", true)] },
        new("trigger", LayoutComponentKind.DigitalIo, "vis", "External trigger input") { IoPoints = [new("Trigger", false)] },
        new("tower", LayoutComponentKind.DigitalIo, "out", "Tower lamp") { IoPoints = [new("Red", true), new("Yellow", true), new("Green", true)] },
        new("buzzer", LayoutComponentKind.DigitalIo, "out", "Buzzer") { IoPoints = [new("Buzzer On", true)] },
        new("valve", LayoutComponentKind.DigitalIo, "out", "Solenoid valve") { IoPoints = [new("Valve On", true)] },
        new("relay", LayoutComponentKind.DigitalIo, "out", "Relay output") { IoPoints = [new("Contact On", true)] },
        new("gen-out", LayoutComponentKind.DigitalIo, "gen", "Generic digital output") { IoPoints = [new("Output", true)] },
        new("gen-in", LayoutComponentKind.DigitalIo, "gen", "Generic digital input") { IoPoints = [new("Input", false)] },
        new("sens-limit", LayoutComponentKind.DigitalIo, "sens", "Limit switch") { IoPoints = [new("Contact", false)] },
        new("sens-home", LayoutComponentKind.DigitalIo, "sens", "Home sensor") { IoPoints = [new("Home", false)] },
        new("sens-press", LayoutComponentKind.DigitalIo, "sens", "Pressure/vacuum switch") { IoPoints = [new("Pressure Reached", false)] },
        new("sens-press-an", LayoutComponentKind.DigitalIo, "sens", "Pressure sensor (analog)") { IoPoints = [new("Pressure", false) { IsAnalog = true }, new("Pressure Reached", false)] },
        new("camera2d",LayoutComponentKind.Camera, "vis", "2D area camera") { IsDefault = true, CameraInputKind = NumericalCameraInputKind.Image2D },
        new("cam-line", LayoutComponentKind.Camera, "vis", "Line-scan camera") { CameraInputKind = NumericalCameraInputKind.Image2D, FieldOfView = 60, FieldOfViewHeight = 120, ScanLength = 120 },
        new("camera3d", LayoutComponentKind.Camera, "vis", "3D profile sensor") { IsDefault = true, CameraInputKind = NumericalCameraInputKind.HeightMap3D }
    ];

    public static LayoutComponentPreset? Find(string id) =>
        All.FirstOrDefault(preset => string.Equals(preset.Id, id, StringComparison.Ordinal));
}
