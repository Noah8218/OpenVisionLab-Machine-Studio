using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Devices;

[JsonConverter(typeof(OpenVisionLab.Machine.Core.Kinds.OpenEnumJsonConverter<DeviceKind>))]
public enum DeviceKind
{
    Camera,
    Light,
    Cylinder,
    Sensor,
    Vacuum,
    Conveyor,
    Workpiece,
    LoadLock,
    Robot,
    Handler,
    Sorter,
    Inspection,
    Oht,
    Prealigner,
    IoBlock,
    IndexTable
}
