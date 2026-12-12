using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Layouts;

public sealed class MachineLayoutDefinition
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("gridSize")]
    public double GridSize { get; set; } = 10.0;

    [JsonPropertyName("snapToGrid")]
    public bool SnapToGrid { get; set; } = true;

    [JsonPropertyName("components")]
    public List<LayoutComponentDefinition> Components { get; set; } = new();

    // null이면 칸을 쓰지 않아 그룹이 없는 기존 파일이 바이트 그대로 유지된다. 빈 목록은 LayoutGroupNormalizer가 null로 돌려놓는다.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("groups")]
    public List<LayoutGroupDefinition>? Groups { get; set; }
}
