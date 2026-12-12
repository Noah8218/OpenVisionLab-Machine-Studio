using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Projects;

public sealed class MaterialFlowDefinition
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public const string EachCamera = "@each";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("workpieceName")]
    public string WorkpieceName { get; set; } = "시험 작업물";

    [JsonPropertyName("okRoute")]
    public string OkRoute { get; set; } = "직진 배출";

    [JsonPropertyName("ngRoute")]
    public string NgRoute { get; set; } = "측면 배출";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("totalFeedCount")]
    public int? TotalFeedCount { get; set; }

    /// <summary>Which fed products become NG samples; null is read as None.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyName("ngSampleRule")]
    public NgSampleRule? NgSampleRule { get; set; }

    /// <summary>Run-button mode chosen by the user; null means never chosen (read as OneCycle) and is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("runMode")]
    public MaterialFlowRunMode? RunMode { get; set; }

    /// <summary>NG 샘플 결함이 보일 카메라 id, "@each"(EachCamera)는 카메라마다 차례로. null · 빈 문자열은 모든 카메라(지금 동작)이며 쓰지 않는다(spec5 1096 run.ngCam).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("ngCameraId")]
    public string? NgCameraId { get; set; }

    /// <summary>실행에 쓸 촬영 조건 ID(시안의 run.condId). null이면 기준 조건이며 쓰지 않고, 옛 파일은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("condId")]
    public string? CondId { get; set; }
}

/// <summary>JSON names: oneCycle, asConfigured, continuous.</summary>
[JsonConverter(typeof(MaterialFlowRunModeJsonConverter))]
public enum MaterialFlowRunMode
{
    OneCycle,
    AsConfigured,
    Continuous
}

/// <summary>net8 has no enum member name attribute, so lower camel names come from the camel-case naming policy.</summary>
public sealed class MaterialFlowRunModeJsonConverter : JsonStringEnumConverter<MaterialFlowRunMode>
{
    public MaterialFlowRunModeJsonConverter() : base(System.Text.Json.JsonNamingPolicy.CamelCase) { }
}
