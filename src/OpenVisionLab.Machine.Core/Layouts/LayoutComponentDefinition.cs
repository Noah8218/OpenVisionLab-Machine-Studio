using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Layouts;

public sealed class LayoutComponentDefinition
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
    public LayoutComponentKind Kind { get; set; }

    [JsonPropertyName("transform")]
    public Transform2D Transform { get; set; } = new();

    [JsonPropertyName("size")]
    public Size2D Size { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("unitId")]
    public string? UnitId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("verticalEnvelope")]
    public LayoutVerticalEnvelope? VerticalEnvelope { get; set; }

    [JsonPropertyName("zIndex")]
    public int ZIndex { get; set; }

    [JsonPropertyName("behaviorBindingId")]
    public string? BehaviorBindingId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("materialConveyorId")]
    public string? MaterialConveyorId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("materialRoute")]
    public string? MaterialRoute { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("materialSlots")]
    public MaterialSlotDefinition? MaterialSlots { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("preset")]
    public string? Preset { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("mountedOnComponentId")]
    public string? MountedOnComponentId { get; set; }
}
