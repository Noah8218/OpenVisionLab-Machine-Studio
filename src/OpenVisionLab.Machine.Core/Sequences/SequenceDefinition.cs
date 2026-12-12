using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Sequences;

public sealed class SequenceDefinition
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

    [JsonPropertyName("unitId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UnitId { get; set; }

    [JsonPropertyName("watchdogTimeoutMs")]
    public int WatchdogTimeoutMs { get; set; }

    [JsonPropertyName("steps")]
    public List<SequenceStepDefinition> Steps { get; set; } = new();
}
