using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Projects;

public sealed class MachineProjectDocument
{
    /// <summary>
    /// 이 판이 모르는 JSON 키를 읽은 그대로 보존해 다시 저장한다. 확장 모듈이 없는 판에서 열고 저장해도 모듈 값이 사라지지 않게 한다.
    /// 코어는 내용을 해석하지 않는다. 이 판이 아는 키는 여기에 들어오지 않는다.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    /// <summary>Recorded sample keys in trigger order per camera, set only on a runtime copy.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? IndustrialSampleReplay { get; set; }

    /// <summary>Saved-image replay only. A camera without an entry must not acquire a new image.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, IReadOnlyList<History.RunCaptureSequenceLocation>>? SavedCaptureReplay { get; set; }

    public const string CurrentSchema = "1.22";

    [JsonPropertyName("schema")]
    public string Schema { get; set; } = CurrentSchema;

    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("n");

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("modifiedAt")]
    public DateTimeOffset ModifiedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("simulation")]
    public SimulationDefinition Simulation { get; set; } = new();

    [JsonPropertyName("materialFlow")]
    public MaterialFlowDefinition MaterialFlow { get; set; } = new();

    [JsonPropertyName("stations")]
    public List<MachineStationDefinition> Stations { get; set; } = new();

    [JsonPropertyName("layouts")]
    public List<Layouts.MachineLayoutDefinition> Layouts { get; set; } = new();

    [JsonPropertyName("axes")]
    public List<Axes.VirtualAxisDefinition> Axes { get; set; } = new();

    [JsonPropertyName("multiAxisCommissioningRecipe")]
    public MultiAxisCommissioningRecipeDefinition? MultiAxisCommissioningRecipe { get; set; }

    [JsonPropertyName("semiconductorStationSetup")]
    public SemiconductorStationSetupDefinition? SemiconductorStationSetup { get; set; }

    [JsonPropertyName("devices")]
    public List<Devices.DeviceDefinition> Devices { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("customEquipmentTypes")]
    public List<Layouts.CustomEquipmentTypeDefinition>? CustomEquipmentTypes { get; set; }

    [JsonPropertyName("channels")]
    public List<Channels.ChannelDefinition> Channels { get; set; } = new();

    [JsonPropertyName("sequences")]
    public List<Sequences.SequenceDefinition> Sequences { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("sortDeadlines")]
    public List<SortDeadlineDefinition>? SortDeadlines { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("imageSets")]
    public List<ImageSetDefinition>? ImageSets { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("productDefectSamples")]
    public List<ProductDefectSample>? ProductDefectSamples { get; set; }

    /// <summary>촬영 조건 목록. 기준 조건만 있으면 null로 두어 옛 레시피와 같은 JSON을 만든다. null이면 쓰지 않으며 옛 파일은 null로 읽는다. 이상 · 고장 시나리오(ConditionScenario)와 다른 개념이다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("conditions")]
    public List<CaptureConditionDefinition>? Conditions { get; set; }

    /// <summary>"첫 2D 연동 체험"으로 연 레시피 표식. null이면 직렬화하지 않으며 옛 파일은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("firstUse")]
    public bool? FirstUse { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonPropertyName("builtInFirstUseExample")]
    public bool BuiltInFirstUseExample { get; set; }

    /// <summary>spec5 7.10: 저장 개정 번호(1부터). 0 = 아직 저장 이력을 만들지 않음(옛 파일, 저장하지 않음).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonPropertyName("revision")]
    public int Revision { get; set; }

    /// <summary>spec5 7.10: 저장 이력. 개정마다 그때 레시피 내용 1건(같은 개정은 교체, 최근 20건). null이면 저장하지 않는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("history")]
    public List<ProjectRevisionSnapshot>? History { get; set; }

    [JsonPropertyName("productProfiles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ProductProfile>? ProductProfiles { get; set; }

    [JsonPropertyName("qualification")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecipeQualification? Qualification { get; set; }

    /// <summary>
    /// 확장 모듈 전용 값. 키는 모듈 ID, 값은 그 모듈이 정한 JSON이다. 코어는 값을 해석하지 않고 읽은 그대로 저장한다
    /// (모듈이 없는 공개판에서 열고 저장해도 사라지지 않는다). null이면 쓰지 않으며 옛 파일은 null로 읽는다.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("moduleExtensions")]
    public Dictionary<string, JsonElement>? ModuleExtensions { get; set; }
}

/// <summary>저장 이력 1건. Json은 그 개정의 레시피(history 제외, modifiedAt 제외)를 직렬화한 문자열.</summary>
public sealed class ProjectRevisionSnapshot
{
    [JsonPropertyName("revision")]
    public int Revision { get; set; }

    [JsonPropertyName("savedAt")]
    public DateTimeOffset SavedAt { get; set; }

    [JsonPropertyName("json")]
    public string Json { get; set; } = string.Empty;
}

public sealed class MachineStationDefinition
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

    [JsonPropertyName("units")]
    public List<MachineUnitDefinition> Units { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("lineBufferLinks")]
    public List<LineBufferLinkDefinition>? LineBufferLinks { get; set; }
}

public sealed record LineBufferLinkDefinition(
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("capacity")] int Capacity);

public sealed class MachineUnitDefinition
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

    [JsonPropertyName("slotName")]
    public string SlotName { get; set; } = string.Empty;

    [JsonPropertyName("repeatCount")]
    public int RepeatCount { get; set; } = 1;

    [JsonPropertyName("baseOrigin")]
    public Models.Coordinate3D? BaseOrigin { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("sequenceGeneration")]
    public UnitSequenceGenerationDefinition? SequenceGeneration { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("cycleDraft")]
    public UnitCycleDraftDefinition? CycleDraft { get; set; }

    /// <summary>Id of the preceding unit this unit receives its product from; null means a new product is fed in.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("receiveFromUnitId")]
    public string? ReceiveFromUnitId { get; set; }

    /// <summary>Process verification goal of this unit; null means no goal is set (older files).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("goal")]
    public UnitProcessGoalDefinition? Goal { get; set; }

    /// <summary>R5Z10: 고정 제품 X (mm). 값이 있으면 축 장착 카메라의 촬영 격자 중심(제품 정지 자리) X로 쓴다. null이면 저장하지 않고(구 레시피) 컨베이어 · 기계 프레임 · 기준 원점에서 구한다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("fixedProductX")]
    public double? FixedProductX { get; set; }

    /// <summary>R5Z10: 고정 제품 Y (mm). FixedProductX와 같은 규칙.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("fixedProductY")]
    public double? FixedProductY { get; set; }

    /// <summary>고정 지그 제품 켜짐. null이면 저장하지 않고(구 레시피) 꺼짐으로 본다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("fixedJigEnabled")]
    public bool? FixedJigEnabled { get; set; }

    /// <summary>지그를 얹을 축 장치 Id. null이면 고정 바닥.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("fixedJigAxisId")]
    public string? FixedJigAxisId { get; set; }

    /// <summary>회전 테이블 NG 배출 칸. null = 아직 안 골랐음(저장 안 함), -1 = NG 경로 없음, 0 이상 = 고른 칸 번호.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("tblNg")]
    public int? TableNgSlot { get; set; }
}

/// <summary>The selected roles and engineering assumptions of an applied cycle draft.</summary>
public sealed record UnitCycleDraftDefinition(
    IReadOnlyDictionary<string, string> Roles, string ConditionId, double StopMinimumX, double StopMaximumX,
    double? CaptureAxisTarget, double TravelSeconds, IReadOnlyList<string> Notes);

/// <summary>Stored verification goal. Kind is "axis", "transfer", "common" or "sort"; UserSet true means the user chose it rather than recipe generation.</summary>
public sealed class UnitProcessGoalDefinition
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("axis")]
    public string? Axis { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("positions")]
    public List<double>? Positions { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonPropertyName("userSet")]
    public bool UserSet { get; set; }
}

/// <summary>
/// Stored state of automatic sequence generation for one unit. Enabled false means the user turned
/// automatic generation off; Baseline is the previous generated result (before merging) and the base of the next merge.
/// </summary>
public sealed class UnitSequenceGenerationDefinition
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("baseline")]
    public List<Sequences.SequenceStepDefinition> Baseline { get; set; } = new();

    [JsonPropertyName("inspectBeforeRobotPick")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool InspectBeforeRobotPick { get; set; }

    [JsonPropertyName("createdComponents")]
    public List<UnitSequenceCreatedComponentDefinition> CreatedComponents { get; set; } = new();
}

/// <summary>
/// Pairs a generator-proposed key with the id of the component actually created for it.
/// A missing component means the user deleted the proposal.
/// </summary>
public sealed class UnitSequenceCreatedComponentDefinition
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("componentId")]
    public string ComponentId { get; set; } = string.Empty;
}

public sealed record SemiconductorStationSetupDefinition
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public const string DefaultStationName = "Semiconductor Station";
    public const string DefaultWaferType = "300 mm Wafer";
    public const double DefaultAxisTravel = 320;
    public const double DefaultTransportSpeed = 240;
    public const double DefaultEntrySensorPosition = 200;
    public const double DefaultProcessSensorPosition = 430;
    public const int DefaultCylinderTravelTimeMilliseconds = 120;

    [JsonPropertyName("stationName")]
    public string StationName { get; set; } = DefaultStationName;

    [JsonPropertyName("waferType")]
    public string WaferType { get; set; } = DefaultWaferType;

    [JsonPropertyName("axisTravel")]
    public double AxisTravel { get; set; } = DefaultAxisTravel;

    [JsonPropertyName("transportSpeed")]
    public double TransportSpeed { get; set; } = DefaultTransportSpeed;

    [JsonPropertyName("entrySensorPosition")]
    public double EntrySensorPosition { get; set; } = DefaultEntrySensorPosition;

    [JsonPropertyName("processSensorPosition")]
    public double ProcessSensorPosition { get; set; } = DefaultProcessSensorPosition;

    [JsonPropertyName("cylinderTravelTimeMilliseconds")]
    public int CylinderTravelTimeMilliseconds { get; set; } = DefaultCylinderTravelTimeMilliseconds;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ImageSetOrigin
{
    Imported,
    Generated,
    Captured
}

/// <summary>
/// Stored list of one image set: its folder, origin, optional generator and per-image hash and truth.
/// The image files themselves live under Folder in the project folder; this definition does not hold them.
/// </summary>
public sealed class ImageSetDefinition
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Project-relative folder that contains the image files.</summary>
    [JsonPropertyName("folder")]
    public string Folder { get; set; } = string.Empty;

    [JsonPropertyName("origin")]
    public ImageSetOrigin Origin { get; set; } = ImageSetOrigin.Imported;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("generator")]
    public ImageSetGeneratorDefinition? Generator { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("generation")]
    public ImageSetGeneration? Generation { get; set; }

    [JsonPropertyName("items")]
    public List<ImageSetItemDefinition> Items { get; set; } = new();
}

/// <summary>Name and version of the program that produced a generated image set. Stored as text only.</summary>
public sealed class ImageSetGeneratorDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
}

/// <summary>
/// One image of an image set: file name, SHA-256, size, pixel format and the stored truth.
/// Truth is "OK", "NG" or null (unknown); a null Excluded is read as false.
/// </summary>
public sealed class ImageSetItemDefinition
{
    [JsonPropertyName("file")]
    public string File { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("length")]
    public long Length { get; set; }

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    [JsonPropertyName("pixelFormat")]
    public string PixelFormat { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("truth")]
    public string? Truth { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("defects")]
    public List<ImageDefectDefinition>? Defects { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("excluded")]
    public bool? Excluded { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("generationOutput")]
    public ImageSetGenerationOutput? GenerationOutput { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("review")]
    public ImageSetItemReview? Review { get; set; }

    /// <summary>AI generation job number such as "G-006" that created this item; null for imported sets and older sets.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("genId")]
    public string? GenId { get; set; }
}

/// <summary>One stored defect label: its kind and bounding box.</summary>
public sealed class ImageDefectDefinition
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    /// <summary>Box as x, y, width, height in pixels.</summary>
    [JsonPropertyName("box")]
    public int[] Box { get; set; } = System.Array.Empty<int>();
}
