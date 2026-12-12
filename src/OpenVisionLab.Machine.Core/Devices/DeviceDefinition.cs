using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Models;

namespace OpenVisionLab.Machine.Core.Devices;

public sealed class DeviceDefinition
{
    /// <summary>
    /// 이 판이 모르는 JSON 키를 읽은 그대로 보존해 다시 저장한다. 확장 모듈이 없는 판에서 열고 저장해도 모듈 값이 사라지지 않게 한다.
    /// 코어는 내용을 해석하지 않는다. 이 판이 아는 키는 여기에 들어오지 않는다.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public DeviceKind Kind { get; set; }

    [JsonPropertyName("mountPosition")]
    public Coordinate3D MountPosition { get; set; }

    [JsonPropertyName("channelIds")]
    public List<string> ChannelIds { get; set; } = new();

    /// <summary>PC 제어 보드 번호(0~99). null이면 장치 순서로 자동 배정한다. 옛 파일에는 없다.</summary>
    [JsonPropertyName("boardNumber")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BoardNumber { get; set; }

    /// <summary>보드 채널 번호(0~255). null이면 자동 배정.</summary>
    [JsonPropertyName("channelNumber")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ChannelNumber { get; set; }

    /// <summary>접점 극성. "NC"(B접점)일 때만 저장하고 기본 NO(A접점)는 null이다.</summary>
    [JsonPropertyName("polarity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Polarity { get; set; }

    [JsonPropertyName("camera")]
    public VirtualCameraDefinition? Camera { get; set; }

    [JsonPropertyName("sensor")]
    public DigitalSensorDefinition? Sensor { get; set; }

    [JsonPropertyName("cylinder")]
    public PneumaticCylinderDefinition? Cylinder { get; set; }

    [JsonPropertyName("conveyor")]
    public ConveyorDefinition? Conveyor { get; set; }

    [JsonPropertyName("workpiece")]
    public WorkpieceDefinition? Workpiece { get; set; }

    [JsonPropertyName("loadLock")]
    public LoadLockDefinition? LoadLock { get; set; }

    [JsonPropertyName("waferHandler")]
    public WaferHandlerDefinition? WaferHandler { get; set; }

    [JsonPropertyName("inspectionSortRouter")]
    public InspectionSortRouterDefinition? InspectionSortRouter { get; set; }

    [JsonPropertyName("inspectionHandoff")]
    public InspectionHandoffDefinition? InspectionHandoff { get; set; }

    [JsonPropertyName("ohtHandoff")]
    public OhtHandoffDefinition? OhtHandoff { get; set; }

    [JsonPropertyName("prealigner")]
    public PrealignerDefinition? Prealigner { get; set; }

    [JsonPropertyName("indexTable")]
    public IndexTableDefinition? IndexTable { get; set; }

    [JsonPropertyName("robot")]
    public RobotDefinition? Robot { get; set; }

    [JsonPropertyName("properties")]
    public Dictionary<string, string> Properties { get; set; } = new();
}
