using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Layouts;

/// <summary>배치 그룹: 함께 이동하는 장치(컴포넌트 id) 묶음. 한 장치는 한 그룹에만 속한다.</summary>
public sealed class LayoutGroupDefinition
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("root")]
    public string Root { get; set; } = string.Empty;

    [JsonPropertyName("members")]
    public List<string> Members { get; set; } = new();

    [JsonPropertyName("automatic")]
    public bool Automatic { get; set; }
}
