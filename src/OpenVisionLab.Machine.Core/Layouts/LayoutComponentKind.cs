using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Layouts;

[JsonConverter(typeof(OpenVisionLab.Machine.Core.Kinds.OpenEnumJsonConverter<LayoutComponentKind>))]
public enum LayoutComponentKind
{
    MachineFrame,
    LinearStage,
    RotaryStage,
    DigitalSensor,
    PneumaticCylinder,
    Conveyor,
    Workpiece,
    Camera,
    DigitalIo,
    FeedPosition,
    ExitPosition,
    Robot
}
